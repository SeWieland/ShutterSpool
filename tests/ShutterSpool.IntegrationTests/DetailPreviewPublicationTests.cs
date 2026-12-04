using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Security;
using ShutterSpool.Domain.Security;
using ShutterSpool.Infrastructure.Persistence;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShutterSpool.IntegrationTests;

public sealed partial class ConfigurationApiTests
{
    [Fact]
    public async Task Bound_previews_report_unverified_visibility_for_both_overview_and_crop()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = await ConfigurationApiFixture.CreateAsync(configureServices: services =>
            services.AddSingleton<IVisiblePrimaryJpegResolver>(new UnavailableVisibleJpegResolver()));
        Guid capture = Guid.NewGuid();
        Guid source = Guid.NewGuid();
        foreach (string route in new[] {
            $"/media/previews/{capture}/detail?sourceAssetId={source}&maximumDimension=2048",
            $"/media/previews/{capture}/focus?sourceAssetId={source}&x=5000&y=5000"
        })
        {
            using var response = await fixture.Client.GetAsync(route, token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Equal("preview-access-unverified", problem.GetProperty("errorCode").GetString());
        }
    }

    [Fact]
    public async Task Unbound_detail_preserves_retained_trash_previews_and_rechecks_viewer_access_before_304()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var previews = new ControlledDetailPreview();
        await using var fixture = await ConfigurationApiFixture.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<IPreviewCache>(previews);
            services.AddSingleton<IPreviewGenerator>(previews);
        });
        Guid capture = Assert.Single(await SeedMetadataCapturesAsync(fixture, 1));
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        Guid primary = await AddDownloadAssetAsync(fixture, database, sourceId, capture, "retained.jpg", "JPEG", "image/jpeg", [1], token);
        var retained = await database.Captures.SingleAsync(item => item.Id == capture, token);
        retained.ReleasedAt = DateTimeOffset.UtcNow;
        retained.RetentionDisposition = "Trash";
        var member = await database.AuthorizationGrants.SingleAsync(token);
        member.Role = WorkspaceRole.Administrator;
        await database.SaveChangesAsync(token);

        string path = $"/media/previews/{capture}/detail?maximumDimension=";
        using var smaller = await fixture.Client.GetAsync(path + "4095", token);
        Assert.Equal(HttpStatusCode.OK, smaller.StatusCode);
        Assert.Equal("image/webp", smaller.Content.Headers.ContentType!.MediaType);
        using var overview = await fixture.Client.GetAsync(path + "4096", token);
        Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
        Assert.Equal("image/webp", overview.Content.Headers.ContentType!.MediaType);
        Assert.NotNull(overview.Headers.ETag);
        fixture.Client.DefaultRequestHeaders.IfNoneMatch.Add(overview.Headers.ETag);
        using var unchanged = await fixture.Client.GetAsync(path + "4096", token);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        await ExpectMissingAsync(path + $"4096&sourceAssetId={primary}");
        await ExpectMissingAsync($"/media/previews/{capture}/focus?sourceAssetId={primary}&x=0&y=0");

        previews.BeforeReturn = async () =>
        {
            member.Role = WorkspaceRole.Viewer;
            await database.SaveChangesAsync(token);
        };
        await ExpectMissingAsync(path + "4096");
        previews.BeforeReturn = null;
        await ExpectMissingAsync(path + "4095");
        await ExpectMissingAsync(path + "4096");

        async Task ExpectMissingAsync(string url)
        {
            using var response = await fixture.Client.GetAsync(url, token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Null(response.Headers.ETag);
            Assert.True(response.Headers.CacheControl!.NoStore);
        }
    }

    [Fact]
    public async Task Detail_publication_rechecks_live_access_and_source_before_bytes_and_conditional_responses()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var previews = new ControlledDetailPreview();
        var clock = new PublicationClock();
        await using var fixture = await ConfigurationApiFixture.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<IPreviewCache>(previews);
            services.AddSingleton<IPreviewGenerator>(previews);
            services.AddSingleton<TimeProvider>(clock);
        });
        Guid[] captures = await SeedMetadataCapturesAsync(fixture, 2);
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        Guid primary = await AddDownloadAssetAsync(fixture, database, sourceId, captures[0], "before.jpg", "JPEG", "image/jpeg", [1], token);
        await AddDownloadAssetAsync(fixture, database, sourceId, captures[1], "raw-only.arw", "RAW", "image/x-sony-arw", [2], token);
        var capture = await database.Captures.SingleAsync(item => item.Id == captures[0], token);
        var member = await database.AuthorizationGrants.SingleAsync(token);
        member.Role = WorkspaceRole.Viewer;
        capture.ReleasedAt = DateTimeOffset.UtcNow;
        (await database.Captures.SingleAsync(item => item.Id == captures[1], token)).ReleasedAt = capture.ReleasedAt;
        await database.SaveChangesAsync(token);
        string path = $"/media/previews/{capture.Id}/detail?maximumDimension=4096";
        string bound = $"/media/previews/{capture.Id}/detail?maximumDimension=2048&sourceAssetId={primary}";
        using var waiting = await fixture.Client.GetAsync($"/media/previews/{captures[1]}/detail?maximumDimension=4096", token);
        Assert.Equal(HttpStatusCode.OK, waiting.StatusCode);
        Assert.Equal("image/svg+xml", waiting.Content.Headers.ContentType!.MediaType);
        Assert.Equal("pending", Assert.Single(waiting.Headers.GetValues("X-Preview-State")));
        await ExpectDeniedAsync(path + $"&sourceAssetId={Guid.NewGuid()}", HttpStatusCode.NotFound);
        Assert.False(previews.Generated);

        previews.BeforeReturn = async () =>
        {
            capture.ReleasedAt = null;
            await database.SaveChangesAsync(token);
        };
        await ExpectDeniedAsync(path, HttpStatusCode.NotFound);
        Assert.True(previews.Generated);
        previews.BeforeReturn = null;
        capture.ReleasedAt = DateTimeOffset.UtcNow;
        await database.SaveChangesAsync(token);
        using var ready = await fixture.Client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("image/webp", ready.Content.Headers.ContentType!.MediaType);
        Assert.NotNull(ready.Headers.ETag);
        fixture.Client.DefaultRequestHeaders.IfNoneMatch.Add(ready.Headers.ETag);
        using var unchanged = await fixture.Client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);

        previews.BeforeReturn = async () =>
        {
            member.IsActive = false;
            await database.SaveChangesAsync(token);
        };
        await ExpectDeniedAsync(bound, HttpStatusCode.Forbidden);
        member.IsActive = true;
        await database.SaveChangesAsync(token);
        previews.BeforeReturn = () => { clock.Advanced = true; return Task.CompletedTask; };
        await ExpectDeniedAsync(path, HttpStatusCode.Unauthorized);
        clock.Advanced = false;

        var membership = database.CaptureAssets.Where(item => item.AssetId == primary);
        previews.BeforeReturn = () => membership.ExecuteUpdateAsync(update => update.SetProperty(item => item.IsPrimary, false), token);
        await ExpectDeniedAsync(path, HttpStatusCode.NotFound);
        await membership.ExecuteUpdateAsync(update => update.SetProperty(item => item.IsPrimary, true), token);
        previews.BeforeReturn = () => database.Set<WorkspaceViewerPolicyEntity>().ExecuteDeleteAsync(token);
        await ExpectDeniedAsync(path, HttpStatusCode.ServiceUnavailable);

        async Task ExpectDeniedAsync(string url, HttpStatusCode expected)
        {
            using var response = await fixture.Client.GetAsync(url, token);
            Assert.Equal(expected, response.StatusCode);
            Assert.Null(response.Headers.ETag);
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.NotEqual("image/webp", response.Content.Headers.ContentType?.MediaType);
        }
    }

    private sealed class PublicationClock : TimeProvider
    {
        public bool Advanced { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddHours(Advanced ? 1 : 0);
    }

    private sealed class UnavailableVisibleJpegResolver : IVisiblePrimaryJpegResolver
    {
        public Task<PreviewSource?> ResolvePrimaryJpegAsync(Guid captureId, WorkspaceAccessContext access, bool includeTrash,
            CancellationToken cancellationToken) => throw new IOException("Synthetic visibility failure.");

        public Task<Dictionary<Guid, Guid>> GetActivePrimaryJpegIdsAsync(Guid[] captureIds, WorkspaceAccessContext access,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ControlledDetailPreview : IPreviewCache, IPreviewGenerator
    {
        private readonly byte[] _image = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        public Func<Task>? BeforeReturn { get; set; }
        public bool Generated { get; private set; }

        public async Task<byte[]?> ReadAsync(string key, PreviewSize size, CancellationToken token)
        {
            if (!Generated) return null;
            if (BeforeReturn is not null) await BeforeReturn();
            return _image;
        }

        public async Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, CancellationToken token)
        {
            Generated = true;
            if (BeforeReturn is not null) await BeforeReturn();
            return _image;
        }

        public Task<bool> WriteAsync(string key, byte[] content, CancellationToken token) => Task.FromResult(true);
        public Task<bool> ContainsAsync(string key, PreviewSize size, CancellationToken token) => Task.FromResult(Generated);
    }
}
