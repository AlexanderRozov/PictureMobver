using PictureMobver.Application.Gallery;

namespace PictureMobver.Infrastructure.Caching;

internal sealed record ViewerMediaDiskCacheEntry(CachedViewerMedia Media, LinkedListNode<ViewerMediaCacheKey> Node);
