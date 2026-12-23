namespace ShutterSpool.Application.Retention;

public sealed record CameraUploadPreferences(long MaximumUploadBytes, int MaximumConcurrentTransfers,
    long InitialUploadBytes = CameraUploadPreferences.DefaultInitialUploadBytes)
{
    public const long DefaultInitialUploadBytes = 64L * 1024 * 1024;
    internal const long GrantIncrement = 64L * 1024 * 1024;
    public const long DefaultUploadBytes = 2L * 1024 * 1024 * 1024;
    public const int DefaultTransfers = 16;

    public static CameraUploadPreferences Ceiling(int edgeSlots, long? quota, long? allocation)
    {
        long capacity = Math.Min(quota ?? long.MaxValue, allocation ?? long.MaxValue);
        return new(capacity, (int)Math.Min(edgeSlots, capacity), capacity);
    }

    public CameraUploadPreferences Clamp(CameraUploadPreferences ceiling)
    {
        long bytes = Math.Min(MaximumUploadBytes, ceiling.MaximumUploadBytes);
        int slots = Math.Min(MaximumConcurrentTransfers, ceiling.MaximumConcurrentTransfers);
        return new(bytes, slots, Math.Min(InitialUploadBytes, Math.Min(bytes, ceiling.InitialUploadBytes / Math.Max(1, slots))));
    }

    internal long StartingGrant(long? capacity) => Math.Min(InitialUploadBytes,
        Math.Min(MaximumUploadBytes, (capacity ?? long.MaxValue) / MaximumConcurrentTransfers));
}
