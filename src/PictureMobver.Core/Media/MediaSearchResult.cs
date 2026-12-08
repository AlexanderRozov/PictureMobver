namespace PictureMobver.Core.Media;

public sealed record MediaSearchResult(
    MediaAsset Asset,
    MediaLocation PrimaryLocation);