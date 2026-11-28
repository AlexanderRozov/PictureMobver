namespace PictureMobver.Core;

public sealed record ImageFile(string FullPath, long SizeBytes, DateTime LastModifiedUtc)
{
    public string FileName => Path.GetFileName(FullPath);
    public string Extension => Path.GetExtension(FullPath).ToLowerInvariant();
    public string SizeLabel => SizeBytes switch
    {
        >= 1_073_741_824 => $"{SizeBytes / 1_073_741_824d:N1} GB",
        >= 1_048_576 => $"{SizeBytes / 1_048_576d:N1} MB",
        >= 1_024 => $"{SizeBytes / 1_024d:N0} KB",
        _ => $"{SizeBytes} B"
    };
}
public sealed record SortDestination(string Name, string DirectoryPath);
public enum SortMode { Move, Copy }
public sealed record SortOperation(string SourcePath, string DestinationPath, SortMode Mode, DateTime CompletedAtUtc);
