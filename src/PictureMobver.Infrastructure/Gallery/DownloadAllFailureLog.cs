using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>Appends Download All failures to the legacy tab-separated log format.</summary>
public sealed class DownloadAllFailureLog : IDownloadAllFailureLog
{
    public async Task AppendAsync(
        string destination,
        int page,
        GalleryPost post,
        string? error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{post.SourceId}\t#{post.Id}\tpage {page}\t{post.FileUrl}\t{error}{Environment.NewLine}";
            await File.AppendAllTextAsync(
                Path.Combine(destination, "download-all-failed.log"), line, cancellationToken);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Failure reporting must never stop the download pipeline.
        }
    }
}
