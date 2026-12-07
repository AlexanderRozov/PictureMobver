namespace PictureMobver.Core.Retouch.Models;

public sealed record RetouchRequest(
    string SourcePath,
    string DestinationPath,
    IReadOnlyList<RetouchStroke> Strokes,
    double InpaintRadius,
    RetouchMethod Method);
