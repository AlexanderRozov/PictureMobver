using Microsoft.Data.Sqlite;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using System.Security.Cryptography;
using System.Text;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>Durable per-media outcome and integrity journal shared by all gallery workflows.</summary>
public sealed class GalleryDownloadOutcomeJournal : IGalleryDownloadOutcomeRecorder
{
    private readonly string _databasePath;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public GalleryDownloadOutcomeJournal(string? databasePath = null)
    {
        _databasePath = databasePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver", "gallery-download-queue.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            // Do not keep pooled handles alive after journal operations.
            Pooling = false
        }.ToString();
    }

    async Task IGalleryDownloadOutcomeRecorder.RecordAsync(
        string sourceId,
        long postId,
        int mediaIndex,
        GalleryOutcomeStatus status,
        string? filePath,
        string? error,
        CancellationToken cancellationToken)
    {
        var infrastructureStatus = status switch
        {
            GalleryOutcomeStatus.Success => GalleryDownloadOutcomeStatus.Success,
            GalleryOutcomeStatus.Reduced => GalleryDownloadOutcomeStatus.Reduced,
            _ => GalleryDownloadOutcomeStatus.Failed
        };

        await RecordAsync(
            sourceId, postId, mediaIndex, infrastructureStatus,
            filePath, error, cancellationToken);
    }

    public Task<GalleryDownloadOutcome> RecordAsync(
        string sourceId, long postId, int mediaIndex, GalleryDownloadOutcomeStatus status,
        string? filePath = null, string? error = null,
        CancellationToken cancellationToken = default) =>
        RecordCoreAsync(sourceId, postId, mediaIndex, status, filePath, error, cancellationToken);

    /// <summary>
    /// Records an outcome and converts expected local storage failures into a typed result.
    /// Caller-requested cancellation continues to propagate.
    /// </summary>
    public async Task<Result<GalleryDownloadOutcome>> RecordResultAsync(
        string sourceId, long postId, int mediaIndex, GalleryDownloadOutcomeStatus status,
        string? filePath = null, string? error = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var outcome = await RecordCoreAsync(
                sourceId, postId, mediaIndex, status, filePath, error, cancellationToken);
            return Result<GalleryDownloadOutcome>.Success(outcome);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException exception)
        {
            return Result<GalleryDownloadOutcome>.Failure(
                Error.Validation("gallery.outcome_journal.invalid_output", exception.Message));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            return Result<GalleryDownloadOutcome>.Failure(
                Error.Storage("gallery.outcome_journal.storage", exception.Message));
        }
    }

    private async Task<GalleryDownloadOutcome> RecordCoreAsync(
        string sourceId, long postId, int mediaIndex, GalleryDownloadOutcomeStatus status,
        string? filePath = null, string? error = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        if (postId < 0) throw new ArgumentOutOfRangeException(nameof(postId));
        if (mediaIndex < 0) throw new ArgumentOutOfRangeException(nameof(mediaIndex));

        long? byteLength = null;
        string? sha256 = null;
        if (status is GalleryDownloadOutcomeStatus.Success or GalleryDownloadOutcomeStatus.Reduced)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            if (!File.Exists(filePath) && !Directory.Exists(filePath))
                throw new FileNotFoundException("A successful outcome must reference an existing verified output.", filePath);
            (byteLength, sha256) = await ComputeIntegrityAsync(filePath, cancellationToken);
            if (byteLength <= 0)
                throw new InvalidDataException("A successful outcome cannot reference an empty output.");
        }

        var checkedAt = DateTimeOffset.UtcNow;
        var outcome = new GalleryDownloadOutcome(
            sourceId, postId, mediaIndex, status, filePath, byteLength, sha256, checkedAt, error);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using (var schema = connection.CreateCommand())
            {
                schema.CommandText = """
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE IF NOT EXISTS gallery_download_outcomes (
                        source_id TEXT NOT NULL,
                        post_id INTEGER NOT NULL,
                        media_index INTEGER NOT NULL,
                        status TEXT NOT NULL CHECK(status IN ('success','failed','reduced')),
                        file_path TEXT NULL,
                        byte_length INTEGER NULL,
                        sha256 TEXT NULL,
                        checked_at_utc INTEGER NOT NULL,
                        error TEXT NULL,
                        PRIMARY KEY(source_id, post_id, media_index)
                    );
                    CREATE INDEX IF NOT EXISTS ix_gallery_outcomes_checked
                    ON gallery_download_outcomes(checked_at_utc);
                    """;
                await schema.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO gallery_download_outcomes
                    (source_id, post_id, media_index, status, file_path, byte_length, sha256, checked_at_utc, error)
                VALUES ($source, $post, $media, $status, $path, $length, $sha, $checked, $error)
                ON CONFLICT(source_id, post_id, media_index) DO UPDATE SET
                    status=excluded.status, file_path=excluded.file_path,
                    byte_length=excluded.byte_length, sha256=excluded.sha256,
                    checked_at_utc=excluded.checked_at_utc, error=excluded.error;
                """;
            command.Parameters.AddWithValue("$source", sourceId);
            command.Parameters.AddWithValue("$post", postId);
            command.Parameters.AddWithValue("$media", mediaIndex);
            command.Parameters.AddWithValue("$status", status.ToString().ToLowerInvariant());
            command.Parameters.AddWithValue("$path", (object?)filePath ?? DBNull.Value);
            command.Parameters.AddWithValue("$length", (object?)byteLength ?? DBNull.Value);
            command.Parameters.AddWithValue("$sha", (object?)sha256 ?? DBNull.Value);
            command.Parameters.AddWithValue("$checked", checkedAt.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        return outcome;
    }

    public async Task<IReadOnlyList<GalleryDownloadOutcome>> GetRecentAsync(
        int limit = 1000, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 100_000);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using (var schema = connection.CreateCommand())
            {
                schema.CommandText = """
                    CREATE TABLE IF NOT EXISTS gallery_download_outcomes (
                        source_id TEXT NOT NULL,
                        post_id INTEGER NOT NULL,
                        media_index INTEGER NOT NULL,
                        status TEXT NOT NULL CHECK(status IN ('success','failed','reduced')),
                        file_path TEXT NULL,
                        byte_length INTEGER NULL,
                        sha256 TEXT NULL,
                        checked_at_utc INTEGER NOT NULL,
                        error TEXT NULL,
                        PRIMARY KEY(source_id, post_id, media_index)
                    );
                    CREATE INDEX IF NOT EXISTS ix_gallery_outcomes_checked
                    ON gallery_download_outcomes(checked_at_utc);
                    """;
                await schema.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT source_id, post_id, media_index, status, file_path, byte_length,
                       sha256, checked_at_utc, error
                FROM gallery_download_outcomes
                ORDER BY checked_at_utc DESC LIMIT $limit;
                """;
            command.Parameters.AddWithValue("$limit", limit);
            var results = new List<GalleryDownloadOutcome>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                results.Add(new GalleryDownloadOutcome(
                    reader.GetString(0), reader.GetInt64(1), reader.GetInt32(2),
                    Enum.Parse<GalleryDownloadOutcomeStatus>(reader.GetString(3), true),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetInt64(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
                    reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<(long Length, string Sha256)> ComputeIntegrityAsync(
        string path, CancellationToken cancellationToken)
    {
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken);
            return (info.Length, Convert.ToHexString(hash));
        }

        using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long totalLength = 0;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                     .OrderBy(x => Path.GetRelativePath(path, x), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Encoding.UTF8.GetBytes(Path.GetRelativePath(path, file));
            aggregate.AppendData(relative);
            aggregate.AppendData(new byte[] { 0 });
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                totalLength = checked(totalLength + read);
                aggregate.AppendData(buffer.AsSpan(0, read));
            }
        }
        return (totalLength, Convert.ToHexString(aggregate.GetHashAndReset()));
    }
}
