using System.Collections.Concurrent;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>
/// Filesystem-backed index of image files already present in the selected gallery destination.
/// Only paths and file metadata are retained; image contents are opened on demand.
/// </summary>
public sealed class LocalGalleryFileIndex : ILocalGalleryFileIndex
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff"
    };

    private readonly ConcurrentDictionary<string, LocalGalleryFile> _files =
        new(StringComparer.OrdinalIgnoreCase);

    public int Count => _files.Count;
    public IReadOnlyCollection<string> Stems => _files.Keys.ToArray();
    public IReadOnlyCollection<string> OriginalStems => _files
        .Where(pair => !pair.Value.IsSample)
        .Select(pair => pair.Key)
        .ToArray();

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
                    if (info.Length <= 0 || !HasValidImageHeader(path, extension))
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
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // A single inaccessible or concurrently modified file must not abort indexing.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Return the entries collected so far if directory enumeration is interrupted.
        }

        return index;
    }

    public bool TryGet(string sourceId, long postId, out LocalGalleryFile file)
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

    public void Remove(string sourceId, long postId) =>
        _files.TryRemove($"{sourceId}_{postId}", out _);

    public void Add(string sourceId, long postId, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        var stem = $"{sourceId}_{postId}";
        var file = new FileInfo(path);
        if (file.Length <= 0 || !SupportedExtensions.Contains(file.Extension) ||
            !HasValidImageHeader(path, file.Extension))
            return;

        var isSample = GalleryFileNaming.IsSampleFile(path);
        if (isSample)
            stem += GalleryFileNaming.SampleSuffix;

        var key = isSample ? stem[..^GalleryFileNaming.SampleSuffix.Length] : stem;
        var candidate = new LocalGalleryFile(path, isSample, file.Length);
        _files.AddOrUpdate(key, candidate, (_, existing) => Prefer(candidate, existing));
    }

    private static bool HasValidImageHeader(string path, string extension)
    {
        Span<byte> header = stackalloc byte[16];
        using var stream = File.OpenRead(path);
        var read = stream.Read(header);
        return extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".png" => read >= 8 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            ".gif" => read >= 6 && (header[..6].SequenceEqual("GIF87a"u8) || header[..6].SequenceEqual("GIF89a"u8)),
            ".webp" => read >= 12 && header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 4).SequenceEqual("WEBP"u8),
            ".bmp" => read >= 2 && header[0] == (byte)'B' && header[1] == (byte)'M',
            ".tif" or ".tiff" => read >= 4 &&
                (header[..4].SequenceEqual(new byte[] { 0x49, 0x49, 0x2A, 0x00 }) ||
                 header[..4].SequenceEqual(new byte[] { 0x4D, 0x4D, 0x00, 0x2A })),
            ".avif" => read >= 12 && header.Slice(4, 4).SequenceEqual("ftyp"u8) &&
                (header.Slice(8, 4).SequenceEqual("avif"u8) ||
                 header.Slice(8, 4).SequenceEqual("avis"u8) ||
                 header.Slice(8, 4).SequenceEqual("mif1"u8)),
            _ => false
        };
    }

    private static LocalGalleryFile Prefer(LocalGalleryFile candidate, LocalGalleryFile existing)
    {
        if (candidate.IsSample != existing.IsSample)
            return candidate.IsSample ? existing : candidate;

        return candidate.Length > existing.Length ? candidate : existing;
    }
}

public sealed class LocalGalleryFileIndexFactory : ILocalGalleryFileIndexFactory
{
    public ILocalGalleryFileIndex CreateEmpty() => new LocalGalleryFileIndex();
    public ILocalGalleryFileIndex Build(string directory) => LocalGalleryFileIndex.Build(directory);
}
