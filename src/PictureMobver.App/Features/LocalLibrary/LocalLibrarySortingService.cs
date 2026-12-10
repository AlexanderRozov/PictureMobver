using PictureMobver.Core;
using PictureMobver.Core.Abstractions;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Owns file-sort execution and the Local Browser undo history.
/// Presentation code remains responsible for updating the visible image collections.
/// </summary>
internal sealed class LocalLibrarySortingService
{
    private readonly IFileSortService _fileSortService;
    private readonly Stack<SortOperation> _undoOperations = new();

    public LocalLibrarySortingService(IFileSortService fileSortService)
    {
        _fileSortService = fileSortService ?? throw new ArgumentNullException(nameof(fileSortService));
    }

    public bool CanUndo => _undoOperations.Count > 0;

    public SortOperation Sort(string sourcePath, string destinationPath, SortMode mode)
    {
        var operation = _fileSortService.Sort(sourcePath, destinationPath, mode);
        _undoOperations.Push(operation);
        return operation;
    }

    public bool TryGetUndo(out SortOperation? operation)
    {
        if (_undoOperations.TryPeek(out var current))
        {
            operation = current;
            return true;
        }

        operation = null;
        return false;
    }

    public SortOperation UndoLast()
    {
        if (!_undoOperations.TryPeek(out var operation))
            throw new InvalidOperationException("There is no local-library sort operation to undo.");

        _fileSortService.Undo(operation);
        _undoOperations.Pop();
        return operation;
    }
}
