using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Application.Ingest;
using ShutterSpool.Domain.Security;
using ShutterSpool.Application.Spool;
using ShutterSpool.Infrastructure.Persistence;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShutterSpool.IntegrationTests;

public sealed partial class ConfigurationApiTests
{
    [Fact]
    public async Task Viewer_jpeg_downloads_require_current_policy_and_visible_primary_media()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        CancellationToken token = timeout.Token;
        await using var fixture = await ConfigurationApiFixture.CreateAsync();
        Guid[] captures = await SeedMetadataCapturesAsync(fixture, 2);
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        await AddDownloadAssetAsync(fixture, database, sourceId, captures[0], "visible.jpg", "JPEG", "image/jpeg", [4, 5], token);
        Guid raw = await AddDownloadAssetAsync(fixture, database, sourceId, captures[0], "visible.arw", "RAW", "image/x-sony-arw", [1, 2, 3], token);
        Guid unreleased = await AddDownloadAssetAsync(fixture, database, sourceId, captures[1], "unreleased.jpg", "JPEG", "image/jpeg", [5, 6], token);
        var visible = await database.Captures.SingleAsync(item => item.Id == captures[0], token);
        visible.ReleasedAt = DateTimeOffset.UtcNow;
        var member = await database.AuthorizationGrants.SingleAsync(token);
        member.Role = WorkspaceRole.Viewer;
        await database.SaveChangesAsync(token);

        const string policyPath = "/management/viewer-policy";
        string visiblePath = $"/media/captures/{captures[0]}/downloads";
        string hiddenPath = $"/media/captures/{captures[1]}/downloads";
        string[] choices = ["default-jpeg", "hq-jpeg", "original-jpeg"];
        foreach (string choice in choices)
            await AssertStatusAsync(HttpMethod.Get, $"{visiblePath}/{choice}", HttpStatusCode.Forbidden);

        await EditPolicyAsync(new { operationId = Guid.NewGuid(), expectedRevision = 0, allowViewerJpegDownloadsAndSharing = true });
        foreach (string choice in choices)
        {
            await AssertStatusAsync(HttpMethod.Head, $"{visiblePath}/{choice}", HttpStatusCode.OK);
            await AssertStatusAsync(HttpMethod.Get, $"{hiddenPath}/{choice}", HttpStatusCode.NotFound);
        }
        Assert.Equal(new byte[] { 4, 5 }, await fixture.Client.GetByteArrayAsync($"{visiblePath}/original-jpeg", token));
        await AssertStatusAsync(HttpMethod.Get, $"{visiblePath}/asset?assetId={raw}", HttpStatusCode.Forbidden);
        await AssertStatusAsync(HttpMethod.Put, $"/management/captures/{captures[0]}/curation", HttpStatusCode.Forbidden);

        visible.Rating = -1;
        await database.SaveChangesAsync(token);
        await AssertStatusAsync(HttpMethod.Get, $"{visiblePath}/original-jpeg", HttpStatusCode.NotFound);
        await EditPolicyAsync(new { operationId = Guid.NewGuid(), expectedRevision = 1, includeUnreleased = true });
        await AssertStatusAsync(HttpMethod.Get, $"{visiblePath}/original-jpeg", HttpStatusCode.OK);
        await AssertStatusAsync(HttpMethod.Get, $"{hiddenPath}/original-jpeg", HttpStatusCode.OK);

