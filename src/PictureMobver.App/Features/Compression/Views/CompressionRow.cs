using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PictureMobver.Infrastructure.Compression;
using System.Collections.ObjectModel;
using System.Globalization;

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

    public static CompressionRow FromResult(string sourcePath, CompressionItemResult result)
    {
        var status = result.Status switch
        {
            CompressionStatus.Compressed => "Compressed",
            CompressionStatus.SkippedNoSavings => "No savings",
            CompressionStatus.SkippedExisting => "Already exists",
            CompressionStatus.SkippedAnimated => "Animated · skipped",
            CompressionStatus.SkippedBelowThreshold => "Below threshold",
            CompressionStatus.SkippedUnsupported => "Skipped",
            _ => "Failed"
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
