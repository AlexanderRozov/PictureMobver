namespace PictureMobver.Core;

public sealed record ImageFile(string FullPath, long SizeBytes, DateTime LastModifiedUtc)
{
    public string FileName => Path.GetFileName(FullPath);
    public string? DuplicateLabel { get; init; }
    public bool HasDuplicates => IsExactDuplicate || IsVisualMatch;
    public bool IsExactDuplicate => DuplicateLabel?.StartsWith("EXACT DUPLICATE", StringComparison.Ordinal) == true;
    public bool IsVisualMatch => DuplicateLabel?.StartsWith("VISUAL MATCH", StringComparison.Ordinal) == true;
    public bool IsUnique => DuplicateLabel?.StartsWith("UNIQUE", StringComparison.Ordinal) == true;
    public bool HasDuplicateScanStatus => !string.IsNullOrWhiteSpace(DuplicateLabel);
}
public sealed record SortDestination(string Name, string DirectoryPath);
public enum SortMode { Move, Copy }
public sealed record SortOperation(string SourcePath, string DestinationPath, SortMode Mode, DateTime CompletedAtUtc);
