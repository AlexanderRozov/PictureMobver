using System.Collections.Concurrent;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

internal sealed record LocalGalleryFile(string Path, bool IsSample, long Length);

/// <summary>
/// A lightweight index of image files already present in the selected gallery destination.
/// Only paths and file metadata are retained; image contents are opened on demand.
/// </summary>
internal sealed class LocalGalleryFileIndex
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff"
    };

    private readonly ConcurrentDictionary<string, LocalGalleryFile> _files =
        new(StringComparer.OrdinalIgnoreCase);

    public int Count => _files.Count;

    public static LocalGalleryFileIndex Build(string directory)
    {
        var index = new LocalGalleryFileIndex();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return index;

        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var extension = Path.GetExtension(path);
                    if (!SupportedExtensions.Contains(extension))
                        continue;

                    var info = new FileInfo(path);
                    if (info.Length <= 0)
                        continue;

                    var stem = Path.GetFileNameWithoutExtension(path);
                    var isSample = GalleryFileNaming.IsSampleFile(path);
                    if (isSample)
                        stem = stem[..^GalleryFileNaming.SampleSuffix.Length];

                    if (string.IsNullOrWhiteSpace(stem))
                        continue;

                    var candidate = new LocalGalleryFile(path, isSample, info.Length);
                    index._files.AddOrUpdate(
                        stem,
                        candidate,
                        (_, existing) => Prefer(candidate, existing));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // A single inaccessible or concurrently modified file must not abort indexing.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Return the entries collected so far if directory enumeration is interrupted.
        }

        return index;
    }

    public bool TryGet(string sourceId, long postId, string? preferredExtension, out LocalGalleryFile file)
    {
        var key = $"{sourceId}_{postId}";
        if (!_files.TryGetValue(key, out file!))
            return false;

        if (!File.Exists(file.Path))
        {
            _files.TryRemove(key, out _);
            file = null!;
            return false;
        }

        return true;
    }

    public void Add(string sourceId, long postId, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        var stem = $"{sourceId}_{postId}";
        var file = new FileInfo(path);
        if (file.Length <= 0 || !SupportedExtensions.Contains(file.Extension))
            return;

        var isSample = GalleryFileNaming.IsSampleFile(path);
        if (isSample)
            stem += GalleryFileNaming.SampleSuffix;

        var key = isSample ? stem[..^GalleryFileNaming.SampleSuffix.Length] : stem;
        var candidate = new LocalGalleryFile(path, isSample, file.Length);
        _files.AddOrUpdate(key, candidate, (_, existing) => Prefer(candidate, existing));
    }

    private static LocalGalleryFile Prefer(LocalGalleryFile candidate, LocalGalleryFile existing)
    {
        if (candidate.IsSample != existing.IsSample)
            return candidate.IsSample ? existing : candidate;

        return candidate.Length > existing.Length ? candidate : existing;
    }
}
