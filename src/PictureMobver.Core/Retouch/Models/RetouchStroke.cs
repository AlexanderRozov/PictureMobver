namespace PictureMobver.Core.Retouch.Models;

public sealed record RetouchStroke(
    IReadOnlyList<RetouchPoint> Points,
    double BrushSize);
