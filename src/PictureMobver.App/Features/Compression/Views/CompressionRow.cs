using PictureMobver.App.Resources;
using PictureMobver.App.Features.Compression.Views;
using PictureMobver.Infrastructure.Compression;

namespace PictureMobver.App;

internal sealed record CompressionRow(
    string FileName,
    string OriginalSize,
    string CompressedSize,
    string Savings,
    string Status,
    string FullPath)
{
    public string Detail => FullPath;
    public bool IsEligible { get; init; }

    public static CompressionRow FromResult(string sourcePath, CompressionItemResult result)
    {
        var status = result.Status switch
        {
            CompressionStatus.Compressed => Strings.Status_CompressionRowCompressed,
            CompressionStatus.SkippedNoSavings => Strings.Status_CompressionRowNoSavings,
            CompressionStatus.SkippedExisting => Strings.Status_CompressionRowAlreadyExists,
            CompressionStatus.SkippedAnimated => Strings.Status_CompressionRowAnimatedSkipped,
            CompressionStatus.SkippedBelowThreshold => Strings.Status_CompressionRowBelowThreshold,
            CompressionStatus.SkippedUnsupported => Strings.Status_CompressionRowSkipped,
            _ => Strings.Status_CompressionRowFailed
        };
        return new CompressionRow(
            Path.GetFileName(sourcePath),
            CompressorView.FormatBytes(result.OriginalSizeBytes),
            result.CompressedSizeBytes > 0 ? CompressorView.FormatBytes(result.CompressedSizeBytes) : "—",
            result.SavedBytes > 0 ? $"{result.SavedPercent:0.##}%" : "—",
            status + (string.IsNullOrWhiteSpace(result.Message) ? "" : $" · {result.Message}"),
            sourcePath);
    }
}
