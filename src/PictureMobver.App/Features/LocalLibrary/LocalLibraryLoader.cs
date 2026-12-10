using System.Runtime.CompilerServices;
using PictureMobver.Application.Catalog;
using PictureMobver.Core;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Streams local image records from the catalog in bounded batches.
/// It knows nothing about UI controls, preview selection, tags or search filters.
/// </summary>
internal sealed class LocalLibraryLoader
{
    private readonly StreamImageCatalog _catalog;

    public LocalLibraryLoader(StreamImageCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public async IAsyncEnumerable<IReadOnlyList<ImageFileRecord>> ReadBatchesAsync(
        string sourceId,
        string directoryPath,
        int batchSize,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var request = new ImageSourceRequest(sourceId, directoryPath, Recursive: true);
        var pending = new List<ImageFileRecord>(batchSize);

        await foreach (var asset in _catalog.ExecuteAsync(request, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var localPath = asset.LocalPath;
            if (string.IsNullOrWhiteSpace(localPath))
                continue;

            pending.Add(new ImageFileRecord(
                localPath,
                asset.SizeBytes ?? 0,
                asset.LastModified?.UtcDateTime ?? DateTime.MinValue));

            if (pending.Count < batchSize)
                continue;

            yield return pending.ToArray();
            pending.Clear();
        }

        if (pending.Count > 0)
            yield return pending.ToArray();
    }
}
