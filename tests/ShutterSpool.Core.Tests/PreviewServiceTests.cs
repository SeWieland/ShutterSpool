using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Retention;
using ShutterSpool.Application.Spool;

namespace ShutterSpool.Core.Tests;

public sealed class PreviewServiceTests
{
    [Fact]
    public async Task Requested_dimensions_use_separate_derivatives_and_reject_invalid_sizes_before_media_access()
    {
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3)) };
        var service = adapters.CreateService(new PreviewSettings());
        Guid captureId = Guid.NewGuid();
        CancellationToken token = TestContext.Current.CancellationToken;
        await service.GetAsync(captureId, PreviewProfile.Grid, 640, token);
        await service.GetAsync(captureId, PreviewProfile.Grid, 1024, token);
        await service.GetAsync(captureId, PreviewProfile.Grid, 640, token);
        Assert.Equal(2, adapters.GenerationCount);
        Assert.Contains(adapters.Cache.Keys, key => key.EndsWith("grid-00640x00640.webp", StringComparison.Ordinal));
        Assert.Contains(adapters.Cache.Keys, key => key.EndsWith("grid-01024x01024.webp", StringComparison.Ordinal));
        int reads = adapters.ResolutionCount;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetAsync(captureId, PreviewProfile.Grid, 63, token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetAsync(captureId, PreviewProfile.Grid, 4097, token));
        Assert.Equal(reads, adapters.ResolutionCount);
    }

    [Theory]
    [InlineData(63)]
    [InlineData(4097)]
    public void Profile_dimensions_outside_the_documented_range_are_rejected(int width)
    {
        Assert.Throws<InvalidOperationException>(() => new PreviewSettings { GridWidth = width }.Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(129)]
    public void Background_preview_concurrency_rejects_out_of_range_limits(int limit) =>
        Assert.Throws<InvalidOperationException>(() =>
            new PreviewSettings { MaxConcurrentBackgroundGenerations = limit }.Validate());

    [Fact]
    public void Background_preview_concurrency_defaults_to_two_and_leaves_capacity_for_interactive_work()
    {
        var settings = new PreviewSettings();
        Assert.Equal(3, settings.MaxConcurrentGenerations);
        Assert.Equal(2, settings.EffectiveBackgroundConcurrency);
        settings.MaxConcurrentBackgroundGenerations = 128;
        settings.MaxConcurrentGenerations = 128;
        settings.Validate();
        Assert.Equal(127, settings.EffectiveBackgroundConcurrency);
        settings.MaxConcurrentGenerations = 1;
        Assert.Equal(0, settings.EffectiveBackgroundConcurrency);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Preview_cache_requires_a_positive_memory_budget(long bytes)
    {
        Assert.Throws<InvalidOperationException>(() => new PreviewSettings { MemoryCacheBytes = bytes }.Validate());
    }

    [Fact]
    public void Preview_cache_memory_budget_has_a_hard_upper_bound()
    {
        Assert.Throws<InvalidOperationException>(() => new PreviewSettings
        {
            MemoryCacheBytes = (8L << 30) + 1,
        }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PreviewCacheSettings(PreviewCacheMode.Memory, (8L << 30) + 1).Validate());
    }

    [Fact]
    public async Task Persisted_preview_cache_settings_apply_to_startup_and_derivative_keys()
    {
        var settings = new PreviewSettings { GridWidth = 360, GridHeight = 240, AggregateMemoryCacheBytes = 1L << 30 };
        var saved = new PreviewCacheSettings(PreviewCacheMode.Memory, 2L << 30, DetailSize: new(1536, 1536));
        saved.ApplyTo(settings, new SpoolQuotaSettings());

        Assert.Equal(PreviewCacheMode.Memory, settings.CacheMode);
        Assert.Equal((1L << 30), settings.MemoryCacheBytes);
        Assert.Equal(360, settings.GridWidth);
        Assert.Equal(240, settings.GridHeight);
        Assert.Equal(1536, settings.DetailWidth);
        Assert.Equal(1536, settings.DetailHeight);

        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3)) };
        var service = adapters.CreateService(settings);
        Guid captureId = Guid.NewGuid();
        CancellationToken token = TestContext.Current.CancellationToken;
        await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: token);
        await service.GetAsync(captureId, PreviewProfile.Detail, cancellationToken: token);
        Assert.Contains(adapters.Cache.Keys, key => key.EndsWith("grid-00360x00240.webp", StringComparison.Ordinal));
        Assert.Contains(adapters.Cache.Keys, key => key.EndsWith("detail-01536x01536.webp", StringComparison.Ordinal));
    }

    [Fact]
    public void Preview_cache_mode_must_be_supported()
    {
        Assert.Throws<InvalidOperationException>(() => new PreviewSettings { CacheMode = (PreviewCacheMode)99 }.Validate());
    }

    [Fact]
    public void Persisted_preview_cache_values_use_argument_validation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PreviewCacheSettings((PreviewCacheMode)99, 128).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new PreviewCacheSettings(PreviewCacheMode.Memory, 0).Validate());
    }

    [Fact]
    public async Task A_late_JPEG_replaces_pending_without_reusing_the_old_source()
    {
        var adapters = new FakePreviewAdapters { Resolution = new(true, null) };
        var service = adapters.CreateService(new PreviewSettings());
        Guid captureId = Guid.NewGuid();

        Assert.Equal(PreviewState.Pending, (await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken)).State);

        adapters.Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3));
        PreviewResult firstReady = await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(PreviewState.Ready, firstReady.State);
        Assert.True(firstReady.Published);
        Assert.Equal(adapters.Resolution.Source!.AssetId, firstReady.SourceAssetId);
        Assert.Equal(1, adapters.GenerationCount);
        PreviewResult cacheHit = await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(PreviewState.Ready, cacheHit.State);
        Assert.False(cacheHit.Published);
        Assert.Equal(1, adapters.GenerationCount);
        adapters.Cache.Clear();
        Assert.True((await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken)).Published);
        Assert.Equal(2, adapters.GenerationCount);
    }

    [Fact]
    public async Task A_JPEG_replaced_during_generation_cannot_publish_its_old_derivative()
    {
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/old", 3)) };
        adapters.OnGenerate = () => adapters.Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/new", 3));
        var service = adapters.CreateService(new PreviewSettings());

        Guid captureId = Guid.NewGuid();
        Assert.Equal(PreviewState.Pending, (await service.GetAsync(captureId, PreviewProfile.Detail, cancellationToken: TestContext.Current.CancellationToken)).State);
        Assert.Empty(adapters.Cache);
        adapters.OnGenerate = null;

        Assert.Equal(PreviewState.Ready, (await service.GetAsync(captureId, PreviewProfile.Detail, cancellationToken: TestContext.Current.CancellationToken)).State);
        Assert.Equal(PreviewService.CreateCacheKey(captureId, adapters.Resolution.Source!.AssetId, PreviewProfile.Detail,
            new(2048, 2048)), Assert.Single(adapters.Cache.Keys));
    }

    [Fact]
    public async Task A_deleted_cache_is_regenerated_from_the_current_source()
    {
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3)) };
        var service = adapters.CreateService(new PreviewSettings());
        Guid captureId = Guid.NewGuid();

        await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken);
        adapters.Cache.Clear();
        Assert.Equal(PreviewState.Ready, (await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken)).State);
        Assert.Equal(2, adapters.GenerationCount);
    }

    [Fact]
    public async Task Legacy_detail_cache_is_bypassed_by_prewarm_and_high_resolution_requests()
    {
        Guid captureId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(assetId, "spool/jpeg", 3)) };
        string prefix = $"{captureId:N}/{assetId:N}";
        adapters.Cache[$"{prefix}/detail-2048x2048.webp"] = [9];
        adapters.Cache[$"{prefix}/detail-4096x4096.webp"] = [9];
        var service = adapters.CreateService(new PreviewSettings());
        CancellationToken token = TestContext.Current.CancellationToken;

        PreviewWarmResult warm = await service.WarmWithPublicationAsync(captureId, assetId, PreviewProfile.Detail, token);
        PreviewResult detail = await service.GetAsync(captureId, PreviewProfile.Detail, cancellationToken: token);
        PreviewResult overview = await service.GetAsync(captureId, PreviewProfile.Detail, maximumDimension: 4096, cancellationToken: token);

        Assert.Equal(new(PreviewWarmOutcome.Ready, Published: true), warm);
        Assert.Equal(PreviewState.Ready, detail.State);
        Assert.False(detail.Published);
        Assert.Equal(new byte[] { 1, 2, 3 }, detail.Content);
        Assert.Equal(PreviewState.Ready, overview.State);
        Assert.True(overview.Published);
        Assert.Equal(new byte[] { 1, 2, 3 }, overview.Content);
        Assert.Equal(2, adapters.GenerationCount);
    }

    [Fact]
    public async Task Preview_generation_publishes_preparing_and_finishes_the_observation()
    {
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3)) };
        var activity = new RecordingPreviewActivityPublisher();
        Guid captureId = Guid.NewGuid();
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), activity);

        Assert.Equal(PreviewState.Ready, (await service.GetAsync(captureId, PreviewProfile.Grid,
            cancellationToken: TestContext.Current.CancellationToken)).State);
        Assert.Equal(captureId, Assert.Single(activity.Started).CaptureId);
        Assert.Equal(activity.Started[0], Assert.Single(activity.FinishedItems));

        await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Single(activity.Started);
        Assert.Single(activity.FinishedItems);
    }

    [Fact]
    public async Task Changing_a_profile_does_not_serve_its_old_derivative()
    {
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3)) };
        Guid captureId = Guid.NewGuid();
        await adapters.CreateService(new PreviewSettings()).GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken);

        PreviewResult resized = await adapters.CreateService(new PreviewSettings { GridWidth = 640 })
            .GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PreviewState.Ready, resized.State);
        Assert.Equal(2, adapters.GenerationCount);
        Assert.Equal(2, adapters.Cache.Count);
    }

    [Fact]
    public async Task Cache_or_generator_failure_can_be_retried_and_a_later_request_recovers()
    {
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3)), FailGeneration = true };
        var service = adapters.CreateService(new PreviewSettings());
        Guid captureId = Guid.NewGuid();

        Assert.Equal(PreviewState.Retry, (await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken)).State);
        adapters.FailGeneration = false;
        adapters.FailWrite = true;
        Assert.Equal(PreviewState.Retry, (await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken)).State);
        adapters.FailWrite = false;
        Assert.Equal(PreviewState.Ready, (await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    public async Task Generated_preview_is_returned_when_cache_admission_declines_retention()
    {
        var adapters = new FakePreviewAdapters
        {
            Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3)),
            DeclineWrite = true,
        };
        PreviewResult result = await adapters.CreateService(new PreviewSettings()).GetAsync(Guid.NewGuid(),
            PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PreviewState.Ready, result.State);
        Assert.Equal(new byte[] { 1, 2, 3 }, result.Content);
        Assert.False(result.Published);
        Assert.Empty(adapters.Cache);
    }

    [Fact]
    public async Task Fenced_assets_are_not_read_or_prewarmed()
    {
        Guid assetId = Guid.NewGuid();
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(assetId, "spool/jpeg", 3)) };
        var useGate = new PreviewAssetUseGate();
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), useGate: useGate);
        using IDisposable fence = await useGate.FenceAsync(assetId, TestContext.Current.CancellationToken);

        Assert.Equal(PreviewState.Unavailable, (await service.GetAsync(Guid.NewGuid(), PreviewProfile.Grid,
            cancellationToken: TestContext.Current.CancellationToken)).State);
        Assert.Equal(PreviewWarmOutcome.Retry, await service.WarmAsync(Guid.NewGuid(), assetId, PreviewProfile.Grid,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, adapters.GenerationCount);
    }

    [Fact]
    public async Task Queued_interactive_and_background_misses_release_original_locks_until_generation_can_start()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid assetId = Guid.NewGuid();
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(assetId, "spool/jpeg", 3)) };
        var locks = new FakeOriginalAssetLock();
        var useGate = new PreviewAssetUseGate();
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), useGate: useGate, assetLock: locks);
        Guid captureId = Guid.NewGuid();
        using IDisposable slot = await useGate.EnterGenerationAsync(TimeSpan.Zero, token);

        Task<PreviewResult> read = service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: token);
        Task<PreviewWarmOutcome> warm = service.WarmAsync(captureId, assetId, PreviewProfile.Grid, token);

        Assert.False(read.IsCompleted);
        Assert.False(warm.IsCompleted);
        Assert.Equal(0, locks.SharedAcquisitions);
        Assert.Equal(0, adapters.GenerationCount);
        slot.Dispose();

        Assert.Equal(PreviewState.Ready, (await read).State);
        Assert.Equal(PreviewWarmOutcome.Ready, await warm);
        Assert.Equal(1, locks.SharedAcquisitions);
        Assert.Equal(1, adapters.GenerationCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cached_variants_remain_available_during_stalled_generation(bool prewarm)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid captureId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(assetId, "spool/jpeg", 3)) };
        var useGate = new PreviewAssetUseGate();
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), useGate: useGate,
            assetLock: new FakeOriginalAssetLock());
        var other = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/other", 3)) };
        var otherService = new PreviewService(other, other, other, new PreviewSettings(), useGate: useGate,
            assetLock: new FakeOriginalAssetLock());
        Guid otherCaptureId = Guid.NewGuid();
        adapters.Cache[PreviewService.CreateCacheKey(captureId, assetId, PreviewProfile.Grid, new(480, 480))] = [1];
        adapters.Cache[PreviewService.CreateCacheKey(captureId, assetId, PreviewProfile.Detail, new(4096, 4096))] = [2];
        other.Cache[PreviewService.CreateCacheKey(otherCaptureId, other.Resolution.Source!.AssetId,
            PreviewProfile.Detail, new(2048, 2048))] = [3];
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        adapters.OnGenerateAsync = async cancellationToken =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            throw new HttpRequestException("Synthetic image service outage.");
        };
        Task stalled = prewarm
            ? service.WarmAsync(captureId, assetId, PreviewProfile.Detail, token)
            : service.GetAsync(captureId, PreviewProfile.Detail, cancellationToken: token);

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Task<PreviewResult> grid = service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: token);
            Task<PreviewResult> detail = service.GetAsync(captureId, PreviewProfile.Detail, 4096, token);
            Task<PreviewResult> otherDetail = otherService.GetAsync(otherCaptureId, PreviewProfile.Detail, cancellationToken: token);
            Task<PreviewWarmResult> cachedWarm = service.WarmWithPublicationAsync(captureId, assetId, PreviewProfile.Grid, token);

            await Task.WhenAll(grid, detail, otherDetail, cachedWarm).WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(new byte[] { 1 }, (await grid).Content);
            Assert.Equal(new byte[] { 2 }, (await detail).Content);
            Assert.Equal(new byte[] { 3 }, (await otherDetail).Content);
            Assert.Equal(new(PreviewWarmOutcome.Ready, Published: false), await cachedWarm);
            Assert.False(stalled.IsCompleted);
            Assert.Equal(1, adapters.GenerationCount);
            Assert.Equal(0, other.GenerationCount);
        }
        finally
        {
            release.TrySetResult();
            await stalled;
        }

        if (prewarm)
            Assert.Equal(PreviewWarmOutcome.Retry, await (Task<PreviewWarmOutcome>)stalled);
        else
            Assert.Equal(PreviewState.Retry, (await (Task<PreviewResult>)stalled).State);
        adapters.OnGenerateAsync = null;
        Assert.Equal(PreviewState.Ready, (await service.GetAsync(captureId, PreviewProfile.Detail,
            cancellationToken: token)).State);
        Assert.Equal(2, adapters.GenerationCount);
    }

    [Fact]
    public async Task A_source_changed_while_waiting_for_generation_is_checked_again()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid assetId = Guid.NewGuid();
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(assetId, "spool/jpeg", 3)) };
        var useGate = new PreviewAssetUseGate();
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), useGate: useGate,
            assetLock: new FakeOriginalAssetLock());
        using IDisposable slot = await useGate.EnterGenerationAsync(TimeSpan.Zero, token);
        Task<PreviewResult> queued = service.GetAsync(Guid.NewGuid(), PreviewProfile.Grid, cancellationToken: token);
        Assert.False(queued.IsCompleted);
        adapters.Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/new", 3));
        slot.Dispose();

        Assert.Equal(PreviewState.Pending, (await queued).State);
        Assert.Equal(0, adapters.GenerationCount);
        Assert.Empty(adapters.Cache);
    }

    [Fact]
    public async Task Queued_generation_does_not_delay_a_removal_fence_or_resume_inside_it()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid assetId = Guid.NewGuid();
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(assetId, "spool/jpeg", 3)) };
        var useGate = new PreviewAssetUseGate();
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), useGate: useGate,
            assetLock: new FakeOriginalAssetLock());
        using IDisposable slot = await useGate.EnterGenerationAsync(TimeSpan.Zero, token);
        Task<PreviewWarmOutcome> queued = service.WarmAsync(Guid.NewGuid(), assetId, PreviewProfile.Grid, token);
        Assert.False(queued.IsCompleted);

        using IDisposable fence = await useGate.FenceAsync(assetId, token).WaitAsync(TimeSpan.FromSeconds(5), token);
        slot.Dispose();

        Assert.Equal(PreviewWarmOutcome.Retry, await queued);
        Assert.Equal(0, adapters.GenerationCount);
    }

    [Fact]
    public async Task Privacy_erasure_drains_an_active_renderer_and_prevents_publication()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid assetId = Guid.NewGuid(), captureId = Guid.NewGuid();
        var source = new PreviewSource(assetId, "spool/jpeg", 3);
        var useGate = new PreviewAssetUseGate();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adapters = new FakePreviewAdapters
        {
            Resolution = new(true, source),
            OnGenerateAsync = async cancellationToken =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            },
        };
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(),
            useGate: useGate, assetLock: new FakeOriginalAssetLock());
        Task<PreviewResult> generation = service.GetAsync(captureId, PreviewProfile.Detail, cancellationToken: token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            adapters.Resolution = new(true, null, SourceUnavailable: true);
            Task<IDisposable> draining = useGate.FenceAsync(assetId, token);
            Assert.False(draining.IsCompleted);

            var admittedBeforeErasure = await service.GetAsync(captureId, new PreviewResolution(true, source),
                PreviewProfile.Grid, cancellationToken: token);
            Assert.Equal(PreviewState.Missing, admittedBeforeErasure.State);
            release.TrySetResult();
            using IDisposable fence = await draining.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(PreviewState.Unavailable, (await generation).State);
            Assert.Empty(adapters.Cache);
        }
        finally
        {
            release.TrySetResult();
            await generation;
        }
    }

    [Fact]
    public async Task Shared_asset_lock_covers_generation_and_leaves_admitted_cache_hits_unlocked()
    {
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(Guid.NewGuid(), "spool/jpeg", 3)) };
        var locks = new FakeOriginalAssetLock();
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), assetLock: locks);
        Guid captureId = Guid.NewGuid();

        Assert.Equal(PreviewState.Ready, (await service.GetAsync(captureId, PreviewProfile.Grid,
            cancellationToken: TestContext.Current.CancellationToken)).State);
        Assert.Equal(1, adapters.ResolutionCount);
        Assert.Same(locks.LastLease, adapters.CheckedLease);
        Assert.Same(locks.LastLease, adapters.SharedLeaseUsed);
        Assert.True(locks.LastLease!.Disposed);

        Assert.Equal(PreviewState.Ready, (await service.GetAsync(captureId, adapters.Resolution, PreviewProfile.Grid,
            cancellationToken: TestContext.Current.CancellationToken)).State);
        Assert.Equal(1, adapters.ResolutionCount);
        Assert.Same(locks.LastLease, adapters.CheckedLease);
        Assert.Equal(1, locks.SharedAcquisitions);
        Assert.Equal(1, adapters.GenerationCount);
    }

    [Fact]
    public async Task Active_privacy_erasure_fence_rejects_cached_preview_hits_and_prewarm()
    {
        Guid captureId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var adapters = new FakePreviewAdapters { Resolution = new(true, new PreviewSource(assetId, "spool/jpeg", 3)) };
        adapters.Cache[$"{captureId:N}/{assetId:N}/grid-00480x00480.webp"] = [1, 2, 3];
        var locks = new FakeOriginalAssetLock();
        var useGate = new PreviewAssetUseGate();
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), useGate: useGate, assetLock: locks);
        using IDisposable fence = await useGate.FenceAsync(assetId, TestContext.Current.CancellationToken);

        Assert.Equal(PreviewState.Unavailable, (await service.GetAsync(captureId, PreviewProfile.Grid,
            cancellationToken: TestContext.Current.CancellationToken)).State);
        Assert.Equal(PreviewWarmOutcome.Retry, await service.WarmAsync(captureId, assetId, PreviewProfile.Grid,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, adapters.GenerationCount);
        Assert.Equal(0, locks.SharedAcquisitions);
    }

    [Theory]
    [InlineData(false, null, false, PreviewState.Missing, PreviewWarmOutcome.Obsolete)]
    [InlineData(true, null, false, PreviewState.Pending, PreviewWarmOutcome.Obsolete)]
    [InlineData(true, null, true, PreviewState.Unavailable, PreviewWarmOutcome.Retry)]
    [InlineData(true, "spool/new", false, PreviewState.Pending, PreviewWarmOutcome.Obsolete)]
    public async Task A_source_change_under_the_shared_lock_prevents_generation(
        bool captureExists, string? newKey, bool unavailable, PreviewState expected, PreviewWarmOutcome expectedWarmOutcome)
    {
        Guid captureId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var locks = new FakeOriginalAssetLock();
        var changed = new PreviewResolution(captureExists, newKey is null ? null : new PreviewSource(assetId, newKey, 3), unavailable);
        var adapters = new FakePreviewAdapters
        {
            Resolution = new(true, new PreviewSource(assetId, "spool/old", 3)),
            ResolveChange = () => locks.LastLease is { Disposed: false } ? changed : null
        };
        var service = new PreviewService(adapters, adapters, adapters, new PreviewSettings(), assetLock: locks);

        PreviewResult result = await service.GetAsync(captureId, PreviewProfile.Grid, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.State);
        Assert.Null(result.Content);
        Assert.Equal(expectedWarmOutcome, await service.WarmAsync(captureId, assetId, PreviewProfile.Grid,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, adapters.GenerationCount);
    }

    private sealed class FakePreviewAdapters : IPreviewSourceResolver, IPreviewCache, IPreviewGenerator
    {
        public PreviewResolution Resolution { get; set; } = new(false, null);
        public Func<PreviewResolution?>? ResolveChange { get; init; }
        public Action? OnGenerate { get; set; }
        public Func<CancellationToken, Task>? OnGenerateAsync { get; set; }
        public bool FailGeneration { get; set; }
        public bool FailWrite { get; set; }
        public bool DeclineWrite { get; set; }
        public Dictionary<string, byte[]> Cache { get; } = [];
        public int GenerationCount { get; private set; }
        public int ResolutionCount { get; private set; }
        public IOriginalAssetLockLease? CheckedLease { get; private set; }
        public IOriginalAssetLockLease? SharedLeaseUsed { get; private set; }

        public PreviewService CreateService(PreviewSettings settings) => new(this, this, this, settings);

        public Task<PreviewResolution> ResolveAsync(Guid captureId, CancellationToken cancellationToken)
        {
            ResolutionCount++;
            return Task.FromResult(Resolution);
        }
        public Task<LockedPreviewSource> CheckLockedAsync(Guid captureId, IOriginalAssetLockLease sharedLease, CancellationToken cancellationToken)
        {
            CheckedLease = sharedLease;
            var lease = (FakeLockLease)sharedLease;
            PreviewResolution current = ResolveChange?.Invoke() ?? Resolution;
            return Task.FromResult(current switch
            {
                _ when !lease.Available => LockedPreviewSource.OriginalUnavailable,
                { CaptureExists: false } => LockedPreviewSource.CaptureMissing,
                { SourceUnavailable: true } => LockedPreviewSource.SourceUnavailable,
                { Source: { } source } when source.AssetId == lease.AssetId && source.SpoolKey == lease.StorageKey =>
                    LockedPreviewSource.Current,
                _ => LockedPreviewSource.SourceChanged,
            });
        }
        public Task<byte[]?> ReadAsync(string key, PreviewSize size, CancellationToken cancellationToken) => Task.FromResult(Cache.GetValueOrDefault(key));
        public Task<bool> ContainsAsync(string key, PreviewSize size, CancellationToken cancellationToken) => Task.FromResult(Cache.ContainsKey(key));
        public Task<bool> WriteAsync(string key, byte[] content, CancellationToken cancellationToken)
        {
            if (FailWrite) throw new IOException("Synthetic cache outage.");
            if (DeclineWrite) return Task.FromResult(false);
            Cache[key] = content;
            return Task.FromResult(true);
        }
        public async Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, CancellationToken cancellationToken)
        {
            GenerationCount++;
            if (FailGeneration) throw new HttpRequestException("Synthetic Imaginary outage.");
            OnGenerate?.Invoke();
            if (OnGenerateAsync is not null) await OnGenerateAsync(cancellationToken);
            return [1, 2, 3];
        }
        public Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, IOriginalAssetLockLease sharedLease,
            CancellationToken cancellationToken)
        {
            SharedLeaseUsed = sharedLease;
            return GenerateAsync(source, size, cancellationToken);
        }
    }

    private sealed class FakeOriginalAssetLock : IOriginalAssetLock
    {
        public int SharedAcquisitions { get; private set; }
        public bool Available { get; init; } = true;
        public FakeLockLease? LastLease { get; private set; }
        public Task<IOriginalAssetLockLease> AcquireSharedAsync(Guid assetId, string storageKey, CancellationToken cancellationToken)
        {
            SharedAcquisitions++;
            return Task.FromResult<IOriginalAssetLockLease>(LastLease = new FakeLockLease(assetId, storageKey, Available));
        }
        public Task<IOriginalAssetLockLease> AcquireExclusiveAsync(Guid assetId, string storageKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<bool> IsAvailableAsync(IOriginalAssetLockLease sharedLease, CancellationToken cancellationToken) => Task.FromResult(Available);
    }

    private sealed class FakeLockLease(Guid assetId, string storageKey, bool available) : IOriginalAssetLockLease
    {
        public Guid AssetId { get; } = assetId;
        public string StorageKey { get; } = storageKey;
        public bool Available { get; } = available;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private sealed class RecordingPreviewActivityPublisher : IPreviewActivityPublisher
    {
        public List<(Guid CaptureId, Guid AssetId, PreviewProfile Profile)> Started { get; } = [];
        public List<(Guid CaptureId, Guid AssetId, PreviewProfile Profile)> FinishedItems { get; } = [];

        public void Preparing(Guid captureId, Guid assetId, PreviewProfile profile, DateTimeOffset observedAt) =>
            Started.Add((captureId, assetId, profile));

        public void Finished(Guid captureId, Guid assetId, PreviewProfile profile) =>
            FinishedItems.Add((captureId, assetId, profile));
    }
}
