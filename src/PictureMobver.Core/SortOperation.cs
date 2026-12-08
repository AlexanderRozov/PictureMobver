namespace PictureMobver.Core;

public sealed record SortOperation(string SourcePath, string DestinationPath, SortMode Mode, DateTime CompletedAtUtc);
