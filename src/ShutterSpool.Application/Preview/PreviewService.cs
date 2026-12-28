namespace ShutterSpool.Application.Preview;

using ShutterSpool.Application.Spool;

public sealed record PreviewSource(Guid AssetId, string SpoolKey, long Size);
public sealed record PreviewResolution(bool CaptureExists, PreviewSource? Source, bool SourceUnavailable = false);
public sealed record PreviewSize(int Width, int Height);
public enum PreviewProfile { Grid, Detail }
public enum PreviewPrewarmMode { Off, GridOnly, Full }
public enum PreviewCacheMode { Disk, Memory }
public enum PreviewWarmOutcome { Ready, Retry, Invalid, Obsolete }
public sealed record PreviewWarmResult(PreviewWarmOutcome Outcome, bool Published = false);
public sealed class PreviewPermanentException(string message, Exception? inner = null) : IOException(message, inner) { }
public enum PreviewState { Missing, Pending, Unavailable, Ready, Retry }
public sealed record PreviewResult(PreviewState State, byte[]? Content = null, Guid? SourceAssetId = null,
    bool Published = false, bool RequiresRevalidation = false);
public enum LockedPreviewSource { Current, OriginalUnavailable, CaptureMissing, SourceChanged, SourceUnavailable, Fenced }

public interface IPreviewActivityPublisher
{
    void Preparing(Guid captureId, Guid assetId, PreviewProfile profile, DateTimeOffset observedAt);
    void Finished(Guid captureId, Guid assetId, PreviewProfile profile);
}

public interface IPreviewSourceResolver
{
    Task<PreviewResolution> ResolveAsync(Guid captureId, CancellationToken cancellationToken);
    Task<LockedPreviewSource> CheckLockedAsync(Guid captureId, IOriginalAssetLockLease sharedLease, CancellationToken cancellationToken);
}

public interface IPreviewCache
{
    Task<byte[]?> ReadAsync(string key, PreviewSize size, CancellationToken cancellationToken);
    Task<bool> ContainsAsync(string key, PreviewSize size, CancellationToken cancellationToken);
    Task<bool> WriteAsync(string key, byte[] content, CancellationToken cancellationToken);
}

public interface IPreviewAssetCacheInvalidator
{
    Task RemoveAssetAsync(Guid assetId, CancellationToken cancellationToken);
}

public interface IPreviewGenerator
{
    Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, CancellationToken cancellationToken);
    Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, IOriginalAssetLockLease sharedLease,
        CancellationToken cancellationToken) => GenerateAsync(source, size, cancellationToken);
    Task<IPreviewGeneration> ReserveAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IPreviewGeneration>(new DirectPreviewGeneration(this));
}

public interface IPreviewGeneration : IDisposable
{
    Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, IOriginalAssetLockLease? sharedLease,
        CancellationToken cancellationToken);
}

internal sealed class DirectPreviewGeneration(IPreviewGenerator generator) : IPreviewGeneration
{
    public Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, IOriginalAssetLockLease? sharedLease,
        CancellationToken cancellationToken) => sharedLease is null
        ? generator.GenerateAsync(source, size, cancellationToken)
        : generator.GenerateAsync(source, size, sharedLease, cancellationToken);

    public void Dispose() { }
}

public sealed record PreviewPrewarmWork(Guid AssetId, Guid CaptureId, PreviewProfile Profile, Guid LeaseId, int AttemptCount,
    PreviewSize Size);

public interface IPreviewPrewarmStore
{
    Task<PreviewPrewarmWork?> ClaimAsync(PreviewSettings settings, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> FinishAsync(PreviewPrewarmWork work, PreviewWarmOutcome outcome, DateTimeOffset now,
        CancellationToken cancellationToken);
}

public sealed class PreviewSettings
{
    internal const long MaximumMemoryCacheBytes = 8L * 1024 * 1024 * 1024;

