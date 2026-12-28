using ShutterSpool.Application.Preview;

namespace ShutterSpool.Infrastructure.Preview;

internal sealed class MemoryPreviewCache(PreviewSettings settings, MemoryPreviewCache.AggregateBudget aggregate)
    : IPreviewCache, IPreviewAssetCacheInvalidator
{
    private const int MaximumEntryBytes = 4 * 1024 * 1024;
    private readonly long _budget = Math.Min(settings.MemoryCacheBytes, aggregate.Limit);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _leastRecentlyUsed = [];
    private long _retainedBytes;

    public MemoryPreviewCache(PreviewSettings settings) : this(settings, new AggregateBudget(settings.AggregateMemoryCacheBytes)) { }

    public Task<byte[]?> ReadAsync(string key, PreviewSize size, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[]? content = Read(key, size);
        return Task.FromResult<byte[]?>(content is null ? null : [.. content]);
    }

    public Task<bool> ContainsAsync(string key, PreviewSize size, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Read(key, size) is not null);
    }

    private byte[]? Read(string key, PreviewSize size)
    {
        Entry? entry;
        lock (aggregate.Sync)
        {
            if (!_entries.TryGetValue(key, out entry)) return null;
            _leastRecentlyUsed.Remove(entry.WorkspaceNode);
            _leastRecentlyUsed.AddFirst(entry.WorkspaceNode);
            aggregate.Touch(entry);
        }
        return PreviewMediaValidation.IsWebP(entry.Content, size) ? entry.Content : null;
    }

    public Task<bool> WriteAsync(string key, byte[] content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (content.Length is <= 0 or > MaximumEntryBytes) throw new InvalidDataException("Invalid preview output size.");

        long budget = Math.Min(settings.MemoryCacheBytes, aggregate.Limit);
        Entry? entry = content.Length <= budget ? new Entry(this, key, AssetIdFromKey(key), [.. content]) : null;
        lock (aggregate.Sync)
        {
            if (_entries.TryGetValue(key, out Entry? previous)) Remove(previous);
            if (entry is null) return Task.FromResult(false);

            while (_retainedBytes + content.Length > budget)
                Remove(_leastRecentlyUsed.Last!.Value);

            aggregate.Reserve(entry);
            _leastRecentlyUsed.AddFirst(entry.WorkspaceNode);
            _entries.Add(key, entry);
            _retainedBytes += content.Length;
        }
        return Task.FromResult(true);
    }

    public Task RemoveAssetAsync(Guid assetId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (aggregate.Sync)
        {
            foreach (Entry entry in _entries.Values.Where(entry => entry.AssetId == assetId).ToArray())
                Remove(entry);
        }
        return Task.CompletedTask;
    }

    private void Remove(Entry entry)
    {
        _entries.Remove(entry.Key);
        _leastRecentlyUsed.Remove(entry.WorkspaceNode);
        _retainedBytes -= entry.Content.Length;
        aggregate.Release(entry);
    }

    private static Guid? AssetIdFromKey(string key)
    {
        string[] segments = key.Split('/');
        return segments.Length > 1 && Guid.TryParseExact(segments[1], "N", out Guid assetId) ? assetId : null;
    }

    internal sealed class Entry
    {
        public Entry(MemoryPreviewCache owner, string key, Guid? assetId, byte[] content)
        {
            Owner = owner;
            Key = key;
            AssetId = assetId;
            Content = content;
            WorkspaceNode = new(this);
            AggregateNode = new(this);
        }

        public MemoryPreviewCache Owner { get; }
        public string Key { get; }
        public Guid? AssetId { get; }
        public byte[] Content { get; }
        public LinkedListNode<Entry> WorkspaceNode { get; }
        public LinkedListNode<Entry> AggregateNode { get; }
    }

    // One lock protects both eviction orders and counters. Validation and byte copies run outside it.
    internal sealed class AggregateBudget(long limit)
    {
        private readonly LinkedList<Entry> _leastRecentlyUsed = [];
        private long _retainedBytes;

        public long Limit => limit;
        public Lock Sync { get; } = new();

        public void Touch(Entry entry)
        {
            _leastRecentlyUsed.Remove(entry.AggregateNode);
            _leastRecentlyUsed.AddFirst(entry.AggregateNode);
        }

        public void Reserve(Entry entry)
        {
            while (_retainedBytes + entry.Content.Length > Limit)
            {
                Entry oldest = _leastRecentlyUsed.Last!.Value;
                oldest.Owner.Remove(oldest);
            }
            _leastRecentlyUsed.AddFirst(entry.AggregateNode);
            _retainedBytes += entry.Content.Length;
        }

        public void Release(Entry entry)
        {
            _leastRecentlyUsed.Remove(entry.AggregateNode);
            _retainedBytes -= entry.Content.Length;
        }
    }
}
