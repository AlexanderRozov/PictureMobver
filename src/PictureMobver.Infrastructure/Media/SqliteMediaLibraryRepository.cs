using Microsoft.Data.Sqlite;
using PictureMobver.Core.Media;
using System.Globalization;

namespace PictureMobver.Infrastructure.Media;

/// <summary>
/// SQLite-backed Media Library store. It deliberately uses the existing
/// duplicate-finder.db by default, keeping the download queue database untouched.
/// Schema upgrades are tracked independently from the legacy Duplicate Finder tables.
/// </summary>
public sealed class SqliteMediaLibraryRepository : IMediaLibraryRepository
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private bool _initialized;

    public SqliteMediaLibraryRepository(string? databasePath = null)
    {
        databasePath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver", "duplicate-finder.db");

        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
            ForeignKeys = true
        }.ToString();
    }

    public async Task<MediaAsset> RegisterAsync(
        MediaAsset asset,
        MediaLocation location,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(location);
        Validate(asset, location);

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var insertAsset = connection.CreateCommand())
        {
            insertAsset.Transaction = (SqliteTransaction)transaction;
            insertAsset.CommandText = """
                INSERT INTO media_assets(
                    id, sha256, pixel_hash, phash, dhash, is_animated,
                    width, height, format, file_size, created_at_utc, last_verified_at_utc)
                VALUES(
                    $id, $sha, $pixel, $phash, $dhash, $animated,
                    $width, $height, $format, $size, $created, $verified)
                ON CONFLICT(sha256) DO NOTHING;
                """;
            insertAsset.Parameters.AddWithValue("$id", asset.Id.ToString("N"));
            insertAsset.Parameters.AddWithValue("$sha", asset.Sha256.ToUpperInvariant());
            insertAsset.Parameters.AddWithValue("$pixel", DbValue(asset.PixelHash));
            insertAsset.Parameters.AddWithValue("$phash", HashValue(asset.PHash));
            insertAsset.Parameters.AddWithValue("$dhash", HashValue(asset.DHash));
            insertAsset.Parameters.AddWithValue("$animated", asset.IsAnimated ? 1 : 0);
            insertAsset.Parameters.AddWithValue("$width", asset.Width);
            insertAsset.Parameters.AddWithValue("$height", asset.Height);
            insertAsset.Parameters.AddWithValue("$format", asset.Format);
            insertAsset.Parameters.AddWithValue("$size", asset.FileSize);
            insertAsset.Parameters.AddWithValue("$created", asset.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            insertAsset.Parameters.AddWithValue("$verified", asset.LastVerifiedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            await insertAsset.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        Guid canonicalAssetId;
        await using (var findAsset = connection.CreateCommand())
        {
            findAsset.Transaction = (SqliteTransaction)transaction;
            findAsset.CommandText = "SELECT id FROM media_assets WHERE sha256=$sha;";
            findAsset.Parameters.AddWithValue("$sha", asset.Sha256.ToUpperInvariant());
            var value = await findAsset.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Registered media asset could not be read back.");
            canonicalAssetId = Guid.ParseExact((string)value, "N");
        }

        await using (var upsertLocation = connection.CreateCommand())
        {
            upsertLocation.Transaction = (SqliteTransaction)transaction;
            upsertLocation.CommandText = """
                INSERT INTO media_locations(
                    id, asset_id, full_path, file_size, last_write_time_utc, indexed_at_utc, is_available)
                VALUES($id, $asset, $path, $size, $modified, $indexed, 1)
                ON CONFLICT(full_path) DO UPDATE SET
                    asset_id=excluded.asset_id,
                    file_size=excluded.file_size,
                    last_write_time_utc=excluded.last_write_time_utc,
                    indexed_at_utc=excluded.indexed_at_utc,
                    is_available=1;
                """;
            upsertLocation.Parameters.AddWithValue("$id", location.Id.ToString("N"));
            upsertLocation.Parameters.AddWithValue("$asset", canonicalAssetId.ToString("N"));
            upsertLocation.Parameters.AddWithValue("$path", Path.GetFullPath(location.FullPath));
            upsertLocation.Parameters.AddWithValue("$size", location.FileSize);
            upsertLocation.Parameters.AddWithValue("$modified", location.LastWriteTimeUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            upsertLocation.Parameters.AddWithValue("$indexed", location.IndexedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            await upsertLocation.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return asset with { Id = canonicalAssetId, Sha256 = asset.Sha256.ToUpperInvariant() };
    }

    public async Task<MediaAsset?> FindBySha256Async(
        string sha256,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sha256))
            throw new ArgumentException("SHA-256 is required.", nameof(sha256));

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, sha256, pixel_hash, phash, dhash, is_animated,
                   width, height, format, file_size, created_at_utc, last_verified_at_utc
            FROM media_assets WHERE sha256=$sha;
            """;
        command.Parameters.AddWithValue("$sha", sha256.Trim().ToUpperInvariant());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new MediaAsset(
            Guid.ParseExact(reader.GetString(0), "N"),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            ParseHash(reader, 3),
            ParseHash(reader, 4),
            reader.GetInt32(5) != 0,
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.GetString(8),
            reader.GetInt64(9),
            DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    public async Task<MediaLocation?> FindLocationByPathAsync(
        string fullPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            throw new ArgumentException("A file path is required.", nameof(fullPath));

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, asset_id, full_path, file_size, last_write_time_utc, indexed_at_utc, is_available
            FROM media_locations WHERE full_path=$path;
            """;
        command.Parameters.AddWithValue("$path", Path.GetFullPath(fullPath));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadLocation(reader) : null;
    }

    public async Task<IReadOnlyList<MediaLocation>> GetLocationsAsync(
        Guid assetId,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        var locations = new List<MediaLocation>();
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, asset_id, full_path, file_size, last_write_time_utc, indexed_at_utc, is_available
            FROM media_locations WHERE asset_id=$asset ORDER BY full_path COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$asset", assetId.ToString("N"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            locations.Add(ReadLocation(reader));
        return locations;
    }

    public async Task MarkLocationUnavailableAsync(
        string fullPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            throw new ArgumentException("A file path is required.", nameof(fullPath));

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE media_locations SET is_available=0 WHERE full_path=$path;";
        command.Parameters.AddWithValue("$path", Path.GetFullPath(fullPath));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        EnsureInitializedAsync(cancellationToken);

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
            return;

        await _initializationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
                return;

            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS media_library_schema_migrations(
                    version INTEGER PRIMARY KEY,
                    applied_at_utc TEXT NOT NULL
                );
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            // Acquire SQLite's write reservation before checking the version. This
            // prevents two repository instances from applying the same migration concurrently.
            using var transaction = connection.BeginTransaction(deferred: false);
            await using var versionCommand = connection.CreateCommand();
            versionCommand.Transaction = transaction;
            versionCommand.CommandText = "SELECT COALESCE(MAX(version), 0) FROM media_library_schema_migrations;";
            var currentVersion = Convert.ToInt32(
                await versionCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);

            if (currentVersion < 1)
            {
                await using var migration = connection.CreateCommand();
                migration.Transaction = transaction;
                migration.CommandText = """
                    CREATE TABLE media_assets(
                        id TEXT PRIMARY KEY,
                        sha256 TEXT NOT NULL UNIQUE COLLATE NOCASE,
                        pixel_hash TEXT NULL,
                        phash TEXT NULL,
                        dhash TEXT NULL,
                        is_animated INTEGER NOT NULL,
                        width INTEGER NOT NULL,
                        height INTEGER NOT NULL,
                        format TEXT NOT NULL,
                        file_size INTEGER NOT NULL,
                        created_at_utc TEXT NOT NULL,
                        last_verified_at_utc TEXT NOT NULL
                    );

                    CREATE TABLE media_locations(
                        id TEXT PRIMARY KEY,
                        asset_id TEXT NOT NULL REFERENCES media_assets(id) ON DELETE RESTRICT,
                        full_path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                        file_size INTEGER NOT NULL,
                        last_write_time_utc TEXT NOT NULL,
                        indexed_at_utc TEXT NOT NULL,
                        is_available INTEGER NOT NULL
                    );
                    CREATE INDEX ix_media_locations_asset_id ON media_locations(asset_id);

                    CREATE TABLE tags(
                        id TEXT PRIMARY KEY,
                        namespace TEXT NOT NULL DEFAULT '',
                        name TEXT NOT NULL,
                        normalized_name TEXT NOT NULL,
                        description TEXT NULL,
                        created_at_utc TEXT NOT NULL,
                        UNIQUE(namespace, normalized_name)
                    );

                    CREATE TABLE tag_aliases(
                        alias_tag_id TEXT PRIMARY KEY REFERENCES tags(id) ON DELETE CASCADE,
                        canonical_tag_id TEXT NOT NULL REFERENCES tags(id) ON DELETE RESTRICT,
                        CHECK(alias_tag_id <> canonical_tag_id)
                    );
                    CREATE INDEX ix_tag_aliases_canonical ON tag_aliases(canonical_tag_id);

                    CREATE TABLE tag_parents(
                        child_tag_id TEXT NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
                        parent_tag_id TEXT NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
                        PRIMARY KEY(child_tag_id, parent_tag_id),
                        CHECK(child_tag_id <> parent_tag_id)
                    );
                    CREATE INDEX ix_tag_parents_parent ON tag_parents(parent_tag_id);

                    CREATE TABLE media_asset_tags(
                        asset_id TEXT NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
                        tag_id TEXT NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
                        origin INTEGER NOT NULL,
                        source_id TEXT NOT NULL DEFAULT '',
                        original_tag TEXT NULL,
                        confidence REAL NULL,
                        created_at_utc TEXT NOT NULL,
                        PRIMARY KEY(asset_id, tag_id, origin, source_id)
                    );
                    CREATE INDEX ix_media_asset_tags_tag ON media_asset_tags(tag_id);

                    CREATE TABLE media_relationships(
                        id TEXT PRIMARY KEY,
                        source_asset_id TEXT NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
                        target_asset_id TEXT NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
                        relationship_type TEXT NOT NULL,
                        confidence REAL NULL,
                        phash_distance INTEGER NULL,
                        dhash_distance INTEGER NULL,
                        status INTEGER NOT NULL,
                        created_at_utc TEXT NOT NULL,
                        updated_at_utc TEXT NOT NULL,
                        CHECK(source_asset_id <> target_asset_id),
                        UNIQUE(source_asset_id, target_asset_id, relationship_type)
                    );
                    CREATE INDEX ix_media_relationships_source_status
                        ON media_relationships(source_asset_id, status);
                    CREATE INDEX ix_media_relationships_target_status
                        ON media_relationships(target_asset_id, status);

                    INSERT INTO media_library_schema_migrations(version, applied_at_utc)
                    VALUES(1, $applied);
                    """;
                migration.Parameters.AddWithValue("$applied", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                await migration.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (currentVersion > SchemaVersion)
                throw new InvalidOperationException(
                    $"Media Library database schema version {currentVersion} is newer than supported version {SchemaVersion}.");

            transaction.Commit();
            _initialized = true;
        }
        finally
        {
            _initializationGate.Release();
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=ON;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static MediaLocation ReadLocation(SqliteDataReader reader) => new(
        Guid.ParseExact(reader.GetString(0), "N"),
        Guid.ParseExact(reader.GetString(1), "N"),
        reader.GetString(2),
        reader.GetInt64(3),
        DateTime.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        reader.GetInt32(6) != 0);

    private static object DbValue(string? value) => (object?)value ?? DBNull.Value;
    private static object HashValue(ulong? value) => value.HasValue ? value.Value.ToString("X16") : DBNull.Value;

    private static ulong? ParseHash(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToUInt64(reader.GetString(ordinal), 16);

    private static void Validate(MediaAsset asset, MediaLocation location)
    {
        if (asset.Id == Guid.Empty)
            throw new ArgumentException("Media asset ID cannot be empty.", nameof(asset));
        if (asset.Sha256.Length != 64 || !asset.Sha256.All(Uri.IsHexDigit))
            throw new ArgumentException("SHA-256 must contain exactly 64 hexadecimal characters.", nameof(asset));
        if (asset.Width < 0 || asset.Height < 0 || asset.FileSize < 0)
            throw new ArgumentOutOfRangeException(nameof(asset), "Media dimensions and size cannot be negative.");
        if (string.IsNullOrWhiteSpace(asset.Format))
            throw new ArgumentException("Media format is required.", nameof(asset));
        if (location.Id == Guid.Empty || location.AssetId != asset.Id)
            throw new ArgumentException("Location must have an ID and reference the supplied asset.", nameof(location));
        if (string.IsNullOrWhiteSpace(location.FullPath))
            throw new ArgumentException("Location path is required.", nameof(location));
        if (location.FileSize < 0)
            throw new ArgumentOutOfRangeException(nameof(location), "Location size cannot be negative.");
    }
}
