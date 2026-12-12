namespace PictureMobver.Application.Imaging;

public enum ImageConversionFormat
{
    Png,
    Jpeg,
    WebP
}

public sealed record ImageConversionResult(byte[] Bytes, string Sha256);

/// <summary>Converts a still image to an encoded output format.</summary>
public interface IImageConverter
{
    Task<ImageConversionResult> ConvertAsync(
        string sourcePath,
        ImageConversionFormat format,
        CancellationToken cancellationToken = default);
}
