using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources.Danboru;

internal sealed record DanbooruSourcePageResult(IReadOnlyList<GalleryPost> Posts, int RawCount);
