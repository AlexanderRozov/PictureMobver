using Microsoft.Data.Sqlite;
using PictureMobver.Application.Results;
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

    public Task<OperationResult> PersistItemAsync(
        GalleryDownloadQueueItem item,
        CancellationToken cancellationToken = default) =>
        ExecuteStorageOperationAsync(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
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
            command.Parameters.AddWithValue("$source", item.SourceId);
            command.Parameters.AddWithValue("$id", item.PostId);
            command.Parameters.AddWithValue("$post",
                JsonSerializer.Serialize(item.Post, GalleryDownloadQueueJsonContext.Default.GalleryPost));
            command.Parameters.AddWithValue("$destination", item.DestinationDirectory);
            command.Parameters.AddWithValue("$status", (int)item.Status);
            command.Parameters.AddWithValue("$path", (object?)item.DownloadedPath ?? DBNull.Value);
            command.Parameters.AddWithValue("$error", (object?)item.Error ?? DBNull.Value);
            command.Parameters.AddWithValue("$added", item.AddedAtUtc.ToUnixTimeMilliseconds());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }, "gallery_queue.item_storage");

    public Task<OperationResult> PersistHashAsync(
        string hash,
        string path,
        CancellationToken cancellationToken = default) =>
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

    private static async Task<OperationResult> ExecuteStorageOperationAsync(
        Func<Task> operation,
        string errorCode)
    {
        try
        {
            await operation();
            return OperationResult.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            return OperationResult.Failure(Error.Storage(errorCode, exception.Message));
        }
    }
}
