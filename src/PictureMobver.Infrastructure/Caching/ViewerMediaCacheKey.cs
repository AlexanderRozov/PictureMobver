using PictureMobver.Application.Gallery;

namespace PictureMobver.Infrastructure.Caching;

public readonly record struct ViewerMediaCacheKey(string SourceId, long PostId, int MediaIndex);
