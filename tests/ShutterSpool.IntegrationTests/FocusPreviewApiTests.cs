using Microsoft.EntityFrameworkCore;
using ShutterSpool.Domain.Security;
using ShutterSpool.Infrastructure.Persistence;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShutterSpool.IntegrationTests;

public sealed partial class ConfigurationApiTests
{
    [Fact]
    public async Task Focus_preview_uses_viewer_scope_and_discards_a_crop_withdrawn_during_generation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var image = new FocusImageHandler();
        await using var fixture = await ConfigurationApiFixture.CreateAsync(imaginary: image);
        Guid[] captures = await SeedMetadataCapturesAsync(fixture, 2);
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        // EXIF orientation 6 displays this one-row, 2050-pixel JPEG as a single column.
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xe1, 0, 34, .. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0,
            1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xc0, 0, 17, 8, 0, 1, 0x08, 0x02,
            3, 1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0, 0xff, 0xd9];
        Guid primary = await AddDownloadAssetAsync(fixture, database, sourceId, captures[0], "focus.jpg", "JPEG", "image/jpeg", jpeg, token);
        var visible = await database.Captures.SingleAsync(item => item.Id == captures[0], token);
        visible.ReleasedAt = DateTimeOffset.UtcNow;
        var member = await database.AuthorizationGrants.SingleAsync(token);
        member.Role = WorkspaceRole.Viewer;
        await database.SaveChangesAsync(token);
        string path = $"/media/previews/{captures[0]}/focus";
        string crop = $"{path}?sourceAssetId={primary}&x=0&y=10000";
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync($"{path}?x=0&y=0", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"{path}?sourceAssetId={Guid.NewGuid()}&x=0&y=0", token)).StatusCode);
        foreach (string query in new[] { "?x=0", "?x=10001&y=0", "?x=-1&y=0", "?x=1.5&y=0" })
            Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync(path + query + $"&sourceAssetId={primary}", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/media/previews/{captures[1]}/focus?sourceAssetId={primary}&x=0&y=0", token)).StatusCode);
        Assert.Equal(0, image.Requests);
        HttpStatusCode? concurrentStatus = null;
        string? concurrentCode = null;
        image.AfterUpload = async () =>
        {
            image.AfterUpload = null;
            using var busy = await fixture.Client.GetAsync(crop, token);
            concurrentStatus = busy.StatusCode;
            concurrentCode = (await busy.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("errorCode").GetString();
        };
        using var ready = await fixture.Client.GetAsync(crop, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, concurrentStatus);
        Assert.Equal("DEPENDENCY_UNAVAILABLE", concurrentCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("image/png", ready.Content.Headers.ContentType?.MediaType);
        Assert.True(ready.Headers.CacheControl!.NoStore && ready.Headers.CacheControl.Private);
        Assert.Equal("1", ready.Headers.GetValues("X-Source-Width").Single());
        Assert.Equal("2050", ready.Headers.GetValues("X-Source-Height").Single());
        Assert.Equal("0", ready.Headers.GetValues("X-Crop-Left").Single());
        Assert.Equal("2049", ready.Headers.GetValues("X-Crop-Top").Single());
        Assert.Equal(image.Png, await ready.Content.ReadAsByteArrayAsync(token));
        Assert.Equal("/extract?left=0&top=2049&areawidth=1&areaheight=1&type=png&stripmeta=true", image.Request);
        Assert.Equal(jpeg, image.Upload);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync($"/media/captures/{captures[0]}/downloads/original-jpeg", token)).StatusCode);

        image.Status = HttpStatusCode.ServiceUnavailable;
        using var rendererUnavailable = await fixture.Client.GetAsync(crop, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, rendererUnavailable.StatusCode);
        Assert.Equal("DEPENDENCY_UNAVAILABLE",
            (await rendererUnavailable.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("errorCode").GetString());
        image.Status = HttpStatusCode.OK;
        var membership = database.CaptureAssets.Where(item => item.AssetId == primary);
        image.AfterUpload = async () =>
        {
            await membership.ExecuteUpdateAsync(update => update.SetProperty(item => item.IsPrimary, false), token);
        };
        using var replaced = await fixture.Client.GetAsync(crop, token);
        Assert.Equal(HttpStatusCode.NotFound, replaced.StatusCode);
        Assert.False(replaced.Headers.Contains("X-Source-Width"));
        await membership.ExecuteUpdateAsync(update => update.SetProperty(item => item.IsPrimary, true), token);
        image.AfterUpload = async () =>
        {
            visible.ReleasedAt = null;
            await database.SaveChangesAsync(token);
        };
        using var hidden = await fixture.Client.GetAsync(crop, token);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.False(hidden.Headers.Contains("X-Source-Width"));
        visible.ReleasedAt = DateTimeOffset.UtcNow;
        await database.SaveChangesAsync(token);
        image.AfterUpload = async () =>
        {
            member.IsActive = false;
            await database.SaveChangesAsync(token);
        };
        image.Status = HttpStatusCode.ServiceUnavailable;
        using var revoked = await fixture.Client.GetAsync(crop, token);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.False(revoked.Headers.Contains("X-Source-Width"));
        Assert.Equal("membership-revoked", Assert.Single(revoked.Headers.GetValues("X-ShutterSpool-Access-Denial")));
        var problem = await revoked.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal("membership-revoked", problem.GetProperty("errorCode").GetString());
        fixture.Client.DefaultRequestHeaders.Authorization = null;
        using var unauthenticated = await fixture.Client.GetAsync(crop, token);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.True(unauthenticated.Headers.CacheControl!.NoStore && unauthenticated.Headers.CacheControl.Private);
    }

    private sealed class FocusImageHandler : HttpMessageHandler
    {
        public byte[] Png { get; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYGAAAAAEAAH2FzhVAAAAAElFTkSuQmCC");
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public Func<Task>? AfterUpload { get; set; }
        public int Requests { get; private set; }
        public string? Request { get; private set; }
        public byte[]? Upload { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            Request = request.RequestUri!.PathAndQuery;
            Upload = await request.Content!.ReadAsByteArrayAsync(token);
            if (AfterUpload is not null) await AfterUpload();
            byte[] density = Convert.FromBase64String("AAAACXBIWXMAAAPpAAAD6QFnPLCP");
            return new(Status) { Content = new ByteArrayContent([.. Png[..33], .. density, .. Png[33..]]) };
        }
    }
}
