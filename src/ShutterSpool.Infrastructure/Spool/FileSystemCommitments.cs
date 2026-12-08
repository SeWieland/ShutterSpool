using ShutterSpool.Application.Retention;

namespace ShutterSpool.Infrastructure.Spool;

// All configured roots are fenced by WorkspaceWriterLease before their durable reservations are restored.
internal sealed class FileSystemCommitments
{
    private sealed class Entry(string device, long reserved, long written)
    {
        public string Device { get; } = device;
        public long Reserved = reserved;
        public long Written = written;
        public void RecordWrite(long bytes) => Volatile.Write(ref Written, bytes);
    }

    private readonly Lock gate = new();
    private readonly Dictionary<(Guid Workspace, Guid Operation), Entry> entries = [];

    public long Grant(Guid workspace, Guid operation, ISpoolAccounting accounting, SpoolQuotaReservationCategory category,
        long requested, bool allowPartial)
    {
        string device = accounting.GetCapacityDevice(category);
        lock (gate)
        {
            // Read progress before free space. A concurrent write can only make this observation conservative.
            long pending = entries.Values.Where(entry => entry.Device == device)
                .Sum(entry => Math.Max(0, entry.Reserved - Volatile.Read(ref entry.Written)));
            long available = Math.Max(0, accounting.GetFilesystemHeadroom(category) - pending);
            long grant = Math.Min(available, requested);
            if (grant == 0 || !allowPartial && grant < requested) return 0;
            if (entries.TryGetValue((workspace, operation), out Entry? entry)) entry.Reserved = checked(entry.Reserved + grant);
            else entries.Add((workspace, operation), new(device, grant, 0));
            return grant;
        }
    }

    public Action<long> Writer(Guid workspace, Guid operation)
    {
        lock (gate)
            return entries.TryGetValue((workspace, operation), out Entry? entry) ? entry.RecordWrite
                : throw new IOException("The camera filesystem reservation is unavailable.");
    }

    public void Observe(Guid workspace, Guid operation, string device, long reserved, long written)
    {
        lock (gate)
        {
            if (reserved <= written) entries.Remove((workspace, operation));
            else if (entries.TryGetValue((workspace, operation), out Entry? entry))
            {
                entry.Reserved = reserved;
                if (written > Volatile.Read(ref entry.Written)) entry.RecordWrite(written);
            }
            else entries.Add((workspace, operation), new(device, reserved, written));
        }
    }

    public void Remove(Guid workspace, Guid operation)
    {
        lock (gate) entries.Remove((workspace, operation));
    }

    public void RemoveMissing(Guid workspace, HashSet<Guid> active)
    {
        lock (gate)
            foreach (var key in entries.Keys.Where(key => key.Workspace == workspace && !active.Contains(key.Operation)).ToArray())
                entries.Remove(key);
    }
}