    public int GridWidth { get; set; } = 480;
    public int GridHeight { get; set; } = 480;
    public int DetailWidth { get; set; } = 2048;
    public int DetailHeight { get; set; } = 2048;
    public int MaxConcurrentGenerations { get; set; } = 3;
    public int MaxConcurrentBackgroundGenerations { get; set; } = 2;
    public int GenerationQueueTimeoutSeconds { get; set; } = 60;
    public int GenerationTimeoutSeconds { get; set; } = 90;
    public PreviewPrewarmMode PrewarmMode { get; set; } = PreviewPrewarmMode.Full;
    public PreviewCacheMode CacheMode { get; set; } = PreviewCacheMode.Disk;
    public long MemoryCacheBytes { get; set; } = 64L * 1024 * 1024;
    public long AggregateMemoryCacheBytes { get; set; } = MaximumMemoryCacheBytes;

    public int EffectiveBackgroundConcurrency => Math.Min(MaxConcurrentBackgroundGenerations,
        MaxConcurrentGenerations - 1);

    public void Validate()
    {
        if (new[] { GridWidth, GridHeight, DetailWidth, DetailHeight }.Any(dimension => dimension is < 64 or > 4096))
            throw new InvalidOperationException("Preview dimensions must be between 64 and 4096 pixels.");
        if (MaxConcurrentGenerations is < 1 or > 128) throw new InvalidOperationException("Preview concurrency must be between 1 and 128.");
        if (MaxConcurrentBackgroundGenerations is < 1 or > 128)
            throw new InvalidOperationException("Background preview concurrency must be between 1 and 128.");
        if (GenerationQueueTimeoutSeconds is < 1 or > 600 || GenerationTimeoutSeconds is < 1 or > 600)
            throw new InvalidOperationException("Preview timeouts must be between 1 and 600 seconds.");
        if (!Enum.IsDefined(PrewarmMode)) throw new InvalidOperationException("Invalid preview prewarm mode.");
        if (!Enum.IsDefined(CacheMode)) throw new InvalidOperationException("Invalid preview cache mode.");
        ValidateMemoryBudget(MemoryCacheBytes, "Preview memory cache budget");
        ValidateMemoryBudget(AggregateMemoryCacheBytes, "Aggregate preview memory cache budget");
    }

