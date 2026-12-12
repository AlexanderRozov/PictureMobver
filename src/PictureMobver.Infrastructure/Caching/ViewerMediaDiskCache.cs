using PictureMobver.Application.Gallery;

namespace PictureMobver.Infrastructure.Caching;

/// <summary>Bounded LRU cache for verified viewer originals stored on disk, never as byte arrays.</summary>
public sealed class ViewerMediaDiskCache : IViewerMediaCache, IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly IMediaFileStore _fileStore;
    private readonly long _capacityBytes;
    private readonly Dictionary<ViewerMediaCacheKey, ViewerMediaDiskCacheEntry> _entries = [];
    private readonly LinkedList<ViewerMediaCacheKey> _lru = [];
    private long _currentBytes;
    private ViewerMediaCacheKey? _activeKey;
    private bool _disposed;

    public ViewerMediaDiskCache(IMediaFileStore fileStore, long capacityBytes)
    {
        _fileStore = fileStore ?? throw new ArgumentNullException(nameof(fileStore));
        if (capacityBytes <= 0) throw new ArgumentOutOfRangeException(nameof(capacityBytes));
        _capacityBytes = capacityBytes;
    }

    public long CurrentBytes { get { lock (_sync) return _currentBytes; } }
    public int Count { get { lock (_sync) return _entries.Count; } }

    public bool Contains(ViewerMediaCacheKey key)
    {
        lock (_sync) return _entries.ContainsKey(key);
    }

    public bool TryGet(ViewerMediaCacheKey key, out CachedViewerMedia media)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_entries.TryGetValue(key, out var entry) && File.Exists(entry.Media.File.Path))
            {
                _lru.Remove(entry.Node);
                _lru.AddLast(entry.Node);
                media = entry.Media;
                return true;
            }

            if (entry is not null)
            {
                RemoveEntry(key, entry);
                if (_activeKey == key)
                    _activeKey = null;
            }
            media = null!;
            return false;
        }
    }

    public async Task StoreAsync(ViewerMediaCacheKey key, CachedViewerMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        var pathsToDelete = new List<string>();
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_entries.TryGetValue(key, out var previous))
            {
                RemoveEntry(key, previous);
                if (!string.Equals(previous.Media.File.Path, media.File.Path, StringComparison.OrdinalIgnoreCase))
                    pathsToDelete.Add(previous.Media.File.Path);
            }

            var node = _lru.AddLast(key);
            _entries.Add(key, new ViewerMediaDiskCacheEntry(media, node));
            _currentBytes = checked(_currentBytes + media.File.ByteLength);

            TrimToCapacity(pathsToDelete);
        }

        foreach (var path in pathsToDelete.Distinct(StringComparer.OrdinalIgnoreCase))
            await TryDeleteAsync(path).ConfigureAwait(false);
    }

    /// <summary>
    /// Marks the currently displayed original as in-use so a prefetch cannot evict its
    /// staged file while Save/Convert operations still depend on that path.
    /// </summary>
    public async Task SetActiveAsync(ViewerMediaCacheKey? key)
    {
        var pathsToDelete = new List<string>();
        lock (_sync)
        {
            ThrowIfDisposed();
            _activeKey = key;
            if (key is not null && _entries.TryGetValue(key.Value, out var active))
            {
                _lru.Remove(active.Node);
                _lru.AddLast(active.Node);
            }

            TrimToCapacity(pathsToDelete);
        }

        foreach (var path in pathsToDelete.Distinct(StringComparer.OrdinalIgnoreCase))
            await TryDeleteAsync(path).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        string[] paths;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            paths = _entries.Values.Select(entry => entry.Media.File.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            _entries.Clear();
            _lru.Clear();
            _activeKey = null;
            _currentBytes = 0;
        }

        foreach (var path in paths)
            await TryDeleteAsync(path).ConfigureAwait(false);
    }

    private void TrimToCapacity(List<string> pathsToDelete)
    {
        while (_currentBytes > _capacityBytes && _entries.Count > 1)
        {
            var oldestUnpinned = _lru.First;
            while (oldestUnpinned is not null && oldestUnpinned.Value == _activeKey)
                oldestUnpinned = oldestUnpinned.Next;

            // The active original is allowed to exceed the cache budget by itself.
            if (oldestUnpinned is null)
                return;

            var key = oldestUnpinned.Value;
            var entry = _entries[key];
            RemoveEntry(key, entry);
            pathsToDelete.Add(entry.Media.File.Path);
        }
    }

    private void RemoveEntry(ViewerMediaCacheKey key, ViewerMediaDiskCacheEntry entry)
    {
        _entries.Remove(key);
        _lru.Remove(entry.Node);
        _currentBytes -= entry.Media.File.ByteLength;
    }

    private async Task TryDeleteAsync(string path)
    {
        try { await _fileStore.DeleteStagedAsync(path).ConfigureAwait(false); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (InvalidOperationException) { }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
