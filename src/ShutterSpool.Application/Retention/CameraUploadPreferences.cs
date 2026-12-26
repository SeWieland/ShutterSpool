namespace ShutterSpool.Application.Retention;

public sealed record CameraUploadPreferences(long MaximumUploadBytes, int MaximumConcurrentTransfers,
    long InitialUploadBytes = CameraUploadPreferences.DefaultInitialUploadBytes)
{
    public const long DefaultInitialUploadBytes = 64L * 1024 * 1024;
    internal const long GrantIncrement = 64L * 1024 * 1024;
    public const long DefaultUploadBytes = 2L * 1024 * 1024 * 1024;
    public const int DefaultTransfers = 16;

    public const long MaximumInitialUploadBytes = 100L * 1024 * 1024;
}

public readonly record struct CameraUploadCapacity(long FileSizeCeiling, int EdgeSlotCeiling, long StartingReservationBudgetBytes)
{
    public static CameraUploadCapacity From(SpoolQuotaSettings quota, long? allocation, int edgeSlots, bool automaticCleanup)
    {
        long storageLimit = Math.Min(quota.IsActive ? quota.QuotaBytes ?? long.MaxValue : long.MaxValue,
            allocation ?? long.MaxValue);
        long cleanupThreshold = automaticCleanup ? quota.HighWatermarkBytes ?? storageLimit : 0;
        return new(storageLimit, edgeSlots, Math.Max(0, storageLimit - cleanupThreshold));
    }

    public int SlotCeiling(long startingBytes) =>
        startingBytes > 0 ? (int)Math.Min(EdgeSlotCeiling, StartingReservationBudgetBytes / startingBytes) : 0;

    public CameraUploadPreferences Resolve(CameraUploadPreferences preferred)
    {
        long fileSize = Math.Min(preferred.MaximumUploadBytes, FileSizeCeiling);
        long startingBytes = Math.Min(preferred.InitialUploadBytes, Math.Min(fileSize, CameraUploadPreferences.MaximumInitialUploadBytes));
        return new(fileSize, Math.Min(preferred.MaximumConcurrentTransfers, SlotCeiling(startingBytes)), startingBytes);
    }
}
