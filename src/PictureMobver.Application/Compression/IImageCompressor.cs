namespace PictureMobver.Application.Compression;

/// <summary>Application contract for creating compressed copies of supported still images.</summary>
public interface IImageCompressor
{
    bool IsSupported(string path);
    Task<CompressionItemResult> CompressAsync(
        string sourcePath,
        string outputDirectory,
        CompressionOptions options,
        CancellationToken cancellationToken = default);
}
