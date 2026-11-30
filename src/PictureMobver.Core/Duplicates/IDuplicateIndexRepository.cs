namespace PictureMobver.Core.Duplicates;

public interface IDuplicateIndexRepository
{
    Task<IReadOnlyList<DuplicateRoot>> GetPersistentRootsAsync(CancellationToken cancellationToken = default);
    Task AddPersistentRootAsync(string path, CancellationToken cancellationToken = default);
    Task RemovePersistentRootAsync(string path, CancellationToken cancellationToken = default);
    Task<DuplicateFileRecord?> GetCachedFileAsync(
        string path, long sizeBytes, DateTime lastWriteTimeUtc,
        CancellationToken cancellationToken = default);
    Task SaveCachedFilesAsync(
        IReadOnlyCollection<DuplicateFileRecord> files,
        CancellationToken cancellationToken = default);
    Task<DuplicateScanResult?> LoadLastCompletedScanAsync(CancellationToken cancellationToken = default);
    Task SaveLastCompletedScanAsync(DuplicateScanResult result, CancellationToken cancellationToken = default);
    Task ClearLastCompletedScanAsync(CancellationToken cancellationToken = default);
}
