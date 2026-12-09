namespace PictureMobver.Core;

public sealed record ImageFileRecord(string FullPath, long SizeBytes, DateTime LastModifiedUtc)
{
    public string FileName => Path.GetFileName(FullPath);
    public string? DuplicateLabel { get; init; }
    public IReadOnlyList<string> LocalTags { get; init; } = [];
    public IReadOnlyList<string> ProviderTags { get; init; } = [];
    public bool TagMetadataLoaded { get; init; }
    public bool HasLocalTags => LocalTags.Count > 0;
    public bool HasProviderTags => ProviderTags.Count > 0;
    public string ProviderTagText => ProviderTags.Count == 0 ? string.Empty : $"source: {string.Join(", ", ProviderTags)}";
    public string LocalTagText => LocalTags.Count == 0 ? string.Empty : $"local: {string.Join(", ", LocalTags)}";
    public bool HasDuplicates => IsExactDuplicate || IsVisualMatch;
    public bool IsExactDuplicate => DuplicateLabel?.StartsWith("EXACT DUPLICATE", StringComparison.Ordinal) == true;
    public bool IsVisualMatch => DuplicateLabel?.StartsWith("VISUAL MATCH", StringComparison.Ordinal) == true;
    public bool IsUnique => DuplicateLabel?.StartsWith("UNIQUE", StringComparison.Ordinal) == true;
    public bool HasDuplicateScanStatus => !string.IsNullOrWhiteSpace(DuplicateLabel);
}
