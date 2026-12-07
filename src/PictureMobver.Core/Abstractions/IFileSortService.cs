using PictureMobver.Core;

namespace PictureMobver.Core.Abstractions;

/// <summary>Defines file sorting operations without exposing filesystem implementation details to Core consumers.</summary>
public interface IFileSortService
{
    SortOperation Sort(string sourcePath, string destinationDirectory, SortMode mode);

    void Undo(SortOperation operation);
}
