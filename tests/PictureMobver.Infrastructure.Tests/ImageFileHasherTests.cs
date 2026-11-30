using PictureMobver.Infrastructure.Duplicates;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ImageFileHasherTests
{
    [Fact]
    public async Task HashAsync_StaticImage_ProducesShaAndPerceptualHashes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"duplicate-hasher-{Guid.NewGuid():N}.png");
        try
        {
            using var bitmap = new SKBitmap(new SKImageInfo(64, 48, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = SKColors.DarkBlue };
                canvas.DrawRect(new SKRect(8, 8, 52, 40), paint);
                canvas.Flush();
            }

            using (var image = SKImage.FromBitmap(bitmap))
            using (var encoded = image.Encode(SKEncodedImageFormat.Png, 100))
                await File.WriteAllBytesAsync(path, encoded.ToArray());

            var result = await new ImageFileHasher().HashAsync(path);

            Assert.Equal(64, result.Sha256.Length);
            Assert.NotNull(result.PHash);
            Assert.NotNull(result.DHash);
            Assert.False(result.IsAnimated);
            Assert.Equal(64, result.Width);
            Assert.Equal(48, result.Height);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
