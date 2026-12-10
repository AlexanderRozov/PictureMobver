namespace PictureMobver.Core.Media;

/// <summary>
/// Registers a local image file and its content identity in the Media Library.
/// Implementations own hashing and persistence details.
/// </summary>
public interface IMediaAssetRegistrar
{
    Task<MediaAsset> RegisterFileAsync(
        string path,
        CancellationToken cancellationToken = default);
}
