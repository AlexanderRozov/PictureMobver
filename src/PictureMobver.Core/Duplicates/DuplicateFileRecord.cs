namespace PictureMobver.Core.Duplicates;

public sealed record DuplicateFileRecord(
    string FullPath,
    long SizeBytes,
    DateTime LastWriteTimeUtc,
    string Sha256,
    ulong? PHash,
    ulong? DHash,
    bool IsAnimated,
    int Width,
    int Height,
    string Format);
