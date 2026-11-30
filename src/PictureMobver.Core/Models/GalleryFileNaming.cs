namespace PictureMobver.Core.Models;

/// <summary>File naming conventions shared by providers (writers) and the UI (readers).</summary>
public static class GalleryFileNaming
{
    /// <summary>Appended to the file name when only a reduced-size sample could be saved instead of the original.</summary>
    public const string SampleSuffix = "_sample";

    public static bool IsSampleFile(string? path) =>
        !string.IsNullOrEmpty(path) &&
        Path.GetFileNameWithoutExtension(path).EndsWith(SampleSuffix, StringComparison.OrdinalIgnoreCase);
}
