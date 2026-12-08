namespace PictureMobver.Core.Retouch.Models;

public sealed record RetouchResult(
    string OutputPath,
    int Width,
    int Height,
    bool HasAlpha);
