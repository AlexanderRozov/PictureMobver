using Microsoft.Data.Sqlite;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Diagnostics;

namespace PictureMobver.Infrastructure.Downloads;

public enum GalleryDownloadStatus { Pending, Downloading, Completed, Failed, Unavailable }

public enum GalleryDownloadOrder { OldestFirst, NewestFirst, PostIdAscending, PostIdDescending }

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

/// <summary>
/// SQLite-backed durable download queue. State transitions are committed individually,
/// so a large queue does not require rewriting a JSON document after every file.
/// </summary>
public sealed class GalleryDownloadQueue
{
    private readonly string _databasePath;
    private readonly string? _legacyJsonPath;
    private readonly GalleryDownloadOutcomeJournal _outcomeJournal;
    private readonly string _connectionString;
    private readonly ILogger<GalleryDownloadQueue> _logger = PictureMobverLogging.CreateLogger<GalleryDownloadQueue>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<(string SourceId, long PostId), GalleryDownloadQueueItem> _items = new();
    private readonly Dictionary<string, Queue<(string SourceId, long PostId)>> _pendingBySource = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _contentHashPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdaptiveConcurrencyController> _controllers = new(StringComparer.OrdinalIgnoreCase);
    // One application-wide cap; per-provider workers must not multiply the download slots.
    private readonly AdaptiveConcurrencyController _globalDownloadController = new(initialLimit: 3, maximumLimit: 3);
    private bool _initialized;
    private GalleryDownloadOrder _queueOrder = GalleryDownloadOrder.OldestFirst;

    public GalleryDownloadOrder QueueOrder => _queueOrder;

