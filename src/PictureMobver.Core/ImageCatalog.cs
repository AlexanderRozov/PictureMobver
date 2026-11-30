namespace PictureMobver.Core;

public sealed class ImageCatalog
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".webp" };

    public Task<IReadOnlyList<ImageFile>> ScanAsync(string directory, bool recursive = true, CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<ImageFile>>(() =>
        {
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
            var files = new List<ImageFile>();
            var options = new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var path in Directory.EnumerateFiles(directory, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Extensions.Contains(Path.GetExtension(path))) continue;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists) files.Add(new ImageFile(info.FullName, info.Length, info.LastWriteTimeUtc));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName));
            return files;
        }, cancellationToken);
}
