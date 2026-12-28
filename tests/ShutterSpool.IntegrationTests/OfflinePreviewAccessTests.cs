using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Application.Preview;
using ShutterSpool.Domain.Security;
using ShutterSpool.Infrastructure.Persistence;

namespace ShutterSpool.IntegrationTests;

public sealed partial class ConfigurationApiTests
{
    [Fact]
    public async Task Offline_unlock_policy_is_owner_only_audited_and_preserved_by_older_writes()
    {
        await using var fixture = await ConfigurationApiFixture.CreateAsync();
        CancellationToken token = TestContext.Current.CancellationToken;
        const string path = "/management/viewer-policy";
        const string field = "requireDeviceUnlockForOfflineBrowsing";
        var client = fixture.Client;
        Assert.False((await client.GetFromJsonAsync<JsonElement>(path, token)).GetProperty(field).GetBoolean());
        var enable = new { operationId = Guid.NewGuid(), expectedRevision = 0, requireDeviceUnlockForOfflineBrowsing = true };
        using var enabled = await client.PutAsJsonAsync(path, enable, token);
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);

        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        var audit = await database.Set<WorkspaceAccessOperationEntity>().SingleAsync(item => item.Id == enable.operationId, token);
        using var before = JsonDocument.Parse(audit.BeforeState!);
        using var after = JsonDocument.Parse(audit.AfterState!);
        const string auditedField = "RequireDeviceUnlockForOfflineBrowsing";
        Assert.False(before.RootElement.GetProperty("Policy").GetProperty(auditedField).GetBoolean());
        Assert.True(after.RootElement.GetProperty("Policy").GetProperty(auditedField).GetBoolean());