    public GalleryDownloadQueue(string? storagePath = null)
    {
        var defaultDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PictureMobver");
        if (string.IsNullOrWhiteSpace(storagePath))
        {
            _databasePath = Path.Combine(defaultDirectory, "gallery-download-queue.db");
            _legacyJsonPath = Path.Combine(defaultDirectory, "gallery-download-queue.json");
        }
        else if (storagePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            _legacyJsonPath = storagePath;
            _databasePath = storagePath + ".db";
        }
        else
        {
            _databasePath = storagePath;
            _legacyJsonPath = storagePath + ".json";
        }

        _outcomeJournal = new GalleryDownloadOutcomeJournal(_databasePath);
        var directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    public IReadOnlyList<GalleryDownloadQueueItem> Items => _items.Values
        .OrderByDescending(x => x.AddedAtUtc).ToArray();

    public int PendingCount => _items.Values.Count(x =>
        x.Status is GalleryDownloadStatus.Pending or GalleryDownloadStatus.Downloading);

    public (int Pending, int Downloading, int Completed, int Failed, int Unavailable) GetStatusCounts(string sourceId)
    {
        var pending = 0;
        var downloading = 0;
        var completed = 0;
        var failed = 0;
        var unavailable = 0;
        foreach (var item in _items.Values)
        {
            if (!item.SourceId.Equals(sourceId, StringComparison.OrdinalIgnoreCase))
                continue;
            switch (item.Status)
            {
                case GalleryDownloadStatus.Pending: pending++; break;
                case GalleryDownloadStatus.Downloading: downloading++; break;
                case GalleryDownloadStatus.Completed: completed++; break;
                case GalleryDownloadStatus.Failed: failed++; break;
                case GalleryDownloadStatus.Unavailable: unavailable++; break;
            }
        }
        return (pending, downloading, completed, failed, unavailable);
    }


    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized) return;
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE IF NOT EXISTS gallery_download_queue (
                        source_id TEXT NOT NULL,
                        post_id INTEGER NOT NULL,
                        post_json TEXT NOT NULL,
                        destination_directory TEXT NOT NULL,
                        status INTEGER NOT NULL,
                        downloaded_path TEXT NULL,
                        error TEXT NULL,
                        added_at_utc INTEGER NOT NULL,
                        PRIMARY KEY (source_id, post_id)
                    );
                    CREATE INDEX IF NOT EXISTS ix_gallery_queue_status_source
                    ON gallery_download_queue(status, source_id);
                    CREATE TABLE IF NOT EXISTS gallery_content_hashes (
                        content_sha256 TEXT PRIMARY KEY,
                        file_path TEXT NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS gallery_queue_settings (
                        setting_key TEXT PRIMARY KEY,
                        setting_value TEXT NOT NULL
                    );
                    """;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await MigrateLegacyJsonAsync(connection, cancellationToken);
            await using (var settingsCommand = connection.CreateCommand())
            {
                settingsCommand.CommandText = "SELECT setting_value FROM gallery_queue_settings WHERE setting_key='order';";
                var savedOrder = await settingsCommand.ExecuteScalarAsync(cancellationToken) as string;
                if (Enum.TryParse<GalleryDownloadOrder>(savedOrder, ignoreCase: true, out var parsedOrder))
                    _queueOrder = parsedOrder;
            }
            _items.Clear();
            var recoveredItems = new List<GalleryDownloadQueueItem>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT source_id, post_id, post_json, destination_directory,
                           status, downloaded_path, error, added_at_utc
                    FROM gallery_download_queue;
                    """;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var post = JsonSerializer.Deserialize(reader.GetString(2), GalleryDownloadQueueJsonContext.Default.GalleryPost);
                    if (post is null) continue;
                    var item = new GalleryDownloadQueueItem(
                        reader.GetString(0), reader.GetInt64(1), post, reader.GetString(3),
                        (GalleryDownloadStatus)reader.GetInt32(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5),
                        reader.IsDBNull(6) ? null : reader.GetString(6),
                        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)));
                    if (item.Status == GalleryDownloadStatus.Downloading ||
                        (item.Status == GalleryDownloadStatus.Completed &&
                         (string.IsNullOrWhiteSpace(item.DownloadedPath) ||
                          (!File.Exists(item.DownloadedPath) && !Directory.Exists(item.DownloadedPath)))))
                    {
                        item = item with
                        {
                            Status = GalleryDownloadStatus.Pending,
                            DownloadedPath = null,
                            Error = "Recovered after interruption; file is missing."
                        };
                        recoveredItems.Add(item);
                    }
                    _items[(item.SourceId, item.PostId)] = item;
                }
            }
            foreach (var recovered in recoveredItems)
                await UpsertAsync(connection, recovered, cancellationToken);

            RebuildPendingQueues();

            _contentHashPaths.Clear();
            var staleHashPaths = new List<string>();
            await using (var hashCommand = connection.CreateCommand())
            {
                hashCommand.CommandText = "SELECT content_sha256, file_path FROM gallery_content_hashes;";
                await using var hashReader = await hashCommand.ExecuteReaderAsync(cancellationToken);
                while (await hashReader.ReadAsync(cancellationToken))
                {
                    var hash = hashReader.GetString(0);
                    var path = hashReader.GetString(1);
                    if (File.Exists(path) || Directory.Exists(path)) _contentHashPaths.TryAdd(hash, path);
                    else staleHashPaths.Add(hash);
                }
            }
            foreach (var staleHash in staleHashPaths)
            {
                await using var deleteHash = connection.CreateCommand();
                deleteHash.CommandText = "DELETE FROM gallery_content_hashes WHERE content_sha256=$hash;";
                deleteHash.Parameters.AddWithValue("$hash", staleHash);
                await deleteHash.ExecuteNonQueryAsync(cancellationToken);
            }

            var indexedPaths = new HashSet<string>(_contentHashPaths.Values, StringComparer.OrdinalIgnoreCase);
            foreach (var completed in _items.Values.Where(x =>
                         x.Status == GalleryDownloadStatus.Completed &&
                         !string.IsNullOrWhiteSpace(x.DownloadedPath) && (File.Exists(x.DownloadedPath) || Directory.Exists(x.DownloadedPath))))
            {
                if (indexedPaths.Contains(completed.DownloadedPath!)) continue;
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var hash = await ComputeSha256Async(completed.DownloadedPath!, cancellationToken);
                    _contentHashPaths.TryAdd(hash, completed.DownloadedPath!);
                    await UpsertHashAsync(connection, hash, completed.DownloadedPath!, cancellationToken);
                    indexedPaths.Add(completed.DownloadedPath!);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            _initialized = true;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> EnqueueAsync(
        IEnumerable<GalleryPost> posts, string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!_initialized) await LoadAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();
            var added = 0;
            foreach (var post in posts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = (post.SourceId, post.Id);
                if (_items.TryGetValue(key, out var existing))
                {
                    if (existing.Status is GalleryDownloadStatus.Pending or GalleryDownloadStatus.Downloading)
                        continue;
                    if (existing.Status == GalleryDownloadStatus.Completed &&
                        !string.IsNullOrWhiteSpace(existing.DownloadedPath) &&
                        (File.Exists(existing.DownloadedPath) || Directory.Exists(existing.DownloadedPath)))
                        continue;

                    var updated = existing with
                    {
                        Post = post,
                        DestinationDirectory = destinationDirectory,
                        Status = GalleryDownloadStatus.Pending,
                        DownloadedPath = null,
                        Error = null,
                        AddedAtUtc = DateTimeOffset.UtcNow
                    };
                    await UpsertAsync(connection, transaction, updated, cancellationToken);
                    _items[key] = updated;
                    added++;
                    continue;
                }

                var item = new GalleryDownloadQueueItem(post.SourceId, post.Id, post,
                    destinationDirectory, GalleryDownloadStatus.Pending, null, null, DateTimeOffset.UtcNow);
                await UpsertAsync(connection, transaction, item, cancellationToken);
                _items[key] = item;
                added++;
            }
            await transaction.CommitAsync(cancellationToken);
            RebuildPendingQueues();
            return added;
        }
        finally { _gate.Release(); }
    }

    public async Task SetOrderAsync(
        GalleryDownloadOrder order,
        CancellationToken cancellationToken = default)
    {
        if (!_initialized) await LoadAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _queueOrder = order;
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO gallery_queue_settings(setting_key, setting_value)
                VALUES('order', $value)
                ON CONFLICT(setting_key) DO UPDATE SET setting_value=excluded.setting_value;
                """;
            command.Parameters.AddWithValue("$value", order.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);
            RebuildPendingQueues();
        }
        finally { _gate.Release(); }
    }

    public async Task<int> RemoveAsync(
        IEnumerable<(string SourceId, long PostId)> keys,
        CancellationToken cancellationToken = default)
    {
        if (!_initialized) await LoadAsync(cancellationToken);
        var keySet = keys.ToHashSet();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();
            var removed = 0;
            foreach (var key in keySet)
            {
                if (!_items.TryGetValue(key, out var item) || item.Status == GalleryDownloadStatus.Downloading)
                    continue;
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM gallery_download_queue WHERE source_id=$source AND post_id=$id;";
                command.Parameters.AddWithValue("$source", key.SourceId);
                command.Parameters.AddWithValue("$id", key.PostId);
                removed += await command.ExecuteNonQueryAsync(cancellationToken);
                _items.TryRemove(key, out _);
            }
            await transaction.CommitAsync(cancellationToken);
            return removed;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> ClearAsync(CancellationToken cancellationToken = default)
    {
        if (!_initialized) await LoadAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM gallery_download_queue WHERE status <> $downloading;";
            command.Parameters.AddWithValue("$downloading", (int)GalleryDownloadStatus.Downloading);
            var removed = await command.ExecuteNonQueryAsync(cancellationToken);
            foreach (var key in _items.Where(x => x.Value.Status != GalleryDownloadStatus.Downloading)
                         .Select(x => x.Key).ToArray())
                _items.TryRemove(key, out _);
            _pendingBySource.Clear();
            await using var optimize = connection.CreateCommand();
            optimize.CommandText = "PRAGMA optimize;";
            await optimize.ExecuteNonQueryAsync(cancellationToken);
            return removed;
        }
        finally { _gate.Release(); }
    }

    public async Task ProcessPendingAsync(
        IGallerySourceProvider provider,
        CancellationToken cancellationToken = default,
        IProgress<GalleryDownloadProgress>? progress = null)
    {
        if (!_initialized) await LoadAsync(cancellationToken);
        var controller = GetController(provider.SourceId);

        // Each provider has up to three workers, but the shared global gate limits the
        // entire application to three active file downloads across all providers.
        // Retries happen per item; permanent 404s are not requeued.
        const int workerCount = 3;
        var pendingAtStart = _items.Values.Count(item =>
            item.SourceId.Equals(provider.SourceId, StringComparison.OrdinalIgnoreCase) &&
            item.Status is GalleryDownloadStatus.Pending or GalleryDownloadStatus.Downloading);
        _logger.LogInformation("Gallery queue processing started. Source={SourceId} Pending={PendingCount}",
            provider.SourceId, pendingAtStart);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, workerCount)
                .Select(_ => ProcessPendingWorkerAsync(provider, controller, cancellationToken, progress)));
            var completed = _items.Values.Count(item =>
                item.SourceId.Equals(provider.SourceId, StringComparison.OrdinalIgnoreCase) &&
                item.Status == GalleryDownloadStatus.Completed);
            var failed = _items.Values.Count(item =>
                item.SourceId.Equals(provider.SourceId, StringComparison.OrdinalIgnoreCase) &&
                item.Status is GalleryDownloadStatus.Failed or GalleryDownloadStatus.Unavailable);
            _logger.LogInformation("Gallery queue processing finished. Source={SourceId} Completed={CompletedCount} Failed={FailedCount}",
                provider.SourceId, completed, failed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Gallery queue processing paused. Source={SourceId}", provider.SourceId);
            throw;
        }
    }

    public (int Current, int Maximum, int Active) GetConcurrencyStatus(string sourceId)
    {
        // The UI reports the real application-wide limit, not the per-source waiting budget.
        return (_globalDownloadController.CurrentLimit,
            _globalDownloadController.MaximumLimit,
            _globalDownloadController.ActiveCount);
    }

    /// <summary>Shares the provider's adaptive request budget with previews and thumbnails.</summary>
    public ValueTask<IAsyncDisposable> AcquireProviderRequestAsync(
        string sourceId, CancellationToken cancellationToken = default) =>
        GetController(sourceId).AcquireAsync(cancellationToken);

    public void ReportProviderRequestSuccess(string sourceId) =>
        GetController(sourceId).ReportSuccess();

    public void ReportProviderRequestFailure(string sourceId, bool rateLimited = false) =>
        GetController(sourceId).ReportFailure(rateLimited);

    private async Task ProcessPendingWorkerAsync(
        IGallerySourceProvider provider,
        AdaptiveConcurrencyController controller,
        CancellationToken cancellationToken,
        IProgress<GalleryDownloadProgress>? progress)
    {
        while (true)
        {
            GalleryDownloadQueueItem? item;
            await _gate.WaitAsync(cancellationToken);
            try
            {
                item = DequeuePending(provider.SourceId);
                if (item is null) return;
                item = item with { Status = GalleryDownloadStatus.Downloading, Error = null };
                _items[(item.SourceId, item.PostId)] = item;
                await PersistItemAsync(item, cancellationToken);
            }
            finally { _gate.Release(); }

            using var logScope = _logger.BeginScope(new Dictionary<string, object?>
            {
                ["CorrelationId"] = Guid.NewGuid().ToString("N"),
                ["SourceId"] = item.SourceId,
                ["PostId"] = item.PostId
            });
            try
            {
                var existingPath = FindExistingDownloadedPath(provider, item);
                if (existingPath is not null)
                {
                    await UpdateAsync(item, current => current with
                    {
                        Status = GalleryDownloadStatus.Completed,
                        DownloadedPath = existingPath,
                        Error = "Already present in destination; reused local file."
                    }, cancellationToken);
                    await RecordOutcomeSafelyAsync(item, existingPath,
                        GalleryFileNaming.IsSampleFile(existingPath)
                            ? GalleryDownloadOutcomeStatus.Reduced
                            : GalleryDownloadOutcomeStatus.Success, null, cancellationToken);
                    progress?.Report(new GalleryDownloadProgress(
                        item.Post.FileSize ?? 0, item.Post.FileSize, 0, item.SourceId, item.PostId, true));
                    continue;
                }

                progress?.Report(new GalleryDownloadProgress(0, item.Post.FileSize, 0, item.SourceId, item.PostId));
                var downloadResult = await DownloadWithRetriesAsync(provider, item, controller, progress, cancellationToken);
                if (downloadResult.IsFailure)
                {
                    var failure = downloadResult.Error!;
                    var unavailable = failure.Kind == ErrorKind.NotFound;
                    var message = unavailable
                        ? $"Remote media is unavailable: {failure.Message}. URL: {item.Post.FileUrl}"
                        : failure.Message;

                    await UpdateAsync(item, current => current with
                    {
                        Status = unavailable ? GalleryDownloadStatus.Unavailable : GalleryDownloadStatus.Failed,
                        Error = message
                    }, CancellationToken.None);
                    await RecordOutcomeSafelyAsync(item, null, GalleryDownloadOutcomeStatus.Failed,
                        message, CancellationToken.None);

                    if (unavailable)
                    {
                        _logger.LogWarning("Gallery media unavailable. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode}",
                            item.SourceId, item.PostId, failure.Code);
                    }
                    else
                    {
                        _logger.LogError("Gallery media download failed. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode} Error={Error}",
                            item.SourceId, item.PostId, failure.Code, failure.Message);
                    }

                    continue;
                }

                var path = downloadResult.Value!;
                var hash = await ComputeSha256Async(path, cancellationToken);
                await _gate.WaitAsync(cancellationToken);
                try
                {
                    var duplicateOfPath = _contentHashPaths.TryGetValue(hash, out existingPath) &&
                        !string.Equals(existingPath, path, StringComparison.OrdinalIgnoreCase) &&
                        (File.Exists(existingPath) || Directory.Exists(existingPath))
                            ? existingPath
                            : null;
                    if (duplicateOfPath is null)
                        _contentHashPaths[hash] = path;

                    // Keep both physical files. A content match is metadata, not permission
                    // to delete a newly downloaded file or an entire gallery directory.
                    var completed = item with
                    {
                        Status = GalleryDownloadStatus.Completed,
                        DownloadedPath = path,
                        Error = duplicateOfPath is null
                            ? null
                            : $"Duplicate content of {Path.GetFileName(duplicateOfPath)}; both files were retained."
                    };
                    _items[(item.SourceId, item.PostId)] = completed;
                    await PersistItemAsync(completed, cancellationToken);
                    await PersistHashAsync(hash, _contentHashPaths[hash], cancellationToken);
                }
                finally { _gate.Release(); }

                await RecordOutcomeSafelyAsync(item, path,
                    GalleryFileNaming.IsSampleFile(path)
                        ? GalleryDownloadOutcomeStatus.Reduced
                        : GalleryDownloadOutcomeStatus.Success, null, cancellationToken);
                progress?.Report(new GalleryDownloadProgress(item.Post.FileSize ?? 0,
                    item.Post.FileSize, 0, item.SourceId, item.PostId, true));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await UpdateAsync(item, x => x with { Status = GalleryDownloadStatus.Pending, Error = "Paused." }, CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                await UpdateAsync(item, x => x with { Status = GalleryDownloadStatus.Failed, Error = ex.Message }, CancellationToken.None);
                await RecordOutcomeSafelyAsync(item, null, GalleryDownloadOutcomeStatus.Failed, ex.Message, CancellationToken.None);
                _logger.LogError(ex, "Gallery queue processing failed. Source={SourceId} PostId={PostId}",
                    item.SourceId, item.PostId);
            }
        }
    }

    private async Task RecordOutcomeSafelyAsync(
        GalleryDownloadQueueItem item, string? path, GalleryDownloadOutcomeStatus status,
        string? error, CancellationToken cancellationToken)
    {
        try
        {
            await _outcomeJournal.RecordAsync(item.SourceId, item.PostId, 0, status,
                path, error, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            _logger.LogWarning(ex, "Could not write gallery download outcome. Source={SourceId} PostId={PostId}",
                item.SourceId, item.PostId);
            // The queue's own durable state remains authoritative if integrity journaling fails.
        }
    }

    private static string? FindExistingDownloadedPath(
        IGallerySourceProvider provider,
        GalleryDownloadQueueItem item)
    {
        if (!Directory.Exists(item.DestinationDirectory))
            return null;

        var baseStem = $"{item.SourceId}_{item.PostId}";
        var extension = item.Post.FileExtension?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!extension.StartsWith(".", StringComparison.Ordinal))
            extension = "." + extension;
        if (extension.Length is < 2 or > 12 || !extension[1..].All(char.IsAsciiLetterOrDigit))
            extension = ".jpg";

        if (provider is IResumableGalleryDownloadProvider resumable)
        {
            var providerFileName = resumable.GetDownloadFileName(item.Post);
            var providerStem = Path.GetFileNameWithoutExtension(providerFileName);
            if (providerStem.EndsWith(GalleryFileNaming.SampleSuffix, StringComparison.OrdinalIgnoreCase))
                providerStem = providerStem[..^GalleryFileNaming.SampleSuffix.Length];
            if (!string.IsNullOrWhiteSpace(providerStem))
                baseStem = providerStem;
            var providerExtension = Path.GetExtension(providerFileName);
            if (!string.IsNullOrWhiteSpace(providerExtension))
                extension = providerExtension;
        }

        var originalCandidate = Path.Combine(item.DestinationDirectory, baseStem + extension);
        var sampleCandidate = Path.Combine(
            item.DestinationDirectory, baseStem + GalleryFileNaming.SampleSuffix + extension);
        // A reduced sample must not satisfy a request for an original. It remains reusable
        // only when the post itself is explicitly marked as sample-only.
        var candidates = item.Post.IsSample
            ? new[] { originalCandidate, sampleCandidate }
            : new[] { originalCandidate };
        foreach (var candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate) && new FileInfo(candidate).Length > 0 &&
                    HasValidImageHeader(candidate))
                    return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        var galleryDirectory = Path.Combine(item.DestinationDirectory, baseStem);
        if (provider is IGalleryArchiveCompletionProvider archiveProvider)
            return archiveProvider.IsArchiveDownloadComplete(item.Post, item.DestinationDirectory)
                ? galleryDirectory : null;
        return Directory.Exists(galleryDirectory) ? galleryDirectory : null;
    }

    private static bool HasValidImageHeader(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        Span<byte> header = stackalloc byte[16];
        using var stream = File.OpenRead(path);
        var read = stream.Read(header);
        return extension switch
        {
            ".jpg" or ".jpeg" => read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".png" => read >= 8 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            ".gif" => read >= 6 && (header[..6].SequenceEqual("GIF87a"u8) || header[..6].SequenceEqual("GIF89a"u8)),
            ".webp" => read >= 12 && header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 4).SequenceEqual("WEBP"u8),
            ".bmp" => read >= 2 && header[0] == (byte)'B' && header[1] == (byte)'M',
            ".tif" or ".tiff" => read >= 4 &&
                (header[..4].SequenceEqual(new byte[] { 0x49, 0x49, 0x2A, 0x00 }) ||
                 header[..4].SequenceEqual(new byte[] { 0x4D, 0x4D, 0x00, 0x2A })),
            ".avif" => read >= 12 && header.Slice(4, 4).SequenceEqual("ftyp"u8) &&
                (header.Slice(8, 4).SequenceEqual("avif"u8) ||
                 header.Slice(8, 4).SequenceEqual("avis"u8) ||
                 header.Slice(8, 4).SequenceEqual("mif1"u8)),
            _ => false
        };
    }

    private async Task<Result<string>> DownloadWithRetriesAsync(
        IGallerySourceProvider provider,
        GalleryDownloadQueueItem item,
        AdaptiveConcurrencyController controller,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            await using var lease = await controller.AcquireAsync(cancellationToken);
            await using var globalLease = await _globalDownloadController.AcquireAsync(cancellationToken);
            try
            {
                var path = provider is IResumableGalleryDownloadProvider resumableProvider &&
                           resumableProvider.SupportsResumableTransfer
                    ? await resumableProvider.DownloadResumableAsync(item.Post, item.DestinationDirectory, progress, cancellationToken)
                    : provider is IGalleryProgressSourceProvider progressProvider
                        ? await progressProvider.DownloadWithProgressAsync(item.Post, item.DestinationDirectory, progress, cancellationToken)
                        : await provider.DownloadAsync(item.Post, item.DestinationDirectory, cancellationToken);
                controller.ReportSuccess();
                return Result<string>.Success(path);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failure = DownloadFailureClassifier.Classify(ex, DownloadFailureStage.Transport);
                if (!failure.IsRetryable || attempt == maxAttempts)
                {
                    if (failure.IsRetryable)
                        controller.ReportFailure(failure.Category == DownloadFailureCategory.RateLimited);
                    return Result<string>.Failure(failure.ToError());
                }

                controller.ReportFailure(failure.Category == DownloadFailureCategory.RateLimited);
                // Release both concurrency slots while waiting for the shared retry policy.
                await globalLease.DisposeAsync();
                await lease.DisposeAsync();
                var fallbackDelay = GetRetryDelay(attempt, ex is HttpRequestException http ? http.StatusCode : null);
                var delay = failure.GetRetryDelay(fallbackDelay, DateTimeOffset.UtcNow);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken);
            }
        }

        return Result<string>.Failure(Error.Transient("download.retry_exhausted", "Download retry loop exited without a result."));
    }

    private async Task UpdateAsync(
        GalleryDownloadQueueItem original,
        Func<GalleryDownloadQueueItem, GalleryDownloadQueueItem> update,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var key = (original.SourceId, original.PostId);
            if (_items.TryGetValue(key, out var current) && current.Status == GalleryDownloadStatus.Downloading)
            {
                var updated = update(current);
                _items[key] = updated;
                if (updated.Status == GalleryDownloadStatus.Pending)
                    RebuildPendingQueues();
                await PersistItemAsync(updated, cancellationToken);
            }
        }
        finally { _gate.Release(); }
    }

    private void RebuildPendingQueues()
    {
        _pendingBySource.Clear();
        foreach (var group in _items.Values
                     .Where(item => item.Status == GalleryDownloadStatus.Pending)
                     .GroupBy(item => item.SourceId, StringComparer.OrdinalIgnoreCase))
        {
            IOrderedEnumerable<GalleryDownloadQueueItem> ordered = _queueOrder switch
            {
                GalleryDownloadOrder.NewestFirst => group.OrderByDescending(item => item.AddedAtUtc).ThenByDescending(item => item.PostId),
                GalleryDownloadOrder.PostIdAscending => group.OrderBy(item => item.PostId),
                GalleryDownloadOrder.PostIdDescending => group.OrderByDescending(item => item.PostId),
                _ => group.OrderBy(item => item.AddedAtUtc).ThenBy(item => item.PostId)
            };
            _pendingBySource[group.Key] = new Queue<(string SourceId, long PostId)>(
                ordered.Select(item => (item.SourceId, item.PostId)));
        }
    }

    private GalleryDownloadQueueItem? DequeuePending(string sourceId)
    {
        if (!_pendingBySource.TryGetValue(sourceId, out var pending)) return null;
        while (pending.TryDequeue(out var key))
        {
            if (_items.TryGetValue(key, out var item) && item.Status == GalleryDownloadStatus.Pending)
                return item;
        }
        return null;
    }

    private static bool IsRetryable(HttpRequestException exception)
    {
        if (exception.StatusCode is null) return true;
        var statusCode = (int)exception.StatusCode.Value;
        // Do not retry 404: resolve alternate media URLs in the provider instead.
        return statusCode is 408 or 429 or 500 or 502 or 503 or 504 or 509;
    }

    private static TimeSpan GetRetryDelay(int attempt, System.Net.HttpStatusCode? statusCode)
    {
        // Respect throttling with a longer delay; ordinary transient server errors
        // use a short bounded exponential backoff.
        var seconds = statusCode == System.Net.HttpStatusCode.TooManyRequests
            ? Math.Min(2 * (1 << Math.Min(attempt - 1, 3)), 15)
            : Math.Min(1 * (1 << Math.Min(attempt - 1, 3)), 8);
        return TimeSpan.FromSeconds(seconds);
    }

    private AdaptiveConcurrencyController GetController(string sourceId)
    {
        lock (_controllers)
        {
            if (_controllers.TryGetValue(sourceId, out var existing)) return existing;
            // Keep a conservative, predictable limit: three active downloads per source.
            // Per-item retries handle transient failures without replaying permanent 404s.
            const int maximum = 3;
            const int initial = 3;
            return _controllers[sourceId] = new AdaptiveConcurrencyController(initial, maximum);
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
        await pragma.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    private async Task MigrateLegacyJsonAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_legacyJsonPath) || !File.Exists(_legacyJsonPath)) return;
        // A previous migration may already have completed while leaving the legacy file for backup.
        await using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM gallery_download_queue;";
            if (Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken)) > 0) return;
        }

        List<GalleryDownloadQueueItem>? saved;
        await using (var stream = File.OpenRead(_legacyJsonPath))
        {
            saved = await JsonSerializer.DeserializeAsync(
                stream, GalleryDownloadQueueJsonContext.Default.ListGalleryDownloadQueueItem, cancellationToken);
        }
        if (saved is null || saved.Count == 0) return;

        await using var transaction = connection.BeginTransaction();
        foreach (var item in saved)
        {
            var migrated = item.Status == GalleryDownloadStatus.Downloading
                ? item with { Status = GalleryDownloadStatus.Pending, Error = "Recovered from legacy JSON queue." }
                : item;
            await UpsertAsync(connection, transaction, migrated, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        var backupPath = _legacyJsonPath + ".migrated";
        if (!File.Exists(backupPath)) File.Move(_legacyJsonPath, backupPath);
    }

    private async Task PersistHashAsync(string hash, string path, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await UpsertHashAsync(connection, hash, path, cancellationToken);
    }

    private static async Task UpsertHashAsync(
        SqliteConnection connection, string hash, string path, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO gallery_content_hashes(content_sha256, file_path)
            VALUES ($hash, $path)
            ON CONFLICT(content_sha256) DO UPDATE SET file_path=excluded.file_path;
            """;
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$path", path);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task PersistItemAsync(GalleryDownloadQueueItem item, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await UpsertAsync(connection, item, cancellationToken);
    }

    private static async Task UpsertAsync(
        SqliteConnection connection, GalleryDownloadQueueItem item, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO gallery_download_queue
                (source_id, post_id, post_json, destination_directory, status, downloaded_path, error, added_at_utc)
            VALUES ($source, $id, $post, $destination, $status, $path, $error, $added)
            ON CONFLICT(source_id, post_id) DO UPDATE SET
                post_json=excluded.post_json,
                destination_directory=excluded.destination_directory,
                status=excluded.status,
                downloaded_path=excluded.downloaded_path,
                error=excluded.error,
                added_at_utc=excluded.added_at_utc;
            """;
        AddParameters(command, item);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task UpsertAsync(
        SqliteConnection connection, SqliteTransaction transaction,
        GalleryDownloadQueueItem item, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO gallery_download_queue
                (source_id, post_id, post_json, destination_directory, status, downloaded_path, error, added_at_utc)
            VALUES ($source, $id, $post, $destination, $status, $path, $error, $added)
            ON CONFLICT(source_id, post_id) DO UPDATE SET
                post_json=excluded.post_json,
                destination_directory=excluded.destination_directory,
                status=excluded.status,
                downloaded_path=excluded.downloaded_path,
                error=excluded.error,
                added_at_utc=excluded.added_at_utc;
            """;
        AddParameters(command, item);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddParameters(SqliteCommand command, GalleryDownloadQueueItem item)
    {
        command.Parameters.AddWithValue("$source", item.SourceId);
        command.Parameters.AddWithValue("$id", item.PostId);
        command.Parameters.AddWithValue("$post", JsonSerializer.Serialize(item.Post, GalleryDownloadQueueJsonContext.Default.GalleryPost));
        command.Parameters.AddWithValue("$destination", item.DestinationDirectory);
        command.Parameters.AddWithValue("$status", (int)item.Status);
        command.Parameters.AddWithValue("$path", (object?)item.DownloadedPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$error", (object?)item.Error ?? DBNull.Value);
        command.Parameters.AddWithValue("$added", item.AddedAtUtc.ToUnixTimeMilliseconds());
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        if (Directory.Exists(path))
        {
            using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                         .OrderBy(x => Path.GetRelativePath(path, x), StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Encoding.UTF8.GetBytes(Path.GetRelativePath(path, file));
                aggregate.AppendData(relativePath);
                aggregate.AppendData(new byte[] { 0 });
                await using var fileStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var buffer = new byte[128 * 1024];
                int read;
                while ((read = await fileStream.ReadAsync(buffer, cancellationToken)) > 0)
                    aggregate.AppendData(buffer.AsSpan(0, read));
            }
            return Convert.ToHexString(aggregate.GetHashAndReset());
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }
}

/// <summary>
/// Per-source adaptive gate. It halves concurrency and applies cooldown after throttling,
/// then slowly increases concurrency after a sustained run of successful downloads.
/// </summary>
internal sealed class AdaptiveConcurrencyController(int initialLimit, int maximumLimit)
{
    private readonly object _sync = new();
    private TaskCompletionSource _changed = NewSignal();
    private int _limit = initialLimit;
    private int _active;
    private int _successes;
    private int _consecutiveFailures;
    private DateTimeOffset _cooldownUntil = DateTimeOffset.MinValue;

    public int CurrentLimit { get { lock (_sync) return _limit; } }
    public int MaximumLimit => maximumLimit;
    public int ActiveCount { get { lock (_sync) return _active; } }

    public async ValueTask<IAsyncDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task waitTask;
            TimeSpan delay;
            lock (_sync)
            {
                var now = DateTimeOffset.UtcNow;
                delay = _cooldownUntil > now ? _cooldownUntil - now : TimeSpan.Zero;
                if (delay == TimeSpan.Zero && _active < _limit)
                {
                    _active++;
                    return new Lease(this);
                }
                waitTask = _changed.Task;
            }

            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken);
            else
                await waitTask.WaitAsync(cancellationToken);
        }
    }

    public void ReportSuccess()
    {
        lock (_sync)
        {
            _consecutiveFailures = 0;
            if (++_successes >= 10 && _limit < maximumLimit)
            {
                _limit++;
                _successes = 0;
            }
            Pulse();
        }
    }

    public void ReportFailure(bool rateLimited)
    {
        lock (_sync)
        {
            _successes = 0;
            _consecutiveFailures = Math.Min(_consecutiveFailures + 1, 6);
            _limit = Math.Max(1, _limit / 2);
            var seconds = rateLimited
                ? Math.Min(5 * (1 << (_consecutiveFailures - 1)), 60)
                : Math.Min(2 * (1 << (_consecutiveFailures - 1)), 30);
            _cooldownUntil = DateTimeOffset.UtcNow.AddSeconds(seconds);
            Pulse();
        }
    }

    private void Release()
    {
        lock (_sync)
        {
            _active = Math.Max(0, _active - 1);
            Pulse();
        }
    }

    private void Pulse()
    {
        var previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Lease(AdaptiveConcurrencyController owner) : IAsyncDisposable
    {
        private AdaptiveConcurrencyController? _owner = owner;
        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _owner, null)?.Release();
            return ValueTask.CompletedTask;
        }
    }
}


[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<GalleryDownloadQueueItem>))]
[JsonSerializable(typeof(GalleryPost))]
internal partial class GalleryDownloadQueueJsonContext : JsonSerializerContext { }
