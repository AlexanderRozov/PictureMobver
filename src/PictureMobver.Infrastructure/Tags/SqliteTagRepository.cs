using Microsoft.Data.Sqlite;
using PictureMobver.Core.Tags;
using PictureMobver.Infrastructure.Media;
using System.Globalization;

namespace PictureMobver.Infrastructure.Tags;

/// <summary>SQLite implementation of local tags, provenance, aliases and parent relations.</summary>
public sealed class SqliteTagRepository : ITagRepository
{
    private readonly string _connectionString;
    private readonly SqliteMediaLibrarySchemaInitializer _schemaInitializer;

    public SqliteTagRepository(string? databasePath = null)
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
        _schemaInitializer = new SqliteMediaLibrarySchemaInitializer(fullPath);
    }

    public async Task<Tag?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = SelectTagSql + " WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadTag(reader) : null;
    }

    public async Task<IReadOnlyList<Tag>> SearchAsync(
        string query,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(limit));

        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var (tagNamespace, name) = string.IsNullOrWhiteSpace(query)
            ? (string.Empty, string.Empty)
            : TagNormalizer.Split(query);
        var normalizedName = name.Length == 0 ? string.Empty : TagNormalizer.Normalize(name);
        var normalizedNamespace = string.IsNullOrEmpty(tagNamespace) ? string.Empty : TagNormalizer.Normalize(tagNamespace);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = string.IsNullOrEmpty(tagNamespace)
            ? SelectTagSql + " WHERE normalized_name LIKE $name ESCAPE '\\' ORDER BY namespace, normalized_name LIMIT $limit;"
            : SelectTagSql + " WHERE namespace=$namespace AND normalized_name LIKE $name ESCAPE '\\' ORDER BY normalized_name LIMIT $limit;";
        command.Parameters.AddWithValue("$name", EscapeLike(normalizedName) + "%");
        if (!string.IsNullOrEmpty(tagNamespace))
            command.Parameters.AddWithValue("$namespace", normalizedNamespace);
        command.Parameters.AddWithValue("$limit", limit);

        var tags = new List<Tag>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            tags.Add(ReadTag(reader));
        return tags;
    }

    public async Task<Tag> GetOrCreateAsync(
        string tagNamespace,
        string name,
        CancellationToken cancellationToken = default)
    {
        if (name is null)
            throw new ArgumentNullException(nameof(name));

        var displayNamespace = tagNamespace?.Trim() ?? string.Empty;
        var displayName = name.Trim();
        if (displayName.Length == 0)
            throw new ArgumentException("Tag name cannot be empty.", nameof(name));

        var normalizedNamespace = displayNamespace.Length == 0 ? string.Empty : TagNormalizer.Normalize(displayNamespace);
        var normalizedName = TagNormalizer.Normalize(displayName);
        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = (SqliteTransaction)transaction;
            insert.CommandText = """
                INSERT INTO tags(id, namespace, name, normalized_name, description, created_at_utc)
                VALUES($id, $namespace, $name, $normalized, NULL, $created)
                ON CONFLICT(namespace, normalized_name) DO NOTHING;
                """;
            insert.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            insert.Parameters.AddWithValue("$namespace", normalizedNamespace);
            insert.Parameters.AddWithValue("$name", displayName);
            insert.Parameters.AddWithValue("$normalized", normalizedName);
            insert.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        Tag tag;
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = (SqliteTransaction)transaction;
            select.CommandText = SelectTagSql + " WHERE namespace=$namespace AND normalized_name=$normalized;";
            select.Parameters.AddWithValue("$namespace", normalizedNamespace);
            select.Parameters.AddWithValue("$normalized", normalizedName);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Tag was not found after insert.");
            tag = ReadTag(reader);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return tag;
    }

    public async Task AssignAsync(
        IReadOnlyCollection<MediaTagAssignment> assignments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        if (assignments.Count == 0)
            return;

        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var assignment in assignments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (assignment.AssetId == Guid.Empty || assignment.TagId == Guid.Empty)
                throw new ArgumentException("Asset and tag IDs are required.", nameof(assignments));
            if (assignment.Confidence is < 0 or > 1)
                throw new ArgumentOutOfRangeException(nameof(assignments), "Confidence must be between 0 and 1.");

            await using var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                INSERT INTO media_asset_tags(
                    asset_id, tag_id, origin, source_id, original_tag, confidence, created_at_utc)
                VALUES($asset, $tag, $origin, $source, $original, $confidence, $created)
                ON CONFLICT(asset_id, tag_id, origin, source_id) DO NOTHING;
                """;
            command.Parameters.AddWithValue("$asset", assignment.AssetId.ToString("N"));
            command.Parameters.AddWithValue("$tag", assignment.TagId.ToString("N"));
            command.Parameters.AddWithValue("$origin", (int)assignment.Origin);
            command.Parameters.AddWithValue("$source", assignment.SourceId ?? string.Empty);
            command.Parameters.AddWithValue("$original", (object?)assignment.OriginalTag ?? DBNull.Value);
            command.Parameters.AddWithValue("$confidence", (object?)assignment.Confidence ?? DBNull.Value);
            command.Parameters.AddWithValue("$created", assignment.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(
        Guid assetId,
        Guid tagId,
        TagOrigin? origin = null,
        string? sourceId = null,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = origin.HasValue
            ? sourceId is null
                ? "DELETE FROM media_asset_tags WHERE asset_id=$asset AND tag_id=$tag AND origin=$origin;"
                : "DELETE FROM media_asset_tags WHERE asset_id=$asset AND tag_id=$tag AND origin=$origin AND source_id=$source;"
            : "DELETE FROM media_asset_tags WHERE asset_id=$asset AND tag_id=$tag;";
        command.Parameters.AddWithValue("$asset", assetId.ToString("N"));
        command.Parameters.AddWithValue("$tag", tagId.ToString("N"));
        if (origin.HasValue)
            command.Parameters.AddWithValue("$origin", (int)origin.Value);
        if (origin.HasValue && sourceId is not null)
            command.Parameters.AddWithValue("$source", sourceId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MediaTagAssignment>> GetAssetTagsAsync(
        Guid assetId,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var assignments = new List<MediaTagAssignment>();
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT asset_id, tag_id, origin, source_id, original_tag, confidence, created_at_utc
            FROM media_asset_tags WHERE asset_id=$asset ORDER BY created_at_utc, tag_id;
            """;
        command.Parameters.AddWithValue("$asset", assetId.ToString("N"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            assignments.Add(new MediaTagAssignment(
                Guid.ParseExact(reader.GetString(0), "N"),
                Guid.ParseExact(reader.GetString(1), "N"),
                (TagOrigin)reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetDouble(5),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }
        return assignments;
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<MediaTagAssignment>>> GetAssignmentsByLocationPathsAsync(
        IReadOnlyCollection<string> fullPaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fullPaths);
        var normalizedPaths = fullPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalizedPaths.Length == 0)
            return new Dictionary<string, IReadOnlyList<MediaTagAssignment>>(StringComparer.OrdinalIgnoreCase);

        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<string, List<MediaTagAssignment>>(StringComparer.OrdinalIgnoreCase);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (var create = connection.CreateCommand())
        {
            create.CommandText = """
                CREATE TEMP TABLE IF NOT EXISTS selected_media_paths(
                    full_path TEXT PRIMARY KEY COLLATE NOCASE
                );
                DELETE FROM selected_media_paths;
                """;
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Reuse one connection and a temporary path table instead of issuing one
        // location lookup per image or building a query with thousands of SQL parameters.
        foreach (var pathChunk in normalizedPaths.Chunk(500))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var insert = connection.CreateCommand();
            var valueRows = new string[pathChunk.Length];
            for (var index = 0; index < pathChunk.Length; index++)
            {
                var parameterName = $"$path{index}";
                valueRows[index] = $"({parameterName})";
                insert.Parameters.AddWithValue(parameterName, pathChunk[index]);
            }

            insert.CommandText =
                "INSERT OR IGNORE INTO selected_media_paths(full_path) VALUES " +
                string.Join(", ", valueRows) + ";";
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var select = connection.CreateCommand())
        {
            select.CommandText = """
                SELECT ml.full_path,
                       mat.asset_id,
                       mat.tag_id,
                       mat.origin,
                       mat.source_id,
                       mat.original_tag,
                       mat.confidence,
                       mat.created_at_utc
                FROM selected_media_paths selected
                INNER JOIN media_locations ml
                    ON ml.full_path=selected.full_path
                   AND ml.is_available=1
                INNER JOIN media_asset_tags mat
                    ON mat.asset_id=ml.asset_id
                ORDER BY ml.full_path COLLATE NOCASE, mat.created_at_utc, mat.tag_id;
                """;
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = reader.GetString(0);
                if (!result.TryGetValue(path, out var assignments))
                {
                    assignments = [];
                    result.Add(path, assignments);
                }

                assignments.Add(new MediaTagAssignment(
                    Guid.ParseExact(reader.GetString(1), "N"),
                    Guid.ParseExact(reader.GetString(2), "N"),
                    (TagOrigin)reader.GetInt32(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetDouble(6),
                    DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }
        }

        return result.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<MediaTagAssignment>)pair.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task AddAliasAsync(
        Guid aliasTagId,
        Guid canonicalTagId,
        CancellationToken cancellationToken = default)
    {
        if (aliasTagId == canonicalTagId)
            throw new ArgumentException("A tag cannot be an alias of itself.");

        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var canonicalId = await ResolveCanonicalIdAsync(connection, (SqliteTransaction)transaction, canonicalTagId, cancellationToken)
            .ConfigureAwait(false);
        if (canonicalId == aliasTagId)
            throw new InvalidOperationException("Adding this alias would create a cycle.");

        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = """
            INSERT INTO tag_aliases(alias_tag_id, canonical_tag_id)
            VALUES($alias, $canonical)
            ON CONFLICT(alias_tag_id) DO UPDATE SET canonical_tag_id=excluded.canonical_tag_id;
            """;
        command.Parameters.AddWithValue("$alias", aliasTagId.ToString("N"));
        command.Parameters.AddWithValue("$canonical", canonicalId.ToString("N"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AddParentAsync(
        Guid childTagId,
        Guid parentTagId,
        CancellationToken cancellationToken = default)
    {
        if (childTagId == parentTagId)
            throw new ArgumentException("A tag cannot be its own parent.");

        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (await WouldCreateParentCycleAsync(connection, (SqliteTransaction)transaction, childTagId, parentTagId, cancellationToken)
            .ConfigureAwait(false))
            throw new InvalidOperationException("The parent relation would create a cycle.");

        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = """
            INSERT INTO tag_parents(child_tag_id, parent_tag_id)
            VALUES($child, $parent) ON CONFLICT DO NOTHING;
            """;
        command.Parameters.AddWithValue("$child", childTagId.ToString("N"));
        command.Parameters.AddWithValue("$parent", parentTagId.ToString("N"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MergeAsync(
        Guid sourceTagId,
        Guid targetTagId,
        CancellationToken cancellationToken = default)
    {
        if (sourceTagId == targetTagId)
            throw new ArgumentException("A tag cannot be merged into itself.");

        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var tx = (SqliteTransaction)transaction;
        var canonicalTargetId = await ResolveCanonicalIdAsync(connection, tx, targetTagId, cancellationToken).ConfigureAwait(false);
        if (canonicalTargetId == sourceTagId)
            throw new InvalidOperationException("The target tag resolves to the source tag.");

        await using (var moveAssignments = connection.CreateCommand())
        {
            moveAssignments.Transaction = tx;
            moveAssignments.CommandText = """
                INSERT INTO media_asset_tags(asset_id, tag_id, origin, source_id, original_tag, confidence, created_at_utc)
                SELECT asset_id, $target, origin, source_id, original_tag, confidence, created_at_utc
                FROM media_asset_tags WHERE tag_id=$source
                ON CONFLICT(asset_id, tag_id, origin, source_id) DO NOTHING;
                DELETE FROM media_asset_tags WHERE tag_id=$source;
                """;
            moveAssignments.Parameters.AddWithValue("$target", canonicalTargetId.ToString("N"));
            moveAssignments.Parameters.AddWithValue("$source", sourceTagId.ToString("N"));
            await moveAssignments.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var moveParentRelations = connection.CreateCommand())
        {
            moveParentRelations.Transaction = tx;
            moveParentRelations.CommandText = """
                INSERT OR IGNORE INTO tag_parents(child_tag_id, parent_tag_id)
                SELECT
                    CASE WHEN child_tag_id=$source THEN $target ELSE child_tag_id END,
                    CASE WHEN parent_tag_id=$source THEN $target ELSE parent_tag_id END
                FROM tag_parents
                WHERE child_tag_id=$source OR parent_tag_id=$source;
                DELETE FROM tag_parents
                WHERE child_tag_id=$source OR parent_tag_id=$source;
                DELETE FROM tag_parents WHERE child_tag_id=parent_tag_id;
                """;
            moveParentRelations.Parameters.AddWithValue("$target", canonicalTargetId.ToString("N"));
            moveParentRelations.Parameters.AddWithValue("$source", sourceTagId.ToString("N"));
            await moveParentRelations.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (await HasParentCycleAsync(connection, tx, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Merging these tags would create a parent-tag cycle.");

        await using (var aliases = connection.CreateCommand())
        {
            aliases.Transaction = tx;
            aliases.CommandText = """
                UPDATE tag_aliases SET canonical_tag_id=$target WHERE canonical_tag_id=$source;
                INSERT INTO tag_aliases(alias_tag_id, canonical_tag_id)
                VALUES($source, $target)
                ON CONFLICT(alias_tag_id) DO UPDATE SET canonical_tag_id=excluded.canonical_tag_id;
                """;
            aliases.Parameters.AddWithValue("$target", canonicalTargetId.ToString("N"));
            aliases.Parameters.AddWithValue("$source", sourceTagId.ToString("N"));
            await aliases.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<Guid> ResolveCanonicalIdAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid tagId,
        CancellationToken cancellationToken)
    {
        var current = tagId;
        var visited = new HashSet<Guid>();
        while (visited.Add(current))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT canonical_tag_id FROM tag_aliases WHERE alias_tag_id=$id;";
            command.Parameters.AddWithValue("$id", current.ToString("N"));
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            if (value is null)
                return current;
            current = Guid.ParseExact(value, "N");
        }
        throw new InvalidOperationException("An alias cycle exists in the tag database.");
    }

    private static async Task<bool> WouldCreateParentCycleAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid childTagId,
        Guid parentTagId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH RECURSIVE ancestors(id) AS (
                SELECT $parent
                UNION
                SELECT tp.parent_tag_id
                FROM tag_parents tp
                INNER JOIN ancestors a ON tp.child_tag_id=a.id
            )
            SELECT EXISTS(SELECT 1 FROM ancestors WHERE id=$child);
            """;
        command.Parameters.AddWithValue("$child", childTagId.ToString("N"));
        command.Parameters.AddWithValue("$parent", parentTagId.ToString("N"));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0;
    }

    private static async Task<bool> HasParentCycleAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH RECURSIVE reach(start_id, node_id) AS (
                SELECT child_tag_id, parent_tag_id FROM tag_parents
                UNION
                SELECT reach.start_id, tag_parents.parent_tag_id
                FROM reach
                INNER JOIN tag_parents ON tag_parents.child_tag_id=reach.node_id
            )
            SELECT EXISTS(SELECT 1 FROM reach WHERE start_id=node_id);
            """;
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture) != 0;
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

    private static Tag ReadTag(SqliteDataReader reader) => new(
        Guid.ParseExact(reader.GetString(0), "N"),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private const string SelectTagSql = """
        SELECT id, namespace, name, normalized_name, description, created_at_utc
        FROM tags
        """;
}
