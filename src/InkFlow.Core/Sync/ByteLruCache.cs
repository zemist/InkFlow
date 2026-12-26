namespace InkFlow.Core.Sync;

public sealed class ByteLruCache
{
    public const int DefaultMaxItems = 16;
    public const long DefaultMaxTotalBytes = 48L * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _entries;
    private readonly LinkedList<CacheEntry> _lruList = new();

    public int MaxItems { get; }
    public long MaxTotalBytes { get; }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public long TotalBytes
    {
        get
        {
            lock (_gate)
            {
                return _totalBytes;
            }
        }
    }

    private long _totalBytes;

    public ByteLruCache(int maxItems = DefaultMaxItems, long maxTotalBytes = DefaultMaxTotalBytes)
    {
        if (maxItems <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxItems), "MaxItems must be greater than zero.");
        }

        if (maxTotalBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalBytes), "MaxTotalBytes must be greater than zero.");
        }

        MaxItems = maxItems;
        MaxTotalBytes = maxTotalBytes;
        _entries = new Dictionary<string, LinkedListNode<CacheEntry>>(maxItems, StringComparer.Ordinal);
    }

    public bool TryGet(string path, string? version, out byte[] bytes)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(version))
        {
            bytes = [];
            return false;
        }

        var key = BuildKey(path, version);

        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node))
            {
                bytes = [];
                return false;
            }

            _lruList.Remove(node);
            _lruList.AddFirst(node);
            bytes = node.Value.Bytes;
            return true;
        }
    }

    public void Set(string path, string? version, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        if (bytes.LongLength > MaxTotalBytes)
        {
            return;
        }

        var key = BuildKey(path, version);

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existingNode))
            {
                _totalBytes -= existingNode.Value.Bytes.LongLength;
                _lruList.Remove(existingNode);
                _entries.Remove(key);
            }

            while ((_entries.Count >= MaxItems || _totalBytes + bytes.LongLength > MaxTotalBytes) &&
                   _lruList.Last is { } oldestNode)
            {
                _totalBytes -= oldestNode.Value.Bytes.LongLength;
                _entries.Remove(oldestNode.Value.Key);
                _lruList.RemoveLast();
            }

            var newNode = new LinkedListNode<CacheEntry>(new CacheEntry(key, bytes));
            _lruList.AddFirst(newNode);
            _entries.Add(key, newNode);
            _totalBytes += bytes.LongLength;
        }
    }

    public bool Remove(string path, string? version)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var key = BuildKey(path, version);

        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node))
            {
                return false;
            }

            _totalBytes -= node.Value.Bytes.LongLength;
            _lruList.Remove(node);
            _entries.Remove(key);
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _lruList.Clear();
            _totalBytes = 0;
        }
    }

    private static string BuildKey(string path, string version) => $"{path}|{version}";

    private sealed record CacheEntry(string Key, byte[] Bytes);
}
