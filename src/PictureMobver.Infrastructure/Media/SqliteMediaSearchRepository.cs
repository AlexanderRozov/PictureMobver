using Microsoft.Data.Sqlite;
using PictureMobver.Core.Media;
using System.Globalization;

namespace PictureMobver.Infrastructure.Media;

/// <summary>
/// Parameterized tag search over Media Library assets. Aliases are treated as
/// equivalent names; optional descendant expansion is evaluated at query time.
/// </summary>
public sealed class SqliteMediaSearchRepository : IMediaSearchRepository
{
    private readonly string _connectionString;
    private readonly SqliteMediaLibrarySchemaInitializer _schemaInitializer;

    public SqliteMediaSearchRepository(string? databasePath = null)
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

    public async Task<IReadOnlyList<MediaSearchResult>> SearchAsync(
        MediaSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate();
        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);

        var (where, parameters) = BuildWhere(query);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = BuildCte(query.IncludeDescendants) + "\n" + """
            SELECT
                a.id, a.sha256, a.pixel_hash, a.phash, a.dhash, a.is_animated,
                a.width, a.height, a.format, a.file_size, a.created_at_utc, a.last_verified_at_utc,
                l.id, l.asset_id, l.full_path, l.file_size, l.last_write_time_utc, l.indexed_at_utc, l.is_available
            FROM media_assets a
            INNER JOIN media_locations l ON l.asset_id=a.id
            WHERE
            """ + " " + where + (query.IncludeUnavailable ? "" : " AND l.is_available=1") + " " + """
            AND l.id = (
                SELECT l2.id FROM media_locations l2
                WHERE l2.asset_id=a.id
            """ + (query.IncludeUnavailable ? "" : " AND l2.is_available=1") + " " + """
                ORDER BY l2.is_available DESC, l2.full_path COLLATE NOCASE
                LIMIT 1
            )
            ORDER BY a.created_at_utc DESC, a.id
            LIMIT $limit OFFSET $offset;
            """;
        AddParameters(command, parameters);
        command.Parameters.AddWithValue("$limit", query.Limit);
        command.Parameters.AddWithValue("$offset", query.Offset);

        var results = new List<MediaSearchResult>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var asset = new MediaAsset(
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
            var location = new MediaLocation(
                Guid.ParseExact(reader.GetString(12), "N"),
                Guid.ParseExact(reader.GetString(13), "N"),
                reader.GetString(14),
                reader.GetInt64(15),
                DateTime.Parse(reader.GetString(16), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                DateTimeOffset.Parse(reader.GetString(17), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetInt32(18) != 0);
            results.Add(new MediaSearchResult(asset, location));
        }
        return results;
    }

    public async Task<long> CountAsync(
        MediaSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate();
        await _schemaInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var (where, parameters) = BuildWhere(query);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = BuildCte(query.IncludeDescendants) + """
            SELECT COUNT(*)
            FROM media_assets a
            WHERE
            """ + " " + where + (query.IncludeUnavailable ? "" : " " + """
                AND EXISTS(
                    SELECT 1 FROM media_locations l
                    WHERE l.asset_id=a.id AND l.is_available=1
                )
                """) + ";";
        AddParameters(command, parameters);
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    private static string BuildCte(bool includeDescendants) => includeDescendants
        ? """
            WITH RECURSIVE tag_descendants(root_id, tag_id) AS (
                SELECT id, id FROM tags
                UNION
                SELECT td.root_id, tp.child_tag_id
                FROM tag_descendants td
                INNER JOIN tag_parents tp ON tp.parent_tag_id=td.tag_id
            )
            """
        : "";

    private static (string Where, List<(string Name, object Value)> Parameters) BuildWhere(MediaSearchQuery query)
    {
        var parameters = new List<(string, object)>();
        var clauses = new List<string>();
        var required = query.RequiredTags?.Distinct().ToArray() ?? [];
        var excluded = query.ExcludedTags?.Distinct().ToArray() ?? [];

        foreach (var id in required)
            clauses.Add(BuildTagExists(id, parameters, negate: false, query.IncludeDescendants));
        foreach (var id in excluded)
            clauses.Add(BuildTagExists(id, parameters, negate: true, query.IncludeDescendants));

        var groups = query.AnyOfGroups?
            .Select(group => group.Distinct().ToArray())
            .Where(group => group.Length > 0)
            .ToArray() ?? [];
        if (groups.Length > 0)
        {
            var groupClauses = new List<string>();
            foreach (var group in groups)
            {
                var terms = group.Select(id => BuildTagExists(id, parameters, false, query.IncludeDescendants));
                groupClauses.Add("(" + string.Join(" AND ", terms) + ")");
            }
            clauses.Add("(" + string.Join(" OR ", groupClauses) + ")");
        }

        return (clauses.Count == 0 ? "1=1" : string.Join(" AND ", clauses), parameters);
    }

    private static string BuildTagExists(
        Guid tagId,
        List<(string Name, object Value)> parameters,
        bool negate,
        bool includeDescendants)
    {
        var parameter = "$tag" + parameters.Count.ToString(CultureInfo.InvariantCulture);
        parameters.Add((parameter, tagId.ToString("N")));
        // Resolve a query tag to its canonical identity first, so searches work
        // regardless of whether the caller selected the canonical name or an alias.
        var canonicalRoots = $"""
            SELECT canonical_tag_id FROM tag_aliases WHERE alias_tag_id={parameter}
            UNION SELECT {parameter}
            """;
        var tagScope = includeDescendants
            ? $"""
                SELECT alias_tag_id FROM tag_aliases
                WHERE canonical_tag_id IN (
                    SELECT tag_id FROM tag_descendants
                    WHERE root_id IN ({canonicalRoots})
                )
                UNION
                SELECT tag_id FROM tag_descendants
                WHERE root_id IN ({canonicalRoots})
                """
            : $"""
                SELECT alias_tag_id FROM tag_aliases
                WHERE canonical_tag_id IN ({canonicalRoots})
                UNION SELECT canonical_tag_id FROM tag_aliases WHERE alias_tag_id={parameter}
                UNION SELECT {parameter}
                """;
        var exists = $"""
            EXISTS(
                SELECT 1 FROM media_asset_tags mat
                WHERE mat.asset_id=a.id
                  AND mat.tag_id IN ({tagScope})
            )
            """;
        return negate ? "NOT " + exists : exists;
    }

    private static void AddParameters(
        SqliteCommand command,
        IEnumerable<(string Name, object Value)> parameters)
    {
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
    }

    private static ulong? ParseHash(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return null;
        return ulong.TryParse(reader.GetString(ordinal), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var value) ? value : null;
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
}