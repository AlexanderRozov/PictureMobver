namespace PictureMobver.Core;

public sealed record ImageFile(string FullPath, long SizeBytes, DateTime LastModifiedUtc)
{
    public string FileName => Path.GetFileName(FullPath);
    public string? DuplicateLabel { get; init; }
    public bool HasDuplicates => !string.IsNullOrWhiteSpace(DuplicateLabel);
}
public sealed record SortDestination(string Name, string DirectoryPath);
public enum SortMode { Move, Copy }
public sealed record SortOperation(string SourcePath, string DestinationPath, SortMode Mode, DateTime CompletedAtUtc);
