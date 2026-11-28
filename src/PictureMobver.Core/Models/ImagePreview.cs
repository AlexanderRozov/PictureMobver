namespace PictureMobver.Core.Models;

/// <summary>Decoded preview payload. The byte buffer is owned by the caller.</summary>
public sealed record ImagePreview(int Width, int Height, int RowBytes, byte[] Pixels);
