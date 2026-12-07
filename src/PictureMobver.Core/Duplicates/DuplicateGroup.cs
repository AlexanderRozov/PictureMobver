namespace PictureMobver.Core.Duplicates;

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
