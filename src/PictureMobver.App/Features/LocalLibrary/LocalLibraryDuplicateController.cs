using PictureMobver.App.Resources;
using PictureMobver.Application.LocalLibrary;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PictureMobver.App.Features.Duplicates;
using PictureMobver.Core;
using PictureMobver.Core.Duplicates;
using System.Collections.ObjectModel;
using PictureMobver.Infrastructure.Duplicates;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Owns the Local Library's duplicate-finder and review workflow.
/// It updates the supplied collections but does not own scan or selection state.
/// </summary>
internal sealed class LocalLibraryDuplicateController
{
    private readonly Window _owner;
    private readonly TextBlock _status;
    private readonly IDuplicateIndexRepository _repository;
    private readonly IDuplicateScanner _scanner;
    private readonly ObservableCollection<ImageFileRecord> _allImages;
    private readonly ObservableCollection<ImageFileRecord> _visibleImages;

    public TextBlock StatusLabel { get; }
    public IDuplicateIndexRepository DuplicateIndexRepository { get; }
    public IDuplicateScanner DuplicateScanner { get; }
    public ObservableCollection<ImageFileRecord> AllImagesRecords { get; }
    public ObservableCollection<ImageFileRecord> ImagesRecords { get; }

    public LocalLibraryDuplicateController(
        Window owner,
        TextBlock status,
        SqliteDuplicateIndexRepository repository,
        IDuplicateScanner scanner,
        ObservableCollection<ImageFileRecord> allImages,
        ObservableCollection<ImageFileRecord> visibleImages)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _status = status ?? throw new ArgumentNullException(nameof(status));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _allImages = allImages ?? throw new ArgumentNullException(nameof(allImages));
        _visibleImages = visibleImages ?? throw new ArgumentNullException(nameof(visibleImages));
    }

    public LocalLibraryDuplicateController(Window owner, TextBlock statusLabel, IDuplicateIndexRepository duplicateIndexRepository, IDuplicateScanner duplicateScanner, ObservableCollection<ImageFileRecord> allImagesRecords, ObservableCollection<ImageFileRecord> imagesRecords)
    {
        _owner = owner;
        StatusLabel = statusLabel;
        DuplicateIndexRepository = duplicateIndexRepository;
        DuplicateScanner = duplicateScanner;
        AllImagesRecords = allImagesRecords;
        ImagesRecords = imagesRecords;
    }

    public void OpenFinder()
    {
        var window = new DuplicateFinderWindow((SqliteDuplicateIndexRepository)_repository, _scanner);
        window.Closed += async (_, _) => await RefreshHighlightsAsync();
        window.Show(_owner);
    }

    public async Task ReviewGroupAsync(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || control.DataContext is not ImageFileRecord image)
            return;

        try
        {
            var result = await _repository.LoadLastCompletedScanAsync();
            var fullPath = Path.GetFullPath(image.FullPath);
            var group = result?.ExactGroups.Concat(result.VisualGroups).FirstOrDefault(candidate =>
                candidate.Files.Any(file =>
                    Path.GetFullPath(file.FullPath).Equals(fullPath, StringComparison.OrdinalIgnoreCase)));
            if (group is null)
            {
                _status.Text =
                    "Duplicate group is no longer present in the last completed scan. Run Find duplicates again.";
                await RefreshHighlightsAsync();
                return;
            }

            await new DuplicateReviewWindow(group, _repository).ShowDialog(_owner);
            await RefreshHighlightsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _status.Text = string.Format(Strings.Status_DuplicateReviewOpenFailed, ex.Message);
        }
    }

    public async Task RefreshHighlightsAsync()
    {
        try
        {
            var result = await _repository.LoadLastCompletedScanAsync();
            var labels = DuplicateHighlightBuilder.Build(result);

            for (var index = 0; index < _allImages.Count; index++)
            {
                var image = _allImages[index];
                labels.TryGetValue(Path.GetFullPath(image.FullPath), out var label);
                if (!string.Equals(image.DuplicateLabel, label, StringComparison.Ordinal))
                    _allImages[index] = image with { DuplicateLabel = label };
            }

            var currentByPath = new Dictionary<string, ImageFileRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var image in _allImages)
                currentByPath[Path.GetFullPath(image.FullPath)] = image;

            for (var index = 0; index < _visibleImages.Count; index++)
            {
                if (currentByPath.TryGetValue(
                        Path.GetFullPath(_visibleImages[index].FullPath),
                        out var updated))
                    _visibleImages[index] = updated;
            }

            if (labels.Count > 0)
                _status.Text =
                    $"Duplicate highlights loaded · {labels.Count:N0} files · based on the last completed scan";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            _status.Text = string.Format(Strings.Status_DuplicateHighlightsFailed, ex.Message);
        }
    }
}
