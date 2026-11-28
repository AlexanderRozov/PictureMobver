using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Caching;

/// <summary>Decorates any preview provider with a byte-bounded LRU cache.</summary>
public sealed class CachedImagePreviewProvider : IImagePreviewProvider
{
    private readonly IImagePreviewProvider _inner;
    private readonly WeightedLruCache<string, ImagePreview> _cache;

    public CachedImagePreviewProvider(IImagePreviewProvider inner, long capacityBytes = 128L * 1024 * 1024)
    {
        _inner = inner;
        _cache = new WeightedLruCache<string, ImagePreview>(capacityBytes);
    }

    public async Task<ImagePreview> LoadAsync(ImageAsset asset, int maxWidth, int maxHeight, CancellationToken cancellationToken = default)
    {
        var key = $"{asset.SourceId}|{asset.Id}|{asset.SizeBytes}|{asset.LastModified?.UtcDateTime.Ticks}|{maxWidth}x{maxHeight}";
        if (_cache.TryGet(key, out var cached)) return cached;
        var preview = await _inner.LoadAsync(asset, maxWidth, maxHeight, cancellationToken).ConfigureAwait(false);
        _cache.Set(key, preview, preview.Pixels.LongLength);
        return preview;
    }
}
