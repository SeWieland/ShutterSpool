namespace ShutterSpool.Application.Retention;

public sealed record CameraUploadPreferences(long MaximumUploadBytes, int MaximumConcurrentTransfers)
{
    internal const long GrantIncrement = 64L * 1024 * 1024;
    public const long DefaultUploadBytes = 2L * 1024 * 1024 * 1024;
    public const int DefaultTransfers = 16;

    public static CameraUploadPreferences Ceiling(long deploymentBytes, int deploymentSlots, long? quota, long? allocation)
    {
        long capacity = Math.Min(quota ?? long.MaxValue, allocation ?? long.MaxValue);
        return new(Math.Min(deploymentBytes, capacity), (int)Math.Min(deploymentSlots, capacity));
    }

    public CameraUploadPreferences Clamp(CameraUploadPreferences ceiling) => new(
        Math.Min(MaximumUploadBytes, ceiling.MaximumUploadBytes),
        Math.Min(MaximumConcurrentTransfers, ceiling.MaximumConcurrentTransfers));

    internal long StartingGrant(long? capacity) => Math.Min(GrantIncrement,
        Math.Min(MaximumUploadBytes, (capacity ?? long.MaxValue) / MaximumConcurrentTransfers));
}
