namespace ShutterSpool.Server.Api.Captures;

internal sealed class DownloadSlots
{
    private readonly HashSet<Guid> _active = [];

    public bool TryEnter(Guid workspace)
    {
        lock (_active) return _active.Count < 4 && _active.Add(workspace);
    }

    public void Release(Guid workspace)
    {
        lock (_active) _active.Remove(workspace);
    }
}
