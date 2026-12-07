namespace PictureMobver.Core.Duplicates;

public sealed record DuplicateScanOptions(
    IReadOnlyList<string> Directories,
    bool Recursive = true,
    bool IncludeVisualDuplicates = true,
    bool ForceRescan = false,
    int MaxConcurrency = 4,
    int PHashDistanceThreshold = 8,
    int DHashDistanceThreshold = 10,
    IReadOnlyList<string>? PersistentDirectories = null);
