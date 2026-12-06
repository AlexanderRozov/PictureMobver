namespace PictureMobver.Infrastructure.Sources;

/// <summary>Shared guard against successful HTML/JSON/XML challenge pages being saved as images.</summary>
internal static class MediaResponseValidator
{
    public static void EnsureImageContentType(string? mediaType, string host)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
            return;

        var normalized = mediaType.Trim();
        if (normalized.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("json", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Media host '{host}' returned {normalized} instead of an image. " +
                "The site may be showing a hotlink challenge, login page, or access error.");
        }
    }
}
