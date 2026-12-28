using ShutterSpool.Application.Retention;

namespace ShutterSpool.Application.Preview;

public sealed record PreviewCacheSettings(PreviewCacheMode CacheMode, long MemoryCacheBytes,
    PreviewSize? GridSize = null, PreviewSize? DetailSize = null)
{
    public const long MaximumMemoryCacheBytes = PreviewSettings.MaximumMemoryCacheBytes;

    public static PreviewCacheSettings FromRuntime(PreviewSettings settings) => new(settings.CacheMode,
        settings.MemoryCacheBytes, new(settings.GridWidth, settings.GridHeight),
        new(settings.DetailWidth, settings.DetailHeight));

    public static long MemoryLimit(SpoolQuotaSettings quota, long serverCeiling) =>
        Math.Min(serverCeiling, quota.IsActive ? quota.QuotaBytes ?? MaximumMemoryCacheBytes : MaximumMemoryCacheBytes);

    public void Validate()
    {
        if (!Enum.IsDefined(CacheMode)) throw new ArgumentOutOfRangeException(nameof(CacheMode), "Invalid preview cache mode.");
        if (MemoryCacheBytes is <= 0 or > MaximumMemoryCacheBytes)
            throw new ArgumentOutOfRangeException(nameof(MemoryCacheBytes), "Preview memory cache budget must be between 1 byte and 8 GiB.");
        ValidateSize(GridSize, nameof(GridSize));
        ValidateSize(DetailSize, nameof(DetailSize));
    }

    public bool RequiresRestart(PreviewCacheSettings running, long memoryLimit) =>
        CacheMode != running.CacheMode || Math.Min(MemoryCacheBytes, memoryLimit) != running.MemoryCacheBytes
        || GridSize is not null && GridSize != running.GridSize
        || DetailSize is not null && DetailSize != running.DetailSize;

    public void ApplyTo(PreviewSettings settings, SpoolQuotaSettings quota)
    {
        Validate();
        settings.CacheMode = CacheMode;
        settings.MemoryCacheBytes = Math.Min(MemoryCacheBytes, MemoryLimit(quota, settings.AggregateMemoryCacheBytes));
        if (GridSize is not null)
            (settings.GridWidth, settings.GridHeight) = (GridSize.Width, GridSize.Height);
        if (DetailSize is not null)
            (settings.DetailWidth, settings.DetailHeight) = (DetailSize.Width, DetailSize.Height);
        settings.Validate();
    }

    private static void ValidateSize(PreviewSize? size, string name)
    {
        if (size is { Width: < 64 or > 4096 } or { Height: < 64 or > 4096 })
            throw new ArgumentOutOfRangeException(name, "Preview dimensions must be between 64 and 4096 pixels.");
    }
}
