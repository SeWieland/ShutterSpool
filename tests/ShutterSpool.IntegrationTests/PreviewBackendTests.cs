using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Captures;
using ShutterSpool.Application.Retention;
using ShutterSpool.Application.Spool;
using ShutterSpool.Infrastructure.Preview;

namespace ShutterSpool.IntegrationTests;

[Collection(MediaTempFileCollection.Name)]
public sealed class PreviewBackendTests
{
    private static readonly byte[] CacheWebP = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");

    [Fact]
    public async Task Invalid_cached_WebP_is_not_served()
    {
        string root = Path.Combine(Path.GetTempPath(), $"m104-cache-{Guid.NewGuid():N}");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShutterSpool:Preview:CacheRootPath"] = root,
            }).Build();
            using var client = new HttpClient(new CountingHandler()) { BaseAddress = new Uri("http://imaginary.test/") };
            var cache = new FileSystemPreviewCache(config);
            string key = $"{Guid.NewGuid():N}/{Guid.NewGuid():N}/grid-480x480.webp";
            byte[] headerOnly = "RIFF\0\0\0\0WEBP"u8.ToArray();

            string path = Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, headerOnly, TestContext.Current.CancellationToken);
            Assert.False(await cache.ContainsAsync(key, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
            Assert.Null(await cache.ReadAsync(key, new PreviewSize(480, 480), TestContext.Current.CancellationToken));

            byte[] valid = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
            await File.WriteAllBytesAsync(path, valid, TestContext.Current.CancellationToken);
            Assert.True(await cache.ContainsAsync(key, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
            Assert.False(await cache.ContainsAsync(key, new PreviewSize(1, 1), TestContext.Current.CancellationToken));
            Assert.Null(await cache.ReadAsync(key, new PreviewSize(1, 1), TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Legacy_disk_lock_does_not_block_reads_writes_or_readiness()
    {
        string root = Directory.CreateTempSubdirectory("shutterspool-preview-").FullName;
        try
        {
            var cache = new FileSystemPreviewCache(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShutterSpool:Preview:CacheRootPath"] = root,
            }).Build());
            string key = $"{Guid.NewGuid():N}/{Guid.NewGuid():N}/grid-480x480.webp";
            CancellationToken token = TestContext.Current.CancellationToken;
            await using (File.Open(Path.Combine(root, ".shutterspool-preview-cache.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(await cache.WriteAsync(key, CacheWebP, token));
                Assert.True(await cache.ContainsAsync(key, new(480, 480), token));
                Assert.Equal(CacheWebP, await cache.ReadAsync(key, new(480, 480), token));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_declined_preview_does_not_dispose_its_quota_scope_twice_if_disposal_fails()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("shutterspool-preview-");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShutterSpool:Preview:CacheRootPath"] = root.FullName,
            }).Build();
            var quota = new DecliningPreviewQuota();
            using var services = new ServiceCollection().AddSingleton<ISpoolQuotaStore>(quota).BuildServiceProvider();
            var failure = new InvalidOperationException("Synthetic quota scope disposal failure.");
            var scope = new ThrowingQuotaScope(services, failure);
            var cache = new FileSystemPreviewCache(config, scope);
            string key = $"{Guid.NewGuid():N}/{Guid.NewGuid():N}/grid-480x480.webp";

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                cache.WriteAsync(key, CacheWebP, TestContext.Current.CancellationToken));

            Assert.Same(failure, error);
            Assert.Equal(1, quota.ReservationAttempts);
            Assert.Equal(1, scope.Disposals);
            Assert.False(File.Exists(Path.Combine(root.FullName, key)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Memory_cache_has_bounded_LRU_entries_and_defensive_reads()
    {
        byte[] webp = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        Guid firstAsset = Guid.NewGuid();
        Guid secondAsset = Guid.NewGuid();
        var cache = new MemoryPreviewCache(new PreviewSettings { MemoryCacheBytes = webp.Length });
        string first = $"{Guid.NewGuid():N}/{firstAsset:N}/grid-480x480.webp";
        string second = $"{Guid.NewGuid():N}/{secondAsset:N}/grid-480x480.webp";

        await cache.WriteAsync(first, webp, TestContext.Current.CancellationToken);
        byte[]? firstRead = await cache.ReadAsync(first, new PreviewSize(480, 480), TestContext.Current.CancellationToken);
        Assert.Equal(webp, firstRead);
        firstRead![0] = 0;
        Assert.Equal(webp, await cache.ReadAsync(first, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
        await cache.WriteAsync(second, webp, TestContext.Current.CancellationToken);

        Assert.Null(await cache.ReadAsync(first, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
        Assert.NotNull(await cache.ReadAsync(second, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Workspace_memory_caches_enforce_both_budgets_under_concurrent_writes()
    {
        byte[] webp = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        var resources = new WorkspacePreviewResources(webp.Length * 3);
        var settings = new PreviewSettings { MemoryCacheBytes = webp.Length * 2 };
        MemoryPreviewCache[] caches = [resources.Cache(Guid.NewGuid(), settings), resources.Cache(Guid.NewGuid(), settings)];
        var size = new PreviewSize(480, 480);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string[] keys = Enumerable.Range(0, 20).Select(index => $"capture/{Guid.NewGuid():N}/{index}").ToArray();

        await Task.WhenAll(caches.SelectMany(cache => keys.Select(key =>
            Task.Run(() => cache.WriteAsync(key, webp, cancellationToken), cancellationToken))));

        bool[][] hits = await Task.WhenAll(caches.Select(cache =>
            Task.WhenAll(keys.Select(key => cache.ContainsAsync(key, size, cancellationToken)))));
        Assert.All(hits, workspace => Assert.InRange(workspace.Count(hit => hit), 1, 2));
        Assert.Equal(3, hits.Sum(workspace => workspace.Count(hit => hit)));
    }

    [Fact]
    public async Task Memory_asset_invalidation_removes_exact_asset_entries()
    {
        byte[] webp = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        Guid assetId = Guid.NewGuid();
        Guid otherAssetId = Guid.NewGuid();
        var cache = new MemoryPreviewCache(new PreviewSettings { MemoryCacheBytes = webp.Length * 2L });
        string key = $"{Guid.NewGuid():N}/{assetId:N}/grid-480x480.webp";
        string otherKey = $"{Guid.NewGuid():N}/{otherAssetId:N}/grid-480x480.webp";
        await cache.WriteAsync(key, webp, TestContext.Current.CancellationToken);
        await cache.WriteAsync(otherKey, webp, TestContext.Current.CancellationToken);

        await cache.RemoveAssetAsync(assetId, TestContext.Current.CancellationToken);

        Assert.Null(await cache.ReadAsync(key, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
        Assert.NotNull(await cache.ReadAsync(otherKey, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Memory_cache_does_not_retain_an_entry_larger_than_its_budget()
    {
        byte[] webp = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        var cache = new MemoryPreviewCache(new PreviewSettings { MemoryCacheBytes = webp.Length - 1 });
        string key = $"{Guid.NewGuid():N}/{Guid.NewGuid():N}/grid-480x480.webp";

        await cache.WriteAsync(key, webp, TestContext.Current.CancellationToken);

        Assert.False(await cache.ContainsAsync(key, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Asset_invalidation_removes_only_that_assets_disk_derivatives()
    {
        string root = Path.Combine(Path.GetTempPath(), $"m205-invalidation-{Guid.NewGuid():N}");
        Guid assetId = Guid.NewGuid();
        Guid otherAssetId = Guid.NewGuid();
        string capture = Guid.NewGuid().ToString("N");
        string target = Path.Combine(root, capture, assetId.ToString("N"));
        string other = Path.Combine(root, capture, otherAssetId.ToString("N"));
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(other);
        await File.WriteAllBytesAsync(Path.Combine(target, "grid-480x480.webp"), [1], TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(target, "notes.txt"), "preserve", TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(other, "grid-480x480.webp"), [2], TestContext.Current.CancellationToken);

        await new FileSystemPreviewCache(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ShutterSpool:Preview:CacheRootPath"] = root,
        }).Build()).RemoveAssetAsync(assetId, TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(target));
        Assert.False(File.Exists(Path.Combine(target, "grid-480x480.webp")));
        Assert.Equal("preserve", await File.ReadAllTextAsync(Path.Combine(target, "notes.txt"), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(other, "grid-480x480.webp")));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task Memory_mode_asset_invalidation_also_removes_lingering_disk_derivatives()
    {
        string root = Path.Combine(Path.GetTempPath(), $"m205-memory-invalidation-{Guid.NewGuid():N}");
        byte[] webp = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        Guid assetId = Guid.NewGuid();
        string key = $"{Guid.NewGuid():N}/{assetId:N}/grid-480x480.webp";
        var memory = new MemoryPreviewCache(new PreviewSettings { MemoryCacheBytes = webp.Length * 2L });
        var disk = new FileSystemPreviewCache(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ShutterSpool:Preview:CacheRootPath"] = root,
        }).Build());
        try
        {
            await memory.WriteAsync(key, webp, TestContext.Current.CancellationToken);
            await disk.WriteAsync(key, webp, TestContext.Current.CancellationToken);
            var invalidator = new PreviewAssetCacheInvalidator(memory, disk);

            await invalidator.RemoveAssetAsync(assetId, TestContext.Current.CancellationToken);

            Assert.Null(await memory.ReadAsync(key, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
            Assert.Null(await disk.ReadAsync(key, new PreviewSize(480, 480), TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_oversized_decoded_JPEG_is_rejected_before_Imaginary_receives_media()
    {
        byte[] jpeg = JpegHeader(20_000, 20_000);
        var handler = new CountingHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
        var settings = new PreviewSettings();
        using var gate = new PreviewGenerationGate(settings);
        var backend = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), client, settings, gate);

        await Assert.ThrowsAsync<PreviewPermanentException>(() => backend.GenerateAsync(
            new PreviewSource(Guid.NewGuid(), "spool/test", jpeg.Length), new PreviewSize(480, 480), TestContext.Current.CancellationToken));
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task Malformed_source_and_oversized_output_fail_without_publishing_a_derivative()
    {
        byte[] jpeg = JpegHeader(1, 1);
        var source = new PreviewSource(Guid.NewGuid(), "spool/test", jpeg.Length);
        var size = new PreviewSize(480, 480);
        var settings = new PreviewSettings();
        using var gate = new PreviewGenerationGate(settings);

        var malformed = new CountingHandler(System.Net.HttpStatusCode.BadRequest);
        using var badClient = new HttpClient(malformed) { BaseAddress = new Uri("http://imaginary.test/") };
        var badBackend = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), badClient, settings, gate);
        await Assert.ThrowsAsync<PreviewPermanentException>(() => badBackend.GenerateAsync(source, size, TestContext.Current.CancellationToken));
        Assert.Equal(1, malformed.Requests);

        var oversized = new CountingHandler(System.Net.HttpStatusCode.OK, new byte[4 * 1024 * 1024 + 1]);
        using var largeClient = new HttpClient(oversized) { BaseAddress = new Uri("http://imaginary.test/") };
        var largeBackend = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), largeClient, settings, gate);
        await Assert.ThrowsAsync<PreviewPermanentException>(() => largeBackend.GenerateAsync(source, size, TestContext.Current.CancellationToken));
        Assert.Equal(1, oversized.Requests);

        var invalidWebP = new CountingHandler(System.Net.HttpStatusCode.OK, "RIFF\0\0\0\0WEBP"u8.ToArray());
        using var invalidClient = new HttpClient(invalidWebP) { BaseAddress = new Uri("http://imaginary.test/") };
        var invalidBackend = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), invalidClient, settings, gate);
        await Assert.ThrowsAsync<InvalidDataException>(() => invalidBackend.GenerateAsync(source, size, TestContext.Current.CancellationToken));
        Assert.Equal(1, invalidWebP.Requests);
    }

    [Fact]
    public async Task Configured_generation_limit_bounds_parallel_uploads()
    {
        byte[] jpeg = JpegHeader(1, 1);
        var settings = new PreviewSettings { MaxConcurrentGenerations = 1, GenerationQueueTimeoutSeconds = 1 };
        using var gate = new PreviewGenerationGate(settings);
        var handler = new BlockingHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
        var backend = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), client, settings, gate);
        var source = new PreviewSource(Guid.NewGuid(), "spool/test", jpeg.Length);
        var size = new PreviewSize(480, 480);

        Task<byte[]> first = backend.GenerateAsync(source, size, TestContext.Current.CancellationToken);
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<TimeoutException>(() => backend.GenerateAsync(source, size, TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.Requests);

        handler.Release.SetResult(true);
        Assert.NotEmpty(await first);
    }

    [Fact]
    public async Task Saturated_Imaginary_capacity_does_not_hold_queued_original_leases_or_block_cached_reads()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        byte[] jpeg = JpegHeader(1, 1);
        var source = new PreviewSource(Guid.NewGuid(), "spool/test", jpeg.Length);
        var settings = new PreviewSettings { MaxConcurrentGenerations = 1 };
        using var gate = new PreviewGenerationGate(settings);
        var handler = new BlockingHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
        var backend = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), client, settings, gate);
        var cache = new MemoryPreviewCache(settings);
        var originals = new PreviewOriginalLeaseProbe(source);
        var service = new PreviewService(originals, cache, backend, settings,
            useGate: new PreviewAssetUseGate(), assetLock: originals);
        Guid captureId = Guid.NewGuid();
        byte[] cached = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        await cache.WriteAsync(PreviewService.CreateCacheKey(captureId, source.AssetId, PreviewProfile.Grid,
            new(480, 480)), cached, token);

        Task<byte[]> first = backend.GenerateAsync(source, new(480, 480), token);
        Task<PreviewResult>? queued = null;
        try
        {
            await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            queued = service.GetAsync(captureId, PreviewProfile.Detail, cancellationToken: token);
            Assert.False(queued.IsCompleted);
            Assert.Equal(0, originals.ActiveLeases);
            Assert.Equal(1, handler.Requests);

            PreviewResult hit = await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: token)
                .WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(PreviewState.Ready, hit.State);
            Assert.Equal(cached, hit.Content);
            Assert.Equal(0, originals.ActiveLeases);
            Assert.Equal(1, handler.Requests);
            Assert.False(queued.IsCompleted);
        }
        finally
        {
            handler.Release.TrySetResult(true);
            await first;
            if (queued is not null) await queued;
        }

        Assert.Equal(PreviewState.Ready, (await queued!).State);
        Assert.Equal(2, handler.Requests);
        Assert.Equal(0, originals.ActiveLeases);
    }

    [Fact]
    public async Task Nonseekable_preview_original_is_spooled_with_a_bounded_buffer()
    {
        byte[] jpeg = JpegHeader(1, 1);
        var handler = new CountingHandler(body: Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA"));
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
        var settings = new PreviewSettings();
        using var gate = new PreviewGenerationGate(settings);
        var generator = new ImaginaryPreviewGenerator(new NonSeekableOriginal(jpeg), client, settings, gate);

        byte[] output = await generator.GenerateAsync(new PreviewSource(Guid.NewGuid(), "spool/test", jpeg.Length),
            new PreviewSize(480, 480), TestContext.Current.CancellationToken);

        Assert.NotEmpty(output);
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task Truncated_JPEG_header_is_rejected_before_upload()
    {
        byte[] jpeg = JpegHeader(1, 1)[..11];
        var handler = new CountingHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
        var settings = new PreviewSettings();
        using var gate = new PreviewGenerationGate(settings);
        var generator = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), client, settings, gate);

        await Assert.ThrowsAsync<PreviewPermanentException>(() => generator.GenerateAsync(
            new PreviewSource(Guid.NewGuid(), "spool/test", jpeg.Length), new PreviewSize(480, 480), TestContext.Current.CancellationToken));
        Assert.Equal(0, handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_upload_sends_the_full_JPEG_and_releases_the_committed_stream_once(bool nonseekable)
    {
        byte[] header = JpegHeader(1, 1);
        byte[] jpeg = [.. header[..2], 0xff, 0xe1, 0, 6, 1, 2, 3, 4, .. header[2..]];
        byte[] webp = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        var original = new CountingOriginal(jpeg, nonseekable);
        var handler = new CountingHandler(body: webp,
            beforeUpload: () => Assert.Equal(nonseekable ? 1 : 0, original.Disposals),
            afterUpload: () => Assert.Equal(1, original.Disposals));
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
        var settings = new PreviewSettings();
        using var gate = new PreviewGenerationGate(settings);
        var generator = new ImaginaryPreviewGenerator(original, client, settings, gate);

        byte[] output = await generator.GenerateAsync(new PreviewSource(Guid.NewGuid(), "spool/test", jpeg.Length),
            new PreviewSize(480, 480), TestContext.Current.CancellationToken);

        Assert.Equal(webp, output);
        Assert.Equal(jpeg, handler.UploadedContent);
        Assert.Equal(1, handler.Requests);
        Assert.Equal(1, original.Disposals);
    }

    [Fact]
    public async Task JPEG_headers_exceeding_the_limit_are_rejected_before_upload()
    {
        byte[] segment = [0xff, 0xe1, 0xff, 0xff, .. new byte[65_533]];
        byte[] jpeg = [0xff, 0xd8, .. Enumerable.Repeat(segment, 17).SelectMany(bytes => bytes), .. JpegHeader(1, 1)[2..]];
        var handler = new CountingHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
        var settings = new PreviewSettings();
        using var gate = new PreviewGenerationGate(settings);
        var generator = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), client, settings, gate);

        await Assert.ThrowsAsync<PreviewPermanentException>(() => generator.GenerateAsync(
            new PreviewSource(Guid.NewGuid(), "spool/test", jpeg.Length), new PreviewSize(480, 480), TestContext.Current.CancellationToken));
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task JPEG_download_checks_limits_completeness_and_stripping_before_releasing_any_output()
    {
        byte[] clean = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/wAALCAACAAMBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAAAP/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AP//Z");
        byte[] tagged = [.. clean[..2], 0xff, 0xfe, 0, 9, .. "private"u8, .. clean[2..]];
        var source = new DownloadSource(Guid.NewGuid(), "spool/synthetic", tagged.Length, "sample.jpg", "image/jpeg");
        var settings = new PreviewSettings { MaxConcurrentGenerations = 1 };
        using var gate = new PreviewGenerationGate(settings);

        async Task<DownloadFile> GenerateAsync(byte[] response, long inputSize)
        {
            var contents = new MemoryStream(tagged);
            var handler = new CountingHandler(body: response, afterUpload: () => Assert.False(contents.CanRead));
            using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
            var generator = new ImaginaryPreviewGenerator(new MemoryOriginal(tagged), client, settings, gate);
            try
            {
                return await generator.GenerateAsync(_ => Task.FromResult(new DownloadFile(source, contents, inputSize)), 4096,
                    TestContext.Current.CancellationToken);
            }
            finally
            {
                Assert.False(contents.CanRead);
                Assert.Equal(inputSize <= 64 * 1024 * 1024 ? 1 : 0, handler.Requests);
            }
        }

        await Assert.ThrowsAsync<DownloadSizeException>(() => GenerateAsync(clean, 64L * 1024 * 1024 + 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => GenerateAsync(clean[..^2], tagged.Length));
        await Assert.ThrowsAsync<InvalidDataException>(() => GenerateAsync(tagged, tagged.Length));
        await Assert.ThrowsAsync<InvalidDataException>(() => GenerateAsync([.. clean, 0xff, 0xd9], tagged.Length));

        byte[] enlarged = clean.ToArray();
        int frame = enlarged.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xff, 0xc0]);
        enlarged[frame + 6] = 3; // Grow the two-pixel height while keeping the three-pixel width.
        await Assert.ThrowsAsync<InvalidDataException>(() => GenerateAsync(enlarged, tagged.Length));

        var ready = await GenerateAsync(clean, tagged.Length);
        await using var saved = new MemoryStream();
        await using (ready.Content) await ready.Content.CopyToAsync(saved, TestContext.Current.CancellationToken);
        Assert.Equal(clean.Length, ready.Length);
        Assert.Equal(clean, saved.ToArray());
    }

    [Fact]
    public async Task Focus_preview_rejects_wrong_dimensions_metadata_and_truncated_or_oversized_output()
    {
        byte[] tiny = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYGAAAAAEAAH2FzhVAAAAAElFTkSuQmCC");
        byte[] comment = Convert.FromBase64String("AAAADHRFWHRwcml2YXRlAGV4aWZGa60J");
        byte[] jpeg = JpegHeader(1, 1);
        byte[] corrupt = tiny.ToArray();
        corrupt[^13] ^= 1; // IDAT checksum.
        foreach (byte[] invalid in new byte[][] { [.. tiny[..33], .. comment, .. tiny[33..]], tiny[..^2], [.. tiny, 0], corrupt })
            await Assert.ThrowsAsync<InvalidDataException>(() => GenerateAsync(jpeg, invalid));
        await Assert.ThrowsAsync<PreviewPermanentException>(() => GenerateAsync(jpeg, new byte[5 * 1024 * 1024 + 1]));
        var center = new CountingHandler(body: tiny);
        await Assert.ThrowsAsync<InvalidDataException>(() => GenerateWithHandlerAsync(JpegHeader(9000, 6000), center));
        Assert.Equal("/extract?left=3988&top=2488&areawidth=1024&areaheight=1024&type=png&stripmeta=true", center.Path);

        static Task<FocusCrop> GenerateAsync(byte[] original, byte[] output) =>
            GenerateWithHandlerAsync(original, new CountingHandler(body: output));

        static async Task<FocusCrop> GenerateWithHandlerAsync(byte[] original, CountingHandler handler)
        {
            using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
            var settings = new PreviewSettings();
            using var gate = new PreviewGenerationGate(settings);
            var generator = new ImaginaryPreviewGenerator(new MemoryOriginal(original), client, settings, gate);
            return await generator.GenerateFocusAsync(new(Guid.NewGuid(), "spool/synthetic", original.Length), 5000, 5000,
                TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(4800, 3200, 6, 2048, 2048, "height=2048")]
    [InlineData(4800, 3200, 6, 4096, 4096, "height=4096")]
    [InlineData(4800, 3200, 6, 1000, 2000, "width=1000")]
    [InlineData(4800, 3200, 2, 4096, 4096, "width=4096")]
    [InlineData(3, 2, 6, 2048, 2048, "height=3")]
    public async Task WebP_preview_fits_the_oriented_JPEG_without_upscaling(
        ushort width, ushort height, byte orientation, int boundWidth, int boundHeight, string expectedEdge)
    {
        byte[] header = JpegHeader(width, height);
        byte[] jpeg = [.. header[..2], 0xff, 0xe1, 0, 34, .. "Exif\0\0"u8, 0x49, 0x49, 42, 0, 8, 0, 0, 0,
            1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0, 0, 0, 0, 0, .. header[2..]];
        byte[] webp = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        var handler = new CountingHandler(body: webp);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://imaginary.test/") };
        var settings = new PreviewSettings();
        using var gate = new PreviewGenerationGate(settings);
        var generator = new ImaginaryPreviewGenerator(new MemoryOriginal(jpeg), client, settings, gate);

        byte[] output = await generator.GenerateAsync(new PreviewSource(Guid.NewGuid(), "spool/synthetic", jpeg.Length),
            new PreviewSize(boundWidth, boundHeight), TestContext.Current.CancellationToken);

        Assert.Equal($"/thumbnail?{expectedEdge}&type=webp&stripmeta=true&nocrop=true", handler.Path);
        Assert.Equal(jpeg, handler.UploadedContent);
        Assert.Equal(webp, output);
    }

    [Fact]
    public async Task Asset_invalidation_removes_both_generations_of_detail_derivatives()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("shutterspool-preview-");
        try
        {
            Guid assetId = Guid.NewGuid();
            string prefix = $"{Guid.NewGuid():N}/{assetId:N}";
            var cache = new FileSystemPreviewCache(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShutterSpool:Preview:CacheRootPath"] = root.FullName,
            }).Build());
            CancellationToken token = TestContext.Current.CancellationToken;
            string legacy = $"{prefix}/detail-2048x2048.webp";
            string current = $"{prefix}/detail-02048x02048.webp";
            Assert.True(await cache.WriteAsync(legacy, CacheWebP, token));
            Assert.True(await cache.WriteAsync(current, CacheWebP, token));

            await cache.RemoveAssetAsync(assetId, token);

            Assert.False(File.Exists(Path.Combine(root.FullName, legacy)));
            Assert.False(File.Exists(Path.Combine(root.FullName, current)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static byte[] JpegHeader(ushort width, ushort height) =>
        [0xff, 0xd8, 0xff, 0xc0, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width,
            3, 1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0, 0xff, 0xd9];

    private sealed class ThrowingQuotaScope(IServiceProvider provider, InvalidOperationException failure)
        : IServiceScopeFactory, IServiceScope
    {
        public IServiceProvider ServiceProvider => provider;
        public int Disposals { get; private set; }
        public IServiceScope CreateScope() => this;

        public void Dispose()
        {
            Disposals++;
            throw failure;
        }
    }

    private sealed class DecliningPreviewQuota : ISpoolQuotaStore
    {
        public int ReservationAttempts { get; private set; }

        public Task<SpoolQuotaSettings> GetSettingsAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SpoolQuotaSettings(IsActive: true, QuotaBytes: 1024, HighWatermarkBytes: 896, RecoveryTargetBytes: 512));

        public Task<bool> TryReserveAsync(SpoolQuotaReservation reservation, CancellationToken cancellationToken)
        {
            ReservationAttempts++;
            return Task.FromResult(false);
        }

        public Task<SpoolQuotaSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SpoolQuotaSettings?> StageSettingsUpdateAsync(int expectedRevision, SpoolQuotaSettings settings,
            bool authorizeStorageMarkerAdoption, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SpoolQuotaSettings?> UpdateSettingsAsync(int expectedRevision, SpoolQuotaSettings settings,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Action<long> GetCameraWriteProgress(Guid operationId) => throw new NotSupportedException();
        public Task<long> GetCameraGrantAsync(Guid operationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<long> GrowCameraGrantAsync(Guid operationId, long writtenBytes, long maximumBytes, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> UpdateReservationAsync(Guid operationId, Guid? assetId, IReadOnlyList<string> spoolKeys,
            long reservedBytes, long writtenBytes, long filesystemReservedBytes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<bool> PublishReservedPreviewAsync(Guid operationId, long actualBytes, Action publish,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task ReleaseUnadmittedReservationAsync(Guid operationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ReleaseReservationAsync(Guid operationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ReconcileReservationsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class MemoryOriginal(byte[] bytes) : ICommittedOriginalReader
    {
        public Task<Stream> OpenReadAsync(string spoolKey, CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream(bytes));
    }

    private sealed class PreviewOriginalLeaseProbe(PreviewSource source) : IPreviewSourceResolver, IOriginalAssetLock
    {
        public int ActiveLeases { get; private set; }

        public Task<PreviewResolution> ResolveAsync(Guid captureId, CancellationToken cancellationToken) =>
            Task.FromResult(new PreviewResolution(true, source));

        public Task<LockedPreviewSource> CheckLockedAsync(Guid captureId, IOriginalAssetLockLease sharedLease,
            CancellationToken cancellationToken) => Task.FromResult(LockedPreviewSource.Current);

        public Task<IOriginalAssetLockLease> AcquireSharedAsync(Guid assetId, string storageKey, CancellationToken cancellationToken)
        {
            ActiveLeases++;
            return Task.FromResult<IOriginalAssetLockLease>(new Lease(assetId, storageKey, () => ActiveLeases--));
        }

        public Task<IOriginalAssetLockLease> AcquireExclusiveAsync(Guid assetId, string storageKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> IsAvailableAsync(IOriginalAssetLockLease sharedLease, CancellationToken cancellationToken) =>
            Task.FromResult(true);

        private sealed class Lease(Guid assetId, string storageKey, Action release) : IOriginalAssetLockLease
        {
            private Action? _release = release;
            public Guid AssetId => assetId;
            public string StorageKey => storageKey;
            public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class NonSeekableOriginal(byte[] bytes) : ICommittedOriginalReader
    {
        public Task<Stream> OpenReadAsync(string spoolKey, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new NonSeekableStream(bytes));
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }

    private sealed class CountingOriginal(byte[] bytes, bool nonseekable) : MemoryStream(bytes), ICommittedOriginalReader
    {
        public int Disposals { get; private set; }
        public override bool CanSeek => !nonseekable && base.CanSeek;
        public Task<Stream> OpenReadAsync(string spoolKey, CancellationToken cancellationToken) => Task.FromResult<Stream>(this);

        protected override void Dispose(bool disposing)
        {
            if (disposing) Disposals++;
            base.Dispose(disposing);
        }
    }

    private sealed class CountingHandler(System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK, byte[]? body = null,
        Action? afterUpload = null, Action? beforeUpload = null) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public string? Path { get; private set; }
        public byte[]? UploadedContent { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Path = request.RequestUri!.PathAndQuery;
            beforeUpload?.Invoke();
            UploadedContent = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            afterUpload?.Invoke();
            return new HttpResponseMessage(status) { Content = new ByteArrayContent(body ?? []) };
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Entered.TrySetResult(true);
            await Release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA")),
            };
        }
    }
}
