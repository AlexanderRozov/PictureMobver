using System.Text.Json;
using System.Net;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Downloads;

public enum GalleryDownloadStatus { Pending, Downloading, Completed, Failed, Unavailable }

public sealed record GalleryDownloadQueueItem(
    string SourceId,
    long PostId,
    GalleryPost Post,
    string DestinationDirectory,
    GalleryDownloadStatus Status,
    string? DownloadedPath,
    string? Error,
    DateTimeOffset AddedAtUtc)
{
    public string DisplayLabel => $"{SourceId} #{PostId} · {Status}" +
        (string.IsNullOrWhiteSpace(Error) ? string.Empty : $" · {Error}");
}

/// <summary>Small persistent queue. Each state transition is flushed to disk for crash recovery.</summary>
public sealed class GalleryDownloadQueue
{
    private readonly string _storagePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<GalleryDownloadQueueItem> _items = [];
    private readonly Dictionary<(string SourceId, long PostId), int> _itemIndices = [];
    private readonly Dictionary<string, Queue<(string SourceId, long PostId)>> _pendingBySource = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _contentHashPaths = new(StringComparer.OrdinalIgnoreCase);
    private int _unsavedChanges;
    private DateTimeOffset _lastPersistedAtUtc = DateTimeOffset.MinValue;

    public GalleryDownloadQueue(string? storagePath = null)
    {
        _storagePath = storagePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver", "gallery-download-queue.json");
    }

