namespace PictureMobver.Core.Duplicates;

public enum DuplicateGroupKind
{
    Exact,
    Visual
}

public sealed record DuplicateRoot(string Path, DateTimeOffset AddedAtUtc);

public sealed record DuplicateScanOptions(
    IReadOnlyList<string> Directories,
    bool Recursive = true,
    bool IncludeVisualDuplicates = true,
    bool ForceRescan = false,
    int MaxConcurrency = 4,
    int PHashDistanceThreshold = 8,
    int DHashDistanceThreshold = 10,
    IReadOnlyList<string>? PersistentDirectories = null);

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

public sealed record DuplicateScanError(string Path, string Message);

public sealed record DuplicateGroup(
    DuplicateGroupKind Kind,
    IReadOnlyList<DuplicateFileRecord> Files,
    int? MaximumPHashDistance = null,
    int? MaximumDHashDistance = null)
{
    public long WastedBytes => Files.Count <= 1
        ? 0
        : Files.OrderByDescending(file => file.SizeBytes).Skip(1).Sum(file => file.SizeBytes);
}

public sealed record DuplicateScanProgress(
    int DiscoveredFiles,
    int ProcessedFiles,
    int FailedFiles,
    string? CurrentPath);

public sealed record DuplicateScanResult(
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    IReadOnlyList<DuplicateFileRecord> Files,
    IReadOnlyList<DuplicateGroup> ExactGroups,
    IReadOnlyList<DuplicateGroup> VisualGroups,
    IReadOnlyList<DuplicateScanError> Errors,
    int? PHashDistanceThreshold = null,
    int? DHashDistanceThreshold = null)
{
    public int DuplicateGroupCount => ExactGroups.Count + VisualGroups.Count;
    public int DuplicateFileCount => ExactGroups.Sum(group => group.Files.Count) +
                                     VisualGroups.Sum(group => group.Files.Count);
}