        var unreleasedAsset = await database.Assets.SingleAsync(item => item.Id == unreleased, token);
        var locks = fixture.Services.GetRequiredService<IOriginalAssetLock>();
        Task<HttpResponseMessage> pending;
        await using (await locks.AcquireExclusiveAsync(unreleased, unreleasedAsset.SpoolKey, token))
        {
            pending = fixture.Client.GetAsync($"{hiddenPath}/original-jpeg", token);
            await OriginalStorageLockPostgresTests.WaitForBlockedAdvisoryLockAsync(database, token);
            await EditPolicyAsync(new { operationId = Guid.NewGuid(), expectedRevision = 2, includeUnreleased = false });
        }
        using var tightened = await pending;
        Assert.Equal(HttpStatusCode.NotFound, tightened.StatusCode);
        Assert.Null(tightened.Content.Headers.ContentDisposition);
        await AssertStatusAsync(HttpMethod.Get, $"{hiddenPath}/original-jpeg", HttpStatusCode.NotFound);
        visible.Rating = 0;
        await database.SaveChangesAsync(token);
        await EditPolicyAsync(new { operationId = Guid.NewGuid(), expectedRevision = 3, allowViewerJpegDownloadsAndSharing = false });
        await AssertStatusAsync(HttpMethod.Get, $"{visiblePath}/original-jpeg", HttpStatusCode.Forbidden);
        await AssertStatusAsync(HttpMethod.Get, $"/management/captures/{captures[0]}", HttpStatusCode.OK);

        async Task EditPolicyAsync(object edit)
        {
            member.Role = WorkspaceRole.Owner;
            await database.SaveChangesAsync(token);
            using var response = await fixture.Client.PutAsJsonAsync(policyPath, edit, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            member.Role = WorkspaceRole.Viewer;
            await database.SaveChangesAsync(token);
        }

        async Task AssertStatusAsync(HttpMethod method, string path, HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await fixture.Client.SendAsync(request, token);
            Assert.Equal(expected, response.StatusCode);
            if (expected != HttpStatusCode.OK) Assert.Null(response.Content.Headers.ContentDisposition);
        }
    }

