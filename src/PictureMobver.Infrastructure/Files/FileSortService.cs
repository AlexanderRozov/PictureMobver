using PictureMobver.Core;
using PictureMobver.Core.Abstractions;

namespace PictureMobver.Infrastructure.Files;

/// <summary>Filesystem-backed implementation of the file sorting contract.</summary>
public sealed class FileSortService : IFileSortService
{
    public SortOperation Sort(string sourcePath, string destinationDirectory, SortMode mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Source image not found.", sourcePath);
        Directory.CreateDirectory(destinationDirectory);
        var destination = UniquePath(destinationDirectory, Path.GetFileName(sourcePath));
        switch (mode)
        {
            case SortMode.Move: File.Move(sourcePath, destination); break;
            case SortMode.Copy: File.Copy(sourcePath, destination, false); break;
            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
        return new SortOperation(sourcePath, destination, mode, DateTime.UtcNow);
    }

    public void Undo(SortOperation operation)
    {
        if (!File.Exists(operation.DestinationPath)) throw new FileNotFoundException("Sorted file not found.", operation.DestinationPath);
        if (operation.Mode == SortMode.Copy)
        {
            File.Delete(operation.DestinationPath);
            return;
        }

        if (File.Exists(operation.SourcePath))
            throw new IOException("Undo would overwrite an existing source file.");

        var directory = Path.GetDirectoryName(operation.SourcePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.Move(operation.DestinationPath, operation.SourcePath);
    }

    private static string UniquePath(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var i = 1; ; i++)
        {
            path = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(path)) return path;
        }
    }
}
