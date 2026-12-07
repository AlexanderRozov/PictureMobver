namespace PictureMobver.Core.Duplicates;

public sealed record DuplicateScanProgress(
    int DiscoveredFiles,
    int ProcessedFiles,
    int FailedFiles,
    string? CurrentPath);