    [Fact]
    public async Task Download_admission_checks_exact_asset_role_and_active_capture_on_every_request()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = await ConfigurationApiFixture.CreateAsync();
        Guid[] captures = await SeedMetadataCapturesAsync(fixture, 2);
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        Guid raw = await AddDownloadAssetAsync(fixture, database, sourceId, captures[0], "../private\\Kämera.exe", "RAW", "image/x-sony-arw", [1, 2, 3], token);
        Guid jpeg = await AddDownloadAssetAsync(fixture, database, sourceId, captures[0], "photo.JPG", "JPEG", "image/jpeg", [4, 5], token);
        await AddDownloadAssetAsync(fixture, database, sourceId, captures[1], "alone.arw", "RAW", "image/x-sony-arw", [7], token);
        string path = $"/media/captures/{captures[0]}/downloads";
        string rawPath = $"{path}/asset?assetId={raw}";
        using var head = await fixture.Client.SendAsync(new(HttpMethod.Head, rawPath), token);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(3, head.Content.Headers.ContentLength);
        Assert.Equal("attachment", head.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("Kämera.arw", head.Content.Headers.ContentDisposition.FileNameStar);
        Assert.NotNull(head.Content.Headers.ContentDisposition.FileName);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync(token));
        Assert.True(head.Headers.CacheControl!.NoStore);
        Assert.Equal(new byte[] { 1, 2, 3 }, await fixture.Client.GetByteArrayAsync(rawPath, token));
        Assert.Equal(new byte[] { 4, 5 }, await fixture.Client.GetByteArrayAsync($"{path}/original-jpeg", token));
        foreach (string wrong in new[] { $"/media/captures/{captures[1]}/downloads/asset?assetId={jpeg}",
            $"/media/captures/{captures[1]}/downloads/original-jpeg", $"{path}/asset", $"{path}/original-jpeg?assetId={raw}" })
            Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync(wrong, token)).StatusCode);

        var member = await database.AuthorizationGrants.SingleAsync(token);
        member.Role = WorkspaceRole.Curator;
        await database.SaveChangesAsync(token);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync(rawPath, token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fixture.Client.SendAsync(new(HttpMethod.Head, $"{path}/default-jpeg"), token)).StatusCode);
        member.Role = WorkspaceRole.Viewer;
        await database.SaveChangesAsync(token);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync($"{path}/original-jpeg", token)).StatusCode);
        member.Role = WorkspaceRole.Administrator;
        (await database.Captures.SingleAsync(item => item.Id == captures[0], token)).RetentionDisposition = "Trash";
        await database.SaveChangesAsync(token);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync(rawPath, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.SendAsync(new(HttpMethod.Head, $"{path}/hq-jpeg"), token)).StatusCode);

        (await database.Captures.SingleAsync(item => item.Id == captures[0], token)).RetentionDisposition = "Active";
        var erased = await database.Assets.SingleAsync(item => item.Id == raw, token);
        Guid operation = Guid.NewGuid();
        database.PrivacyErasureOperations.Add(new() { Id = operation, RequestedAt = DateTimeOffset.UtcNow, State = "Pending" });
        database.PrivacyErasureAssets.Add(new() { AssetId = raw, CaptureId = captures[0], OperationId = operation,
            SpoolKey = erased.SpoolKey, ExpectedSize = erased.Size, StorageMarker = "synthetic",
            RequestedAt = DateTimeOffset.UtcNow, State = "Waiting" });
        await database.SaveChangesAsync(token);
        using var paired = await fixture.Client.GetAsync($"{path}/original-jpeg", token);
        Assert.Equal(HttpStatusCode.NotFound, paired.StatusCode);
        Assert.Null(paired.Content.Headers.ContentDisposition);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.SendAsync(new(HttpMethod.Head, $"{path}/hq-jpeg"), token)).StatusCode);
    }

    [Theory]
    [InlineData(true, "membership-revoked")]
    [InlineData(false, "permission-denied")]
    public async Task Download_wait_rechecks_membership_and_releases_capacity_on_cancellation(bool revoked, string code)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        await using var fixture = await ConfigurationApiFixture.CreateAsync();
        Guid capture = (await SeedMetadataCapturesAsync(fixture, 1))[0];
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        Guid id = await AddDownloadAssetAsync(fixture, database, sourceId, capture, "lock.jpg", "JPEG", "image/jpeg", [1], token);
        var asset = await database.Assets.SingleAsync(item => item.Id == id, token);
        var locks = fixture.Services.GetRequiredService<IOriginalAssetLock>();
        var member = await database.AuthorizationGrants.SingleAsync(token);
        string path = $"/media/captures/{capture}/downloads/original-jpeg";
        Task<HttpResponseMessage> pending;
        await using (await locks.AcquireExclusiveAsync(id, asset.SpoolKey, token))
        {
            pending = fixture.Client.GetAsync(path, token);
            await OriginalStorageLockPostgresTests.WaitForBlockedAdvisoryLockAsync(database, token);
            using var busy = await fixture.Client.GetAsync(path, token);
            Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode);
            Assert.NotNull(busy.Headers.RetryAfter);
            Assert.Equal(HttpStatusCode.OK, (await fixture.Client.GetAsync("/management/status", token)).StatusCode);
            member.IsActive = !revoked;
            member.Role = WorkspaceRole.Viewer;
            await database.SaveChangesAsync(token);
        }
        using var denied = await pending;
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        if (revoked)
            Assert.Equal("membership-revoked", Assert.Single(denied.Headers.GetValues("X-ShutterSpool-Access-Denial")));
        else
            Assert.False(denied.Headers.Contains("X-ShutterSpool-Access-Denial"));
        var problem = await denied.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal(code, problem.GetProperty("errorCode").GetString());

        member.Role = WorkspaceRole.Owner;
        member.IsActive = true;
        await database.SaveChangesAsync(token);
        await using (await locks.AcquireExclusiveAsync(id, asset.SpoolKey, token))
        using (var disconnect = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            pending = fixture.Client.GetAsync(path, disconnect.Token);
            await OriginalStorageLockPostgresTests.WaitForBlockedAdvisoryLockAsync(database, token);
            await disconnect.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        HttpResponseMessage next;
        do
        {
            next = await fixture.Client.GetAsync(path, token);
            if (next.StatusCode != HttpStatusCode.TooManyRequests) break;
            next.Dispose();
            await Task.Delay(20, token);
        } while (true);
        using (next) Assert.Equal(HttpStatusCode.OK, next.StatusCode);

        database.AssetRemovalOperations.Add(new() { AssetId = id, CaptureId = capture, OperationId = Guid.NewGuid(),
            SpoolKey = asset.SpoolKey, StorageMarker = "synthetic", ExpectedSize = asset.Size, Scope = "original",
            Reason = "window-expired", State = "Authorized", DueAt = DateTimeOffset.UtcNow, AuthorizedAt = DateTimeOffset.UtcNow });
        await database.SaveChangesAsync(token);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync(path, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.SendAsync(new(HttpMethod.Head,
            $"/media/captures/{capture}/downloads/hq-jpeg"), token)).StatusCode);
    }

    [Fact]
    public Task Download_disconnect_after_a_partial_body_releases_the_reader_for_a_full_retry() =>
        VerifyInterruptedDownloadAsync(12 * 1024 * 1024);

    private static async Task VerifyInterruptedDownloadAsync(long length)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken token = timeout.Token;
        await using var fixture = await ConfigurationApiFixture.CreateAsync(useKestrel: true);
        Guid capture = (await SeedMetadataCapturesAsync(fixture, 1))[0];
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid sourceId = await database.Sources.Select(item => item.Id).SingleAsync(token);
        await using var source = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None,
            64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        source.SetLength(length);
        await source.WriteAsync("test"u8.ToArray(), token);
        source.Position = 0;
        var accepted = await fixture.Services.GetRequiredService<IngestService>().AcceptAsync(
            new(sourceId, "large.arw", source, length), token);
        database.CaptureAssets.Add(new() { CaptureId = capture, AssetId = accepted.Asset.Id, IsPrimary = true,
            Role = "RAW", GroupingReason = "synthetic" });
        await database.SaveChangesAsync(token);
        string path = $"/media/captures/{capture}/downloads/asset?assetId={accepted.Asset.Id}";

        using (var response = await fixture.Client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, token))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(length, response.Content.Headers.ContentLength);
            var partial = await response.Content.ReadAsStreamAsync(token);
            byte[] first = new byte[4];
            await partial.ReadExactlyAsync(first, token);
            Assert.Equal("test"u8.ToArray(), first);
            using var busy = await fixture.Client.GetAsync(path, token);
            Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await fixture.Client.GetAsync("/management/access", token)).StatusCode);
        }

        while (true)
        {
            using var retry = await fixture.Client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, token);
            if (retry.StatusCode == HttpStatusCode.TooManyRequests) { await Task.Delay(20, token); continue; }
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            Assert.Equal(length, retry.Content.Headers.ContentLength);
            using var bytes = await retry.Content.ReadAsStreamAsync(token);
            byte[] hash = await System.Security.Cryptography.SHA256.HashDataAsync(bytes, token);
            Assert.Equal(accepted.Asset.Sha256, Convert.ToHexStringLower(hash), ignoreCase: true);
            break;
        }
    }

    private static async Task<Guid> AddDownloadAssetAsync(ConfigurationApiFixture fixture, ShutterSpoolDbContext database,
        Guid sourceId, Guid capture, string name, string role, string mime, byte[] bytes, CancellationToken token)
    {
        var ingest = fixture.Services.GetRequiredService<IngestService>();
        var result = await ingest.AcceptAsync(new(sourceId, name, new MemoryStream(bytes), bytes.Length), token);
        var asset = await database.Assets.SingleAsync(item => item.Id == result.Asset.Id, token);
        asset.DetectedMediaType = mime;
        database.CaptureAssets.Add(new() { CaptureId = capture, AssetId = asset.Id, Role = role,
            IsPrimary = true, GroupingReason = "synthetic" });
        await database.SaveChangesAsync(token);
        return asset.Id;
    }
}
