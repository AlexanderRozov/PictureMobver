using Microsoft.Data.Sqlite;

namespace PictureMobver.Infrastructure.Storage;

/// <summary>
/// Creates and opens SQLite connections with consistent path handling and per-connection setup.
/// Schema creation, WAL selection and versioned migrations remain with each database owner.
/// </summary>
internal sealed class SqliteConnectionFactory
{
    private readonly string _connectionString;
    private readonly string? _connectionSetupSql;

    private SqliteConnectionFactory(string connectionString, string? connectionSetupSql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _connectionSetupSql = connectionSetupSql;
    }

    public static SqliteConnectionFactory ForFile(
        string databasePath,
        bool foreignKeys,
        string? connectionSetupSql = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
            ForeignKeys = foreignKeys
        }.ToString();

        return new SqliteConnectionFactory(connectionString, connectionSetupSql);
    }

    public static SqliteConnectionFactory FromConnectionString(
        string connectionString,
        string? connectionSetupSql = null) =>
        new(connectionString, connectionSetupSql);

    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(_connectionSetupSql))
            {
                await using var command = connection.CreateCommand();
                command.CommandText = _connectionSetupSql;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
