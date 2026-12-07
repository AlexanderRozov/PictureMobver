using PictureMobver.Application.Gallery;

namespace PictureMobver.Infrastructure.Caching;

public sealed record CachedViewerMedia(StagedMediaFile File, bool IsLocal, bool IsSample);
