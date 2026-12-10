using PictureMobver.Core.Media;
using PictureMobver.Infrastructure.Duplicates;

namespace PictureMobver.Infrastructure.Media;

/// <summary>
/// Registers an existing local image in the Media Library using the same hashing
/// implementation as Duplicate Finder. Hashing is streamed by ImageFileHasher.
/// </summary>
public sealed class MediaAssetRegistrar
{
    private readonly ImageFileHasher _hasher;
    private readonly IMediaLibraryRepository _repository;

    public MediaAssetRegistrar(
        IMediaLibraryRepository repository,
        ImageFileHasher? hasher = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasher = hasher ?? new ImageFileHasher();
    }

    public async Task<MediaAsset> RegisterFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A file path is required.", nameof(path));

        var record = await _hasher.HashAsync(path, cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var asset = new MediaAsset(
            Guid.NewGuid(),
            record.Sha256,
            null,
            record.PHash,
            record.DHash,
            record.IsAnimated,
            record.Width,
            record.Height,
            record.Format,
            record.SizeBytes,
            now,
            now);
        var location = new MediaLocation(
            Guid.NewGuid(),
            asset.Id,
            record.FullPath,
            record.SizeBytes,
            record.LastWriteTimeUtc,
            now,
            true);

        return await _repository.RegisterAsync(asset, location, cancellationToken).ConfigureAwait(false);
    }
}
