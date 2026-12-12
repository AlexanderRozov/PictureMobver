using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery.Download;

/// <summary>
/// Immutable extension allow/deny policy for gallery downloads. Ignore wins over allow,
/// matching the settings dialog contract. The policy is provider-neutral and safe for AOT.
/// </summary>
public sealed record DownloadExtensionPolicy(
    IReadOnlyList<string> AllowedExtensions,
    IReadOnlyList<string> IgnoredExtensions)
{
    public static DownloadExtensionPolicy Default { get; } = new(
        [".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff"],
        []);

    public bool IsAllowed(GalleryPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var extension = Normalize(post.FileExtension);
        if (extension.Length == 0)
            return false;

        if (IgnoredExtensions.Any(value =>
                Normalize(value).Equals(extension, StringComparison.OrdinalIgnoreCase)))
            return false;

        return AllowedExtensions.Any(value =>
            Normalize(value).Equals(extension, StringComparison.OrdinalIgnoreCase));
    }

    public static string Normalize(string? value)
    {
        var extension = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (extension.Length == 0)
            return string.Empty;
        return extension.StartsWith('.') ? extension : "." + extension;
    }
}
