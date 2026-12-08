using Microsoft.Data.Sqlite;
using PictureMobver.Application.Results;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Downloads;

/// <summary>SQLite implementation of the gallery queue persistence boundary.</summary>
public sealed class SqliteGalleryDownloadQueuePersistence : IGalleryDownloadQueuePersistence
{
    private readonly string _connectionString;

    public SqliteGalleryDownloadQueuePersistence(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public Task<Result<GalleryDownloadQueueSnapshot>> LoadSnapshotAsync(
        CancellationToken cancellationToken = default) =>
        ExecuteStorageResultAsync(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using (var schema = connection.CreateCommand())
            {
                schema.CommandText = """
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
                await schema.ExecuteNonQueryAsync(cancellationToken);
            }

            var order = GalleryDownloadOrder.OldestFirst;
            await using (var settings = connection.CreateCommand())
            {
                settings.CommandText = "SELECT setting_value FROM gallery_queue_settings WHERE setting_key='order';";
                var savedOrder = await settings.ExecuteScalarAsync(cancellationToken) as string;
                if (Enum.TryParse<GalleryDownloadOrder>(savedOrder, true, out var parsed)) order = parsed;
            }

            var items = new List<GalleryDownloadQueueItem>();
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
                    items.Add(new GalleryDownloadQueueItem(
                        reader.GetString(0), reader.GetInt64(1), post, reader.GetString(3),
                        (GalleryDownloadStatus)reader.GetInt32(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5),
                        reader.IsDBNull(6) ? null : reader.GetString(6),
                        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7))));
                }
            }

            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT content_sha256, file_path FROM gallery_content_hashes;";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    hashes[reader.GetString(0)] = reader.GetString(1);
            }
            return new GalleryDownloadQueueSnapshot(items, order, hashes);
        }, "gallery_queue.load_storage");

    public Task<OperationResult> ImportLegacyItemsAsync(
        IReadOnlyList<GalleryDownloadQueueItem> items, CancellationToken cancellationToken = default) =>
        ExecuteStorageOperationAsync(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();
            await using (var count = connection.CreateCommand())
            {
                count.Transaction = transaction;
                count.CommandText = "SELECT COUNT(*) FROM gallery_download_queue;";
                if (Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken)) > 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return;
                }
            }
            foreach (var item in items)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                AddQueueItem(command, item);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }, "gallery_queue.legacy_import");

    public Task<OperationResult> DeleteHashesAsync(
        IReadOnlyList<string> hashes, CancellationToken cancellationToken = default) =>
        ExecuteStorageOperationAsync(async () =>
        {
            if (hashes.Count == 0) return;
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();
            foreach (var hash in hashes)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM gallery_content_hashes WHERE content_sha256=$hash;";
                command.Parameters.AddWithValue("$hash", hash);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }, "gallery_queue.hash_cleanup");

    public Task<OperationResult> PersistItemsAsync(
        IReadOnlyList<GalleryDownloadQueueItem> items, CancellationToken cancellationToken = default) =>
        ExecuteStorageOperationAsync(async () =>
        {
            if (items.Count == 0) return;
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                AddQueueItem(command, item);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }, "gallery_queue.enqueue_storage");

    public Task<Result<int>> RemoveItemsAsync(
        IReadOnlyList<(string SourceId, long PostId)> keys, CancellationToken cancellationToken = default) =>
        ExecuteStorageResultAsync(async () =>
        {
            if (keys.Count == 0) return 0;
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();
            var removed = 0;
            foreach (var key in keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM gallery_download_queue WHERE source_id=$source AND post_id=$id;";
                command.Parameters.AddWithValue("$source", key.SourceId);
                command.Parameters.AddWithValue("$id", key.PostId);
                removed += await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return removed;
        }, "gallery_queue.remove_storage");

    public Task<Result<int>> ClearItemsAsync(
        GalleryDownloadStatus preservedStatus, CancellationToken cancellationToken = default) =>
        ExecuteStorageResultAsync(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM gallery_download_queue WHERE status <> $preserved;";
            command.Parameters.AddWithValue("$preserved", (int)preservedStatus);
            var removed = await command.ExecuteNonQueryAsync(cancellationToken);
            await using var optimize = connection.CreateCommand();
            optimize.CommandText = "PRAGMA optimize;";
            await optimize.ExecuteNonQueryAsync(cancellationToken);
            return removed;
        }, "gallery_queue.clear_storage");

    public Task<OperationResult> PersistQueueOrderAsync(
        GalleryDownloadOrder order, CancellationToken cancellationToken = default) =>
        ExecuteStorageOperationAsync(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO gallery_queue_settings(setting_key, setting_value)
                VALUES('order', $value)
                ON CONFLICT(setting_key) DO UPDATE SET setting_value=excluded.setting_value;
                """;
            command.Parameters.AddWithValue("$value", order.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }, "gallery_queue.order_storage");

    public Task<OperationResult> PersistItemAsync(
        GalleryDownloadQueueItem item, CancellationToken cancellationToken = default) =>
        ExecuteStorageOperationAsync(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            AddQueueItem(command, item);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }, "gallery_queue.item_storage");

    public Task<OperationResult> PersistHashAsync(
        string hash, string path, CancellationToken cancellationToken = default) =>
        ExecuteStorageOperationAsync(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO gallery_content_hashes(content_sha256, file_path)
                VALUES ($hash, $path)
                ON CONFLICT(content_sha256) DO UPDATE SET file_path=excluded.file_path;
                """;
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$path", path);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }, "gallery_queue.hash_storage");

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
        await pragma.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    private static void AddQueueItem(SqliteCommand command, GalleryDownloadQueueItem item)
    {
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
        command.Parameters.AddWithValue("$source", item.SourceId);
        command.Parameters.AddWithValue("$id", item.PostId);
        command.Parameters.AddWithValue("$post", JsonSerializer.Serialize(item.Post, GalleryDownloadQueueJsonContext.Default.GalleryPost));
        command.Parameters.AddWithValue("$destination", item.DestinationDirectory);
        command.Parameters.AddWithValue("$status", (int)item.Status);
        command.Parameters.AddWithValue("$path", (object?)item.DownloadedPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$error", (object?)item.Error ?? DBNull.Value);
        command.Parameters.AddWithValue("$added", item.AddedAtUtc.ToUnixTimeMilliseconds());
    }

    private static async Task<OperationResult> ExecuteStorageOperationAsync(Func<Task> operation, string errorCode)
    {
        try { await operation(); return OperationResult.Success(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException)
        { return OperationResult.Failure(Error.Storage(errorCode, exception.Message)); }
    }

    private static async Task<Result<T>> ExecuteStorageResultAsync<T>(Func<Task<T>> operation, string errorCode)
    {
        try { return Result<T>.Success(await operation()); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException or JsonException)
        { return Result<T>.Failure(Error.Storage(errorCode, exception.Message)); }
    }
}
