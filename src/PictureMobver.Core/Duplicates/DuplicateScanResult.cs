namespace PictureMobver.Core.Duplicates;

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
