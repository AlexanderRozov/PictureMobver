using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>
/// Fetches bounded gallery preview bytes through the shared provider request gate. It owns
/// URL validation, response-size limits, HTML/error detection and adaptive-gate feedback;
/// decoding and bitmap ownership remain in the desktop presenter.
/// </summary>
public sealed class GalleryThumbnailAcquisitionService
{
    private const int MaximumPreviewBytes = 4 * 1024 * 1024;
    private readonly GallerySourceProviderRegistry _providers;
    private readonly IGalleryDownloadQueue _queue;

    public GalleryThumbnailAcquisitionService(
        GallerySourceProviderRegistry providers,
        IGalleryDownloadQueue queue)
    {
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    public Task<byte[]> LoadPreviewBytesAsync(
        GalleryPost post,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        return LoadBytesAsync(
            post,
            post.PreviewUrl,
            MaximumPreviewBytes,
            useViewerEndpoint: false,
            cancellationToken);
    }

    /// <summary>
    /// Acquires a larger preview from either the provider preview URL or its viewer/original
    /// endpoint. The caller owns caching and image decoding.
    /// </summary>
    public Task<byte[]> LoadViewerPreviewBytesAsync(
        GalleryPost post,
        string mediaUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        return LoadBytesAsync(
            post,
            mediaUrl,
            32 * 1024 * 1024,
            useViewerEndpoint: string.Equals(
                mediaUrl, post.FileUrl, StringComparison.OrdinalIgnoreCase),
            cancellationToken);
    }

    private async Task<byte[]> LoadBytesAsync(
        GalleryPost post,
        string? mediaUrl,
        int maximumBytes,
        bool useViewerEndpoint,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!Uri.TryCreate(mediaUrl, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Invalid or non-HTTPS gallery media URL.");

            await using var requestPermit =
                await _queue.AcquireProviderRequestAsync(post.SourceId, cancellationToken);
            var provider = _providers.GetRequired(post.SourceId);
            await using var stream = useViewerEndpoint
                ? await provider.OpenViewerReadAsync(post, 0, cancellationToken)
                : await provider.OpenReadAsync(uri, cancellationToken);
            var bytes = await ReadBoundedAsync(stream, maximumBytes, cancellationToken);
            if (LooksLikeNonImageResponse(bytes))
                throw new InvalidDataException("The source returned HTML or structured data instead of an image.");

            _queue.ReportProviderRequestSuccess(post.SourceId);
            return bytes;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (exception is HttpRequestException)
            {
                var failure = DownloadFailureClassifier.Classify(
                    exception, DownloadFailureStage.Transport);
                if (failure.IsRetryable)
                {
                    _queue.ReportProviderRequestFailure(
                        post.SourceId,
                        rateLimited: failure.Category == DownloadFailureCategory.RateLimited);
                }
            }
            else if (exception is InvalidDataException or IOException)
            {
                _queue.ReportProviderRequestFailure(post.SourceId);
            }

            throw;
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(
        Stream input,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > maximumBytes)
                throw new InvalidDataException(
                    $"Image response exceeds {maximumBytes / 1024 / 1024} MB.");
            await memory.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (memory.Length == 0)
            throw new InvalidDataException("The image server returned an empty response.");
        return memory.ToArray();
    }

    private static bool LooksLikeNonImageResponse(byte[] bytes)
    {
        var prefix = System.Text.Encoding.UTF8.GetString(
                bytes, 0, Math.Min(bytes.Length, 512))
            .TrimStart('\uFEFF', ' ', '\t', '\r', '\n');

        return prefix.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("<", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("{", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("[", StringComparison.OrdinalIgnoreCase);
    }
}
