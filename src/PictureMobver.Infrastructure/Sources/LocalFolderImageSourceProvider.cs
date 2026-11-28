using System.Runtime.CompilerServices;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>Streaming local-folder provider. It does not sort or materialize the whole folder.</summary>
public sealed class LocalFolderImageSourceProvider : IImageSourceProvider
{
    private static readonly HashSet<string> DefaultExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".webp", ".bmp", ".dib", ".ico", ".wbmp" };

    public string ProviderId => "local-folder";

    public async IAsyncEnumerable<ImageAsset> EnumerateAsync(
        ImageSourceRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(request.Location))
            throw new DirectoryNotFoundException($"Source directory not found: {request.Location}");

        var extensions = request.Extensions is { Count: > 0 }
            ? new HashSet<string>(request.Extensions, StringComparer.OrdinalIgnoreCase)
            : DefaultExtensions;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = request.Recursive,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var processed = 0;
        foreach (var path in Directory.EnumerateFiles(request.Location, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!extensions.Contains(Path.GetExtension(path))) continue;

            FileInfo info;
            try
            {
                info = new FileInfo(path);
                if (!info.Exists) continue;
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            yield return new ImageAsset(
                Id: Path.GetFullPath(path),
                SourceId: request.SourceId,
                DisplayName: info.Name,
                ContentType: GetContentType(info.Extension),
                SizeBytes: info.Length,
                LastModified: info.LastWriteTimeUtc,
                LocalPath: info.FullName);

            // Yield control periodically so a large directory scan does not monopolize a worker.
            if ((++processed & 0x3F) == 0) await Task.Yield();
        }
    }

    public ValueTask<Stream> OpenReadAsync(ImageAsset asset, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(asset.LocalPath))
            throw new InvalidOperationException("The asset does not belong to a local-folder source.");
        Stream stream = new FileStream(asset.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024, options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        return ValueTask.FromResult(stream);
    }

    private static string GetContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" or ".jpe" or ".jfif" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" or ".dib" => "image/bmp",
        ".ico" => "image/x-icon",
        ".wbmp" => "image/vnd.wap.wbmp",
        _ => "application/octet-stream"
    };
}
