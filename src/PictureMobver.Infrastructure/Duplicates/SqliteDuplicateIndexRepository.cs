using PictureMobver.Infrastructure.Serialization;
using Microsoft.Data.Sqlite;
using PictureMobver.Core.Duplicates;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Duplicates;

/// <summary>
/// Stores permanent roots, reusable file hashes, and the last completed result snapshot.
/// Cached hashes are reused only when file length and last-write timestamp match.
/// </summary>
public sealed class SqliteDuplicateIndexRepository : IDuplicateIndexRepository
{
    private const int HashVersion = 2;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteDuplicateIndexRepository(string? databasePath = null)
    {
        databasePath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver", "duplicate-finder.db");

        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    public async Task<IReadOnlyList<DuplicateRoot>> GetPersistentRootsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        var roots = new List<DuplicateRoot>();
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, added_at_utc FROM duplicate_roots ORDER BY path COLLATE NOCASE;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            roots.Add(new DuplicateRoot(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1))));
        return roots;
    }

    public async Task AddPersistentRootAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO duplicate_roots(path, added_at_utc) VALUES($path, $added)
            ON CONFLICT(path) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$path", fullPath);
        command.Parameters.AddWithValue("$added", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemovePersistentRootAsync(string path, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM duplicate_roots WHERE path=$path;";
        command.Parameters.AddWithValue("$path", Path.GetFullPath(path));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        // Hash rows remain available to overlapping roots and are never tied to file deletion.
    }

    public async Task<DuplicateFileRecord?> GetCachedFileAsync(
        string path, long sizeBytes, DateTime lastWriteTimeUtc,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT sha256, phash, dhash, is_animated, width, height, format
            FROM duplicate_file_hashes
            WHERE path=$path AND size_bytes=$size AND last_write_ticks=$ticks AND hash_version=$version;
            """;
        command.Parameters.AddWithValue("$path", Path.GetFullPath(path));
        command.Parameters.AddWithValue("$size", sizeBytes);
        command.Parameters.AddWithValue("$ticks", lastWriteTimeUtc.Ticks);
        command.Parameters.AddWithValue("$version", HashVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new DuplicateFileRecord(
            Path.GetFullPath(path), sizeBytes, lastWriteTimeUtc, reader.GetString(0),
            reader.IsDBNull(1) ? null : Convert.ToUInt64(reader.GetString(1), 16),
            reader.IsDBNull(2) ? null : Convert.ToUInt64(reader.GetString(2), 16),
            reader.GetInt32(3) != 0, reader.GetInt32(4), reader.GetInt32(5), reader.GetString(6));
    }

    public async Task SaveCachedFilesAsync(
        IReadOnlyCollection<DuplicateFileRecord> files,
        CancellationToken cancellationToken = default)
    {
        if (files.Count == 0) return;
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction();
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO duplicate_file_hashes(
                        path, size_bytes, last_write_ticks, sha256, phash, dhash,
                        is_animated, width, height, format, hash_version)
                    VALUES($path, $size, $ticks, $sha, $phash, $dhash, $animated,
                           $width, $height, $format, $version)
                    ON CONFLICT(path) DO UPDATE SET
                        size_bytes=excluded.size_bytes, last_write_ticks=excluded.last_write_ticks,
                        sha256=excluded.sha256, phash=excluded.phash, dhash=excluded.dhash,
                        is_animated=excluded.is_animated, width=excluded.width,
                        height=excluded.height, format=excluded.format, hash_version=excluded.hash_version;
                    """;
                command.Parameters.AddWithValue("$path", Path.GetFullPath(file.FullPath));
                command.Parameters.AddWithValue("$size", file.SizeBytes);
                command.Parameters.AddWithValue("$ticks", file.LastWriteTimeUtc.Ticks);
                command.Parameters.AddWithValue("$sha", file.Sha256);
                command.Parameters.AddWithValue("$phash", (object?)(file.PHash.HasValue ? file.PHash.Value.ToString("X16") : null) ?? DBNull.Value);
                command.Parameters.AddWithValue("$dhash", (object?)(file.DHash.HasValue ? file.DHash.Value.ToString("X16") : null) ?? DBNull.Value);
                command.Parameters.AddWithValue("$animated", file.IsAnimated ? 1 : 0);
                command.Parameters.AddWithValue("$width", file.Width);
                command.Parameters.AddWithValue("$height", file.Height);
                command.Parameters.AddWithValue("$format", file.Format);
                command.Parameters.AddWithValue("$version", HashVersion);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<DuplicateScanResult?> LoadLastCompletedScanAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT result_json FROM duplicate_last_scan WHERE id=1;";
        var json = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        return string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize(json, InfrastructureJsonContext.Default.DuplicateScanResult);
    }

    public async Task SaveLastCompletedScanAsync(
        DuplicateScanResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        var json = JsonSerializer.Serialize(result, InfrastructureJsonContext.Default.DuplicateScanResult);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO duplicate_last_scan(id, result_json) VALUES(1, $json)
                ON CONFLICT(id) DO UPDATE SET result_json=excluded.result_json;
                """;
            command.Parameters.AddWithValue("$json", json);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task ClearLastCompletedScanAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM duplicate_last_scan WHERE id=1;";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS duplicate_roots (
                    path TEXT PRIMARY KEY COLLATE NOCASE,
                    added_at_utc INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS duplicate_file_hashes (
                    path TEXT PRIMARY KEY COLLATE NOCASE,
                    size_bytes INTEGER NOT NULL,
                    last_write_ticks INTEGER NOT NULL,
                    sha256 TEXT NOT NULL,
                    phash TEXT NULL,
                    dhash TEXT NULL,
                    is_animated INTEGER NOT NULL,
                    width INTEGER NOT NULL,
                    height INTEGER NOT NULL,
                    format TEXT NOT NULL,
                    hash_version INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_duplicate_hashes_sha256 ON duplicate_file_hashes(sha256);
                CREATE TABLE IF NOT EXISTS duplicate_last_scan (
                    id INTEGER PRIMARY KEY CHECK(id=1),
                    result_json TEXT NOT NULL
                );
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally { _gate.Release(); }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}
