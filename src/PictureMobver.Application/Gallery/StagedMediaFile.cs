namespace PictureMobver.Application.Gallery;

/// <summary>Verified temporary media file produced by a streaming transfer.</summary>
public sealed record StagedMediaFile(string Path, long ByteLength, string Sha256, string Extension);
