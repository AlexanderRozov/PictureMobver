using Microsoft.Data.Sqlite;

namespace PictureMobver.Infrastructure.Media;

/// <summary>Shared schema bootstrapper for Media Library repositories.</summary>
public sealed class SqliteMediaLibrarySchemaInitializer
{
    private readonly SqliteMediaLibraryRepository _repository;

    public SqliteMediaLibrarySchemaInitializer(string? databasePath = null)
    {
        _repository = new SqliteMediaLibraryRepository(databasePath);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        _repository.InitializeAsync(cancellationToken);
}
