namespace PictureMobver.Core.Media;

public interface IMediaLibraryRepository
{
    /// <summary>
    /// Registers an asset and its physical location atomically.
    /// If the SHA-256 already exists, the existing asset identity is reused.
    /// </summary>
    Task<MediaAsset> RegisterAsync(
        MediaAsset asset,
        MediaLocation location,
        CancellationToken cancellationToken = default);

    Task<MediaAsset?> FindBySha256Async(
        string sha256,
        CancellationToken cancellationToken = default);

    Task<MediaLocation?> FindLocationByPathAsync(
        string fullPath,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaLocation>> GetLocationsAsync(
        Guid assetId,
        CancellationToken cancellationToken = default);

    Task MarkLocationUnavailableAsync(
        string fullPath,
        CancellationToken cancellationToken = default);
}