    private static void ValidateMemoryBudget(long bytes, string name)
    {
        if (bytes is <= 0 or > MaximumMemoryCacheBytes)
            throw new InvalidOperationException($"{name} must be between 1 byte and 8 GiB.");
    }
}

public sealed class PreviewService(IPreviewSourceResolver sources, IPreviewCache cache, IPreviewGenerator generator,
    PreviewSettings settings, IPreviewActivityPublisher? activity = null, PreviewAssetUseGate? useGate = null,
    IOriginalAssetLock? assetLock = null)
{
    public Task<PreviewResult> GetAsync(Guid captureId, PreviewProfile profile, int? maximumDimension = null,
        CancellationToken cancellationToken = default) =>
        GetCoreAsync(captureId, null, profile, maximumDimension, cancellationToken);

    public Task<PreviewResult> GetAsync(Guid captureId, PreviewResolution admitted, PreviewProfile profile,
        int? maximumDimension = null, CancellationToken cancellationToken = default) =>
        GetCoreAsync(captureId, admitted, profile, maximumDimension, cancellationToken);

    private async Task<PreviewResult> GetCoreAsync(Guid captureId, PreviewResolution? admitted, PreviewProfile profile,
        int? maximumDimension, CancellationToken cancellationToken)
    {
        if (maximumDimension is < 64 or > 4096) throw new ArgumentOutOfRangeException(nameof(maximumDimension));
        PreviewSize size = maximumDimension is int dimension ? new(dimension, dimension) : SizeFor(profile);

        try
        {
            PreviewResolution resolution = admitted ?? await sources.ResolveAsync(captureId, cancellationToken);
            if (!resolution.CaptureExists) return new(PreviewState.Missing);
            if (resolution.Source is null) return new(resolution.SourceUnavailable ? PreviewState.Unavailable : PreviewState.Pending);

            var (lockedSource, cached) = await CacheCurrentSourceAsync(captureId, resolution.Source, profile, size, cancellationToken);
            if (cached is not null)
                return new(PreviewState.Ready, cached.Content, resolution.Source.AssetId, cached.Published, cached.RequiresRevalidation);
            return new(lockedSource switch
            {
                LockedPreviewSource.CaptureMissing => PreviewState.Missing,
                LockedPreviewSource.SourceChanged or LockedPreviewSource.Fenced when admitted is not null => PreviewState.Missing,
                LockedPreviewSource.SourceChanged => PreviewState.Pending,
                _ => PreviewState.Unavailable,
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is PreviewPermanentException or FileNotFoundException or DirectoryNotFoundException)
        {
            return new(PreviewState.Unavailable);
        }
        catch (Exception)
        {
            return new(PreviewState.Retry);
        }
    }

    public async Task<PreviewWarmOutcome> WarmAsync(Guid captureId, Guid expectedAssetId, PreviewProfile profile,
        CancellationToken cancellationToken) =>
        (await WarmWithPublicationAsync(captureId, expectedAssetId, profile, cancellationToken)).Outcome;

    public async Task<PreviewWarmResult> WarmWithPublicationAsync(Guid captureId, Guid expectedAssetId,
        PreviewProfile profile, CancellationToken cancellationToken)
    {
        PreviewSize size = SizeFor(profile);
        try
        {
            PreviewResolution resolution = await sources.ResolveAsync(captureId, cancellationToken);
            if (!resolution.CaptureExists || resolution.Source?.AssetId != expectedAssetId)
                return new(resolution.SourceUnavailable ? PreviewWarmOutcome.Retry : PreviewWarmOutcome.Obsolete);
            var (lockedSource, cached) = await CacheCurrentSourceAsync(captureId, resolution.Source, profile, size, cancellationToken);
            if (cached is not null)
                return new(PreviewWarmOutcome.Ready, cached.Published);
            return new(lockedSource is LockedPreviewSource.SourceUnavailable or LockedPreviewSource.Fenced
                ? PreviewWarmOutcome.Retry : PreviewWarmOutcome.Obsolete);
        }
        catch (PreviewPermanentException)
        {
            return new(PreviewWarmOutcome.Invalid);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new(PreviewWarmOutcome.Retry);
        }
    }

    private async Task<(LockedPreviewSource Source, CachedPreview? Cached)> CacheCurrentSourceAsync(Guid captureId, PreviewSource source,
        PreviewProfile profile, PreviewSize size, CancellationToken cancellationToken)
    {
        string key = CreateCacheKey(captureId, source.AssetId, profile, size);
        using (IDisposable? use = useGate?.TryEnter(source.AssetId))
        {
            if (useGate is not null && use is null) return (LockedPreviewSource.Fenced, null);
            byte[]? cached = await cache.ReadAsync(key, size, cancellationToken);
            if (cached is not null) return (LockedPreviewSource.Current, new(cached));
        }

        // Wait for generation admission without retaining a database connection or an active Asset use.
        // Once admitted, check source identity and the cache again before opening the original.
        using IDisposable? slot = useGate is null ? null : await useGate.EnterGenerationAsync(
            TimeSpan.FromSeconds(settings.GenerationQueueTimeoutSeconds), cancellationToken);
        using IPreviewGeneration generation = await generator.ReserveAsync(cancellationToken);
        return await GenerateCurrentSourceAsync(captureId, source, profile, size, key, generation, cancellationToken);
    }

    private async Task<(LockedPreviewSource Source, CachedPreview? Cached)> GenerateCurrentSourceAsync(Guid captureId,
        PreviewSource source, PreviewProfile profile, PreviewSize size, string key, IPreviewGeneration generation,
        CancellationToken cancellationToken)
    {
        using IDisposable? use = useGate?.TryEnter(source.AssetId);
        if (useGate is not null && use is null) return (LockedPreviewSource.Fenced, null);

        byte[]? content = await cache.ReadAsync(key, size, cancellationToken);
        if (content is not null)
        {
            var current = await CheckGenerationSourceAsync(captureId, source, null, cancellationToken);
            return (current, current == LockedPreviewSource.Current ? new(content, RequiresRevalidation: true) : null);
        }
        return await GenerateAndCacheAsync(captureId, source, profile, size, key, generation, cancellationToken);
    }

    private async Task<LockedPreviewSource> CheckGenerationSourceAsync(Guid captureId, PreviewSource expected,
        IOriginalAssetLockLease? sharedLease, CancellationToken cancellationToken)
    {
        if (sharedLease is not null) return await sources.CheckLockedAsync(captureId, sharedLease, cancellationToken);
        PreviewResolution current = await sources.ResolveAsync(captureId, cancellationToken);
        if (!current.CaptureExists) return LockedPreviewSource.CaptureMissing;
        if (current.SourceUnavailable) return LockedPreviewSource.SourceUnavailable;
        return current.Source == expected ? LockedPreviewSource.Current : LockedPreviewSource.SourceChanged;
    }

    private PreviewSize SizeFor(PreviewProfile profile) => profile switch
    {
        PreviewProfile.Grid => new(settings.GridWidth, settings.GridHeight),
        PreviewProfile.Detail => new(settings.DetailWidth, settings.DetailHeight),
        _ => throw new ArgumentOutOfRangeException(nameof(profile)),
    };

    // Pad the dimensions to bypass pre-orientation derivatives while keeping both formats removable by older servers.
    public static string CreateCacheKey(Guid captureId, Guid assetId, PreviewProfile profile, PreviewSize size) =>
        $"{captureId:N}/{assetId:N}/{profile.ToString().ToLowerInvariant()}-{size.Width:D5}x{size.Height:D5}.webp";

    private async Task<(LockedPreviewSource Source, CachedPreview? Cached)> GenerateAndCacheAsync(
        Guid captureId, PreviewSource source, PreviewProfile profile,
        PreviewSize size, string key, IPreviewGeneration generation,
        CancellationToken cancellationToken)
    {
        activity?.Preparing(captureId, source.AssetId, profile, DateTimeOffset.UtcNow);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task renewals = activity is null ? Task.CompletedTask : RenewActivityAsync(captureId, source.AssetId, profile, renewal.Token);
        try
        {
            byte[] content;
            await using (IOriginalAssetLockLease? sharedLease = assetLock is null ? null
                : await assetLock.AcquireSharedAsync(source.AssetId, source.SpoolKey, cancellationToken))
            {
                var current = await CheckGenerationSourceAsync(captureId, source, sharedLease, cancellationToken);
                if (current != LockedPreviewSource.Current) return (current, null);
                content = await generation.GenerateAsync(source, size, sharedLease, cancellationToken);
                current = await CheckGenerationSourceAsync(captureId, source, sharedLease, cancellationToken);
                if (current != LockedPreviewSource.Current) return (current, null);
            }
            // The Asset-use lease still fences privacy erasure while the derivative is published.
            bool published = await cache.WriteAsync(key, content, cancellationToken);
            return (LockedPreviewSource.Current, new(content, published, RequiresRevalidation: true));
        }
        finally
        {
            await renewal.CancelAsync();
            try { await renewals; }
            catch (OperationCanceledException) when (renewal.IsCancellationRequested)
            {
                // Stopping the activity timer ends renewal before the finished observation.
            }
            activity?.Finished(captureId, source.AssetId, profile);
        }
    }

    private async Task RenewActivityAsync(Guid captureId, Guid assetId, PreviewProfile profile, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(cancellationToken))
            activity!.Preparing(captureId, assetId, profile, DateTimeOffset.UtcNow);
    }

    private sealed record CachedPreview(byte[] Content, bool Published = false, bool RequiresRevalidation = false);
}
