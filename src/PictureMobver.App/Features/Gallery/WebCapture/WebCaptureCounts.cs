namespace PictureMobver.App.Features.Gallery;

/// <summary>Captured item/image counters exposed by a WebView capture provider.</summary>
internal sealed record WebCaptureCounts(int Items, int Images, int Secondary = 0);
