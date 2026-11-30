namespace PictureMobver.Core.Duplicates;

public interface IDuplicateScanner
{
    Task<DuplicateScanResult> ScanAsync(
        DuplicateScanOptions options,
        IProgress<DuplicateScanProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
