namespace PictureMobver.Core.Retouch.Models;

public enum RetouchMethod
{
    Telea,
    NavierStokes
}

public sealed record RetouchPoint(double X, double Y);

public sealed record RetouchStroke(
    IReadOnlyList<RetouchPoint> Points,
    double BrushSize);

public sealed record RetouchRequest(
    string SourcePath,
    string DestinationPath,
    IReadOnlyList<RetouchStroke> Strokes,
    double InpaintRadius,
    RetouchMethod Method);

public sealed record RetouchResult(
    string OutputPath,
    int Width,
    int Height,
    bool HasAlpha);