    public IReadOnlyList<GalleryDownloadQueueItem> Items => _items.ToArray();
    public int PendingCount => _items.Count(x => x.Status is GalleryDownloadStatus.Pending or GalleryDownloadStatus.Downloading);

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _items.Clear();
            _itemIndices.Clear();
            _pendingBySource.Clear();
            _contentHashPaths.Clear();
            if (!File.Exists(_storagePath)) return;
            await using var stream = File.OpenRead(_storagePath);
            var saved = await JsonSerializer.DeserializeAsync(stream, GalleryDownloadQueueJsonContext.Default.ListGalleryDownloadQueueItem, cancellationToken);
            if (saved is not null)
                _items.AddRange(saved.Select(x =>
                    x.Status == GalleryDownloadStatus.Downloading ||
                    (x.Status == GalleryDownloadStatus.Completed &&
                     (string.IsNullOrWhiteSpace(x.DownloadedPath) || (!File.Exists(x.DownloadedPath) && !Directory.Exists(x.DownloadedPath))))
                        ? x with { Status = GalleryDownloadStatus.Pending, DownloadedPath = null, Error = "Recovered after interruption; file is missing." }
                        : x));
            RebuildItemIndexUnsafe();
            RebuildPendingQueuesUnsafe();
            _contentHashPaths.Clear();
            foreach (var completed in _items.Where(x => x.Status == GalleryDownloadStatus.Completed &&
                         !string.IsNullOrWhiteSpace(x.DownloadedPath) && File.Exists(x.DownloadedPath)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var hash = await ComputeSha256Async(completed.DownloadedPath!, cancellationToken);
                    _contentHashPaths.TryAdd(hash, completed.DownloadedPath!);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            await SaveUnsafeAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<int> EnqueueAsync(IEnumerable<GalleryPost> posts, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var added = 0;
            foreach (var post in posts)
            {
                var existingIndex = _itemIndices.TryGetValue((post.SourceId, post.Id), out var foundIndex)
                    ? foundIndex : -1;
                if (existingIndex >= 0)
                {
                    var existing = _items[existingIndex];
                    if (existing.Status is GalleryDownloadStatus.Pending or GalleryDownloadStatus.Downloading)
                        continue;
                    if (existing.Status == GalleryDownloadStatus.Completed &&
                        !string.IsNullOrWhiteSpace(existing.DownloadedPath) &&
                        (File.Exists(existing.DownloadedPath) || Directory.Exists(existing.DownloadedPath)))
                        continue;

                    _items[existingIndex] = existing with
                    {
                        Post = post,
                        DestinationDirectory = destinationDirectory,
                        Status = GalleryDownloadStatus.Pending,
                        DownloadedPath = null,
                        Error = null,
                        AddedAtUtc = DateTimeOffset.UtcNow
                    };
                    EnqueuePendingKeyUnsafe((post.SourceId, post.Id));
                    added++;
                    continue;
                }

                _itemIndices[(post.SourceId, post.Id)] = _items.Count;
                _items.Add(new GalleryDownloadQueueItem(post.SourceId, post.Id, post, destinationDirectory,
                    GalleryDownloadStatus.Pending, null, null, DateTimeOffset.UtcNow));
                EnqueuePendingKeyUnsafe((post.SourceId, post.Id));
                added++;
            }
            if (added > 0) await SaveUnsafeAsync(cancellationToken);
            return added;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> RemoveAsync(IEnumerable<(string SourceId, long PostId)> keys, CancellationToken cancellationToken = default)
    {
        var keySet = keys.ToHashSet();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var removed = _items.RemoveAll(x =>
                keySet.Contains((x.SourceId, x.PostId)) &&
                x.Status != GalleryDownloadStatus.Downloading);
            if (removed > 0)
            {
                RebuildItemIndexUnsafe();
                RebuildPendingQueuesUnsafe();
                await SaveUnsafeAsync(cancellationToken);
            }
            return removed;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> ClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var removed = _items.RemoveAll(x => x.Status != GalleryDownloadStatus.Downloading);
            if (removed > 0)
            {
                RebuildItemIndexUnsafe();
                RebuildPendingQueuesUnsafe();
                await SaveUnsafeAsync(cancellationToken);
            }
            return removed;
        }
        finally { _gate.Release(); }
    }

    public async Task ProcessPendingAsync(IGallerySourceProvider provider, CancellationToken cancellationToken = default, IProgress<GalleryDownloadProgress>? progress = null)
    {
        // A small fixed worker pool keeps the UI responsive while avoiding an aggressive
        // burst against public booru APIs. Per-provider HTTP handlers still enforce connection limits.
        const int workerCount = 3;
        try
        {
            await Task.WhenAll(Enumerable.Range(0, workerCount)
                .Select(_ => ProcessPendingWorkerAsync(provider, cancellationToken, progress)));
        }
        finally
        {
            await _gate.WaitAsync(CancellationToken.None);
            try { if (_unsavedChanges > 0) await SaveUnsafeAsync(CancellationToken.None); }
            finally { _gate.Release(); }
        }
    }

    private async Task ProcessPendingWorkerAsync(
        IGallerySourceProvider provider,
        CancellationToken cancellationToken,
        IProgress<GalleryDownloadProgress>? progress)
    {
        while (true)
        {
            GalleryDownloadQueueItem? item;
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var index = TakeNextPendingIndexUnsafe(provider.SourceId);
                if (index < 0) return;
                item = _items[index] with { Status = GalleryDownloadStatus.Downloading, Error = null };
                _items[index] = item;
                await SaveIfNeededUnsafeAsync(cancellationToken);
            }
            finally { _gate.Release(); }

            try
            {
                progress?.Report(new GalleryDownloadProgress(0, item.Post.FileSize, 0, item.SourceId, item.PostId));
                var path = await DownloadWithRetryAsync(provider, item, progress, cancellationToken);

                var hash = await ComputeSha256Async(path, cancellationToken);
                string finalPath = path;
                await _gate.WaitAsync(cancellationToken);
                try
                {
                    if (_contentHashPaths.TryGetValue(hash, out var existingPath) &&
                        !string.Equals(existingPath, path, StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(existingPath))
                    {
                        if (File.Exists(path)) File.Delete(path);
                        finalPath = existingPath;
                    }
                    else
                    {
                        _contentHashPaths[hash] = path;
                    }

                    var index = _itemIndices.TryGetValue((item.SourceId, item.PostId), out var foundIndex) &&
                        _items[foundIndex].Status == GalleryDownloadStatus.Downloading ? foundIndex : -1;
                    if (index >= 0)
                        _items[index] = _items[index] with
                        {
                            Status = GalleryDownloadStatus.Completed,
                            DownloadedPath = finalPath,
                            Error = string.Equals(finalPath, path, StringComparison.OrdinalIgnoreCase)
                                ? null : $"Duplicate content; reused {Path.GetFileName(finalPath)}"
                        };
                    await SaveIfNeededUnsafeAsync(cancellationToken);
                }
                finally { _gate.Release(); }

                if (provider is not IGalleryProgressSourceProvider)
                    progress?.Report(new GalleryDownloadProgress(item.Post.FileSize ?? 0, item.Post.FileSize, 0, item.SourceId, item.PostId, true));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await UpdateAsync(item, x => x with { Status = GalleryDownloadStatus.Pending, Error = "Paused." }, CancellationToken.None);
                throw;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                await UpdateAsync(item, x => x with
                {
                    Status = GalleryDownloadStatus.Unavailable,
                    Error = "HTTP 404: remote file is unavailable. The post may have been deleted or its file URL may be stale."
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                await UpdateAsync(item, x => x with { Status = GalleryDownloadStatus.Failed, Error = ex.Message }, CancellationToken.None);
            }
        }
    }

    private static async Task<string> DownloadWithRetryAsync(
        IGallerySourceProvider provider,
        GalleryDownloadQueueItem item,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        const int maximumAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return provider is IGalleryProgressSourceProvider progressProvider
                    ? await progressProvider.DownloadWithProgressAsync(item.Post, item.DestinationDirectory, progress, cancellationToken)
                    : await provider.DownloadAsync(item.Post, item.DestinationDirectory, cancellationToken);
            }
            catch (HttpRequestException ex) when (
                attempt < maximumAttempts &&
                (ex.StatusCode is null ||
                 ex.StatusCode == HttpStatusCode.RequestTimeout ||
                 ex.StatusCode == HttpStatusCode.TooManyRequests ||
                 (ex.StatusCode.HasValue && (int)ex.StatusCode.Value >= 500)))
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
            catch (OperationCanceledException) when (
                !cancellationToken.IsCancellationRequested && attempt < maximumAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }
    }

    private async Task UpdateAsync(GalleryDownloadQueueItem original, Func<GalleryDownloadQueueItem, GalleryDownloadQueueItem> update, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var index = _itemIndices.TryGetValue((original.SourceId, original.PostId), out var foundIndex) &&
                _items[foundIndex].Status == GalleryDownloadStatus.Downloading ? foundIndex : -1;
            if (index >= 0)
            {
                _items[index] = update(_items[index]);
                if (_items[index].Status == GalleryDownloadStatus.Pending)
                    EnqueuePendingKeyUnsafe((original.SourceId, original.PostId));
                await SaveIfNeededUnsafeAsync(cancellationToken);
            }
        }
        finally { _gate.Release(); }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }

    private void RebuildItemIndexUnsafe()
    {
        _itemIndices.Clear();
        for (var i = 0; i < _items.Count; i++)
            _itemIndices[(_items[i].SourceId, _items[i].PostId)] = i;
    }

    private void RebuildPendingQueuesUnsafe()
    {
        _pendingBySource.Clear();
        foreach (var item in _items)
            if (item.Status == GalleryDownloadStatus.Pending)
                EnqueuePendingKeyUnsafe((item.SourceId, item.PostId));
    }

    private void EnqueuePendingKeyUnsafe((string SourceId, long PostId) key)
    {
        if (!_pendingBySource.TryGetValue(key.SourceId, out var pending))
            _pendingBySource[key.SourceId] = pending = new Queue<(string SourceId, long PostId)>();
        pending.Enqueue(key);
    }

    private int TakeNextPendingIndexUnsafe(string sourceId)
    {
        if (!_pendingBySource.TryGetValue(sourceId, out var pending))
            return -1;

        while (pending.Count > 0)
        {
            var key = pending.Dequeue();
            if (_itemIndices.TryGetValue(key, out var index) &&
                _items[index].Status == GalleryDownloadStatus.Pending)
                return index;
        }

        return -1;
    }

    private async Task SaveIfNeededUnsafeAsync(CancellationToken cancellationToken)
    {
        _unsavedChanges++;
        if (_unsavedChanges >= 32 ||
            DateTimeOffset.UtcNow - _lastPersistedAtUtc >= TimeSpan.FromSeconds(2))
            await SaveUnsafeAsync(cancellationToken);
    }

    private async Task SaveUnsafeAsync(CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_storagePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = _storagePath + ".tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
                16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, _items, GalleryDownloadQueueJsonContext.Default.ListGalleryDownloadQueueItem, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(tempPath, _storagePath, overwrite: true);
            _unsavedChanges = 0;
            _lastPersistedAtUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}


[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(List<GalleryDownloadQueueItem>))]
internal partial class GalleryDownloadQueueJsonContext : JsonSerializerContext { }
