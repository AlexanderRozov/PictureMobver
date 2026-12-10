using PictureMobver.Core;
using System.Collections.ObjectModel;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Mutable Local Browser state shared by the presenter and its focused feature coordinators.
/// It contains presentation state only; persistence and filtering rules live in their services.
/// </summary>
internal sealed class LocalLibraryState
{
    public ObservableCollection<ImageFileRecord> AllImagesRecords { get; } = [];
    public ObservableCollection<ImageFileRecord> ImagesRecords { get; } = [];
    public List<SortDestination> Destinations { get; } = [];

    public SortDestination? ActiveDestination { get; set; }
    public string? Source { get; set; }
    public string? ActiveSourceId { get; set; }
    public int SelectedIndex { get; set; }
    public bool SortInProgress { get; set; }
}