        using var stale = await client.PutAsJsonAsync(path, new
        {
            operationId = Guid.NewGuid(),
            expectedRevision = 0,
            requireDeviceUnlockForOfflineBrowsing = false,
        }, token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.True((await stale.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("viewerPolicy").GetProperty(field).GetBoolean());

        var member = await database.AuthorizationGrants.SingleAsync(token);
        member.Role = WorkspaceRole.Administrator;
        await database.SaveChangesAsync(token);
        using var attempt = await client.PutAsJsonAsync(path, new
        {
            operationId = Guid.NewGuid(),
            expectedRevision = 1,
            includeUnreleased = true,
            requireDeviceUnlockForOfflineBrowsing = false,
        }, token);
        Assert.Equal(HttpStatusCode.Forbidden, attempt.StatusCode);
        Assert.False((await client.GetFromJsonAsync<JsonElement>(path, token)).GetProperty("includeUnreleased").GetBoolean());
        using var legacy = await client.PutAsJsonAsync(path, new
        {
            operationId = Guid.NewGuid(),
            expectedRevision = 1,
            allowViewerJpegDownloadsAndSharing = true,
        }, token);
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);

        member.Role = WorkspaceRole.Viewer;
        await database.SaveChangesAsync(token);
        var current = (await client.GetFromJsonAsync<JsonElement>("/management/access", token)).GetProperty("viewerPolicy");
        Assert.True(current.GetProperty(field).GetBoolean());
        Assert.True(current.GetProperty("allowViewerJpegDownloadsAndSharing").GetBoolean());
        Assert.Equal(2, current.GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task Offline_preview_lookup_returns_bounded_visibility_and_source_metadata_independent_of_exports()
    {
        await using var fixture = await ConfigurationApiFixture.CreateAsync();
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid[] captures = await SeedMetadataCapturesAsync(fixture, 4);
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        Guid primary = await AddDownloadAssetAsync(fixture, database, sourceId, captures[0], "visible.jpg", "JPEG", "image/jpeg", [1], token);
        Guid held = await AddDownloadAssetAsync(fixture, database, sourceId, captures[1], "held.jpg", "JPEG", "image/jpeg", [2], token);
        await AddDownloadAssetAsync(fixture, database, sourceId, captures[2], "trashed.jpg", "JPEG", "image/jpeg", [3], token);
        await AddDownloadAssetAsync(fixture, database, sourceId, captures[3], "raw-only.arw", "RAW", "image/x-sony-arw", [4], token);
        var member = await database.AuthorizationGrants.SingleAsync(token);
        member.Role = WorkspaceRole.Viewer;
        var released = await database.Captures.Where(item => item.Id != captures[1]).ToArrayAsync(token);
        foreach (var item in released) item.ReleasedAt = DateTimeOffset.UtcNow;
        released.Single(item => item.Id == captures[2]).RetentionDisposition = "Trash";
        await database.SaveChangesAsync(token);

        const string path = "/management/captures/offline-preview-access";
        Guid unknown = Guid.NewGuid();
        using var response = await fixture.Client.PostAsJsonAsync(path, new { captureIds = captures.Append(unknown).Append(captures[0]) }, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(5, items.Length);
        Assert.All(items, item => Assert.Equal(2, item.EnumerateObject().Count()));
        Assert.Equal(primary, items.Single(item => item.GetProperty("captureId").GetGuid() == captures[0]).GetProperty("sourceAssetId").GetGuid());
        Assert.All(items.Where(item => item.GetProperty("captureId").GetGuid() != captures[0]),
            item => Assert.Equal(JsonValueKind.Null, item.GetProperty("sourceAssetId").ValueKind));
        using var oversized = await fixture.Client.PostAsJsonAsync(path, new { captureIds = Enumerable.Repeat(unknown, 101) }, token);
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);

        var policy = await database.Set<WorkspaceViewerPolicyEntity>().SingleAsync(token);
        policy.AllowViewerJpegDownloadsAndSharing = true;
        await database.SaveChangesAsync(token);
        using var exportAllowed = await fixture.Client.PostAsJsonAsync(path, new { captureIds = new[] { captures[0], captures[1] } }, token);
        var same = (await exportAllowed.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("items");
        Assert.Equal(primary, same[0].GetProperty("sourceAssetId").GetGuid());
        Assert.Equal(JsonValueKind.Null, same[1].GetProperty("sourceAssetId").ValueKind);

        var inbox = await fixture.Client.GetFromJsonAsync<JsonElement>("/management/captures?limit=1", token);
        Assert.Equal(captures[3], inbox.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, inbox.GetProperty("items")[0].GetProperty("offlinePreviewSourceAssetId").ValueKind);
        var detail = await fixture.Client.GetFromJsonAsync<JsonElement>($"/management/captures/{captures[0]}", token);
        Assert.Equal(primary, detail.GetProperty("offlinePreviewSourceAssetId").GetGuid());
        var source = await database.Assets.SingleAsync(item => item.Id == primary, token);
        source.State = "Removed";
        await database.SaveChangesAsync(token);
        detail = await fixture.Client.GetFromJsonAsync<JsonElement>($"/management/captures/{captures[0]}", token);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("offlinePreviewSourceAssetId").ValueKind);

        member.Role = WorkspaceRole.Owner;
        await database.SaveChangesAsync(token);
        using var asOwner = await fixture.Client.PostAsJsonAsync(path, new { captureIds = captures }, token);
        var ownerItems = (await asOwner.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("items");
        Assert.Equal(held, ownerItems[1].GetProperty("sourceAssetId").GetGuid());
        Assert.Equal(JsonValueKind.Null, ownerItems[2].GetProperty("sourceAssetId").ValueKind);
    }

    [Fact]
    public async Task Offline_bound_grid_admits_warm_reads_and_rejects_new_requests_for_the_replaced_jpeg()
    {
        var previews = new ControlledDetailPreview();
        await using var fixture = await ConfigurationApiFixture.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<IPreviewCache>(previews);
            services.AddSingleton<IPreviewGenerator>(previews);
        });
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid capture = Assert.Single(await SeedMetadataCapturesAsync(fixture, 1));
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        Guid primary = await AddDownloadAssetAsync(fixture, database, sourceId, capture, "before.jpg", "JPEG", "image/jpeg", [1], token);
        string path = $"/media/previews/{capture}/grid?sourceAssetId=";
        using var original = await fixture.Client.GetAsync(path + primary, token);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal("image/webp", original.Content.Headers.ContentType!.MediaType);
        Assert.NotNull(original.Headers.ETag);
        fixture.Client.DefaultRequestHeaders.IfNoneMatch.Add(original.Headers.ETag);

        Guid replacement = Guid.Empty;
        previews.BeforeReturn = async () =>
        {
            await database.CaptureAssets.Where(item => item.AssetId == primary)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.IsPrimary, false), token);
            replacement = await AddDownloadAssetAsync(fixture, database, sourceId, capture, "after.jpg", "JPEG", "image/jpeg", [2], token);
        };
        using var delayed = await fixture.Client.GetAsync(path + primary, token);
        Assert.Equal(HttpStatusCode.NotModified, delayed.StatusCode);
        previews.BeforeReturn = null;
        using var replaced = await fixture.Client.GetAsync(path + primary, token);
        Assert.Equal(HttpStatusCode.NotFound, replaced.StatusCode);
        Assert.NotEqual("image/webp", replaced.Content.Headers.ContentType?.MediaType);
        Assert.Null(replaced.Headers.ETag);
        Assert.True(replaced.Headers.CacheControl!.NoStore);

        fixture.Client.DefaultRequestHeaders.IfNoneMatch.Clear();
        using var confirmed = await fixture.Client.GetAsync(path + replacement, token);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal("image/webp", confirmed.Content.Headers.ContentType!.MediaType);
    }
}
