using PictureMobver.Application.Gallery;

namespace PictureMobver.Infrastructure.Caching;

public readonly record struct ViewerMediaCacheKey(string SourceId, long PostId, int MediaIndex);

public sealed record CachedViewerMedia(StagedMediaFile File, bool IsLocal, bool IsSample);

/// <summary>Bounded LRU cache for verified viewer originals stored on disk, never as byte arrays.</summary>
public sealed class ViewerMediaDiskCache : IAsyncDisposable
{
    private sealed record Entry(CachedViewerMedia Media, LinkedListNode<ViewerMediaCacheKey> Node);

    private readonly object _sync = new();
    private readonly IMediaFileStore _fileStore;
    private readonly long _capacityBytes;
    private readonly Dictionary<ViewerMediaCacheKey, Entry> _entries = [];
    private readonly LinkedList<ViewerMediaCacheKey> _lru = [];
    private long _currentBytes;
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
                RemoveEntry(key, entry);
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
            _entries.Add(key, new Entry(media, node));
            _currentBytes = checked(_currentBytes + media.File.ByteLength);

            while (_currentBytes > _capacityBytes && _entries.Count > 1)
            {
                var oldest = _lru.First!;
                var oldestKey = oldest.Value;
                var entry = _entries[oldestKey];
                RemoveEntry(oldestKey, entry);
                pathsToDelete.Add(entry.Media.File.Path);
            }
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
            _currentBytes = 0;
        }

        foreach (var path in paths)
            await TryDeleteAsync(path).ConfigureAwait(false);
    }

    private void RemoveEntry(ViewerMediaCacheKey key, Entry entry)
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
