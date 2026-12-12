using OpenCvSharp;
using PictureMobver.Application.Imaging;
using SkiaSharp;
using PictureMobver.Core.Retouch.Abstractions;
using PictureMobver.Core.Retouch.Models;

namespace PictureMobver.Infrastructure.Retouch;

/// <summary>
/// Local, classical OpenCV inpainting. The original file is only read; output is written
/// to the explicitly supplied destination path.
/// </summary>
public sealed class OpenCvInpaintingEngine : IInpaintingEngine
{
    public Task<RetouchResult> ProcessAsync(
        RetouchRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => Process(request, progress, cancellationToken), cancellationToken);
    }

    private static RetouchResult Process(
        RetouchRequest request,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(request.SourcePath))
            throw new FileNotFoundException("Source image was not found.", request.SourcePath);
        if (request.Strokes.Count == 0 || request.Strokes.All(x => x.Points.Count == 0))
            throw new InvalidOperationException("Paint a mask over the area to retouch first.");
        if (!double.IsFinite(request.InpaintRadius) || request.InpaintRadius <= 0 || request.InpaintRadius > 100)
            throw new ArgumentOutOfRangeException(nameof(request), "Inpainting radius must be between 0 and 100.");

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report("Loading source image…");

        using (var codec = SKCodec.Create(request.SourcePath)
            ?? throw new InvalidDataException("The source image format is not supported."))
        {
            var info = codec.Info;
            var pixelCount = (long)info.Width * info.Height;
            if (info.Width <= 0 || info.Height <= 0 ||
                info.Width > ImageDecodeLimits.MaximumImageDimension ||
                info.Height > ImageDecodeLimits.MaximumImageDimension ||
                pixelCount > 16_777_216)
                throw new InvalidDataException(
                    $"Retouch input exceeds the {ImageDecodeLimits.MaximumImageDimension} × {ImageDecodeLimits.MaximumImageDimension} dimension or 16 MP working-set limit.");
        }

        using var source = Cv2.ImRead(request.SourcePath, ImreadModes.Unchanged);
        if (source.Empty())
            throw new InvalidDataException("OpenCV could not decode the source image.");

        var width = source.Width;
        var height = source.Height;
        var channels = source.Channels();
        if (channels is not (1 or 3 or 4))
            throw new NotSupportedException($"Images with {channels} channels are not supported.");

        using var mask = new Mat(height, width, MatType.CV_8UC1, Scalar.Black);
        DrawMask(mask, request.Strokes, width, height);

        if (Cv2.CountNonZero(mask) == 0)
            throw new InvalidOperationException("The mask is empty. Paint over the area to retouch.");

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report("Restoring selected area…");

        using var sourceColor = new Mat();
        using var resultColor = new Mat();
        Mat? alpha = null;

        try
        {
            if (channels == 4)
            {
                Cv2.ExtractChannel(source, alpha = new Mat(), 3);
                Cv2.CvtColor(source, sourceColor, ColorConversionCodes.BGRA2BGR);
            }
            else
            {
                source.CopyTo(sourceColor);
            }

            var method = request.Method == RetouchMethod.Telea
                ? InpaintTypes.Telea
                : InpaintTypes.NS;

            Cv2.Inpaint(sourceColor, mask, resultColor, request.InpaintRadius, method);

            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.DestinationPath))!);

            using var finalImage = new Mat();
            if (alpha is not null)
            {
                Cv2.CvtColor(resultColor, finalImage, ColorConversionCodes.BGR2BGRA);
                Cv2.InsertChannel(alpha, finalImage, 3);
            }
            else
            {
                resultColor.CopyTo(finalImage);
            }

            progress?.Report("Saving result…");
            if (!Cv2.ImWrite(request.DestinationPath, finalImage))
                throw new IOException($"OpenCV could not save the result to '{request.DestinationPath}'.");

            return new RetouchResult(request.DestinationPath, width, height, alpha is not null);
        }
        finally
        {
            alpha?.Dispose();
        }
    }

    private static void DrawMask(Mat mask, IReadOnlyList<RetouchStroke> strokes, int width, int height)
    {
        foreach (var stroke in strokes)
        {
            if (stroke.Points.Count == 0)
                continue;

            var thickness = Math.Clamp((int)Math.Round(stroke.BrushSize), 1, Math.Max(width, height));
            var radius = Math.Max(1, thickness / 2);

            var first = ToCvPoint(stroke.Points[0], width, height);
            if (stroke.Points.Count == 1)
            {
                Cv2.Circle(mask, first, radius, Scalar.White, -1, LineTypes.AntiAlias);
                continue;
            }

            for (var i = 1; i < stroke.Points.Count; i++)
            {
                var next = ToCvPoint(stroke.Points[i], width, height);
                Cv2.Line(mask, first, next, Scalar.White, thickness, LineTypes.AntiAlias);
                Cv2.Circle(mask, next, radius, Scalar.White, -1, LineTypes.AntiAlias);
                first = next;
            }
        }
    }

    private static Point ToCvPoint(RetouchPoint point, int width, int height) =>
        new(
            Math.Clamp((int)Math.Round(point.X), 0, width - 1),
            Math.Clamp((int)Math.Round(point.Y), 0, height - 1));
}
