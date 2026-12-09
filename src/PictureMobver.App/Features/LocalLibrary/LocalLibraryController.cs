using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using PictureMobver.App.Composition;
using PictureMobver.App.Features.Retouch.Views;
using PictureMobver.Application.Catalog;
using PictureMobver.Application.Tags;
using PictureMobver.Core;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Duplicates;
using PictureMobver.Core.Models;
using PictureMobver.Core.Media;
using PictureMobver.Core.Tags;
using PictureMobver.Infrastructure.Duplicates;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Presenter for the local image library: scanning, preview navigation, sorting/undo,
/// retouch launch and duplicate highlighting. Contains no Avalonia window lifecycle code;
/// the window only forwards events and supplies view elements.
/// </summary>
internal sealed class LocalLibraryController : IDisposable
{
    private const int ScanBatchSize = 128;

    private readonly LocalLibraryView _view;
    private readonly Window _owner;
    private readonly Func<string, Task<string?>> _pickFolder;
    private readonly StreamImageCatalog _catalog;
    private readonly IImagePreviewProvider _previewProvider;
    private readonly IFileSortService _sorter;
    private readonly ITagRepository _tagRepository;
    private readonly LocalLibraryDuplicateController _duplicates;
    private readonly LocalLibraryTagController _tags;

    // Master scan result and current filtered view are separate so search never loses files.
    private readonly ObservableCollection<ImageFileRecord> _allImagesRecords = [];
    private readonly ObservableCollection<ImageFileRecord> _imagesRecords = [];
    private readonly List<SortDestination> _destinations = [];
    private readonly List<Button> _destinationButtons = [];
    private readonly Stack<SortOperation> _undo = new(); 

    private SortDestination? _activeDestination;
    private WriteableBitmap? _bitmap;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _localSearchCancellation;
    private string? _source;
    private string? _activeSourceId;
    private int _index;
    private bool _sortInProgress;

    public LocalLibraryController(
        LocalLibraryView view,
        Window owner,
        Func<string, Task<string?>> pickFolder,
        StreamImageCatalog catalog,
        IImagePreviewProvider previewProvider,
        IFileSortService sorter,
        SqliteDuplicateIndexRepository duplicateRepository,
        IDuplicateScanner duplicateScanner,
        IMediaAssetRegistrar mediaAssetRegistrar,
        IMediaLibraryRepository mediaLibraryRepository,
        ITagRepository tagRepository,
        AssignTagsUseCase assignTags,
        RemoveTagsUseCase removeTags,
        SearchTagsUseCase searchTags,
        GetOrCreateTagUseCase getOrCreateTag)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _pickFolder = pickFolder ?? throw new ArgumentNullException(nameof(pickFolder));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _previewProvider = previewProvider ?? throw new ArgumentNullException(nameof(previewProvider));
        _sorter = sorter ?? throw new ArgumentNullException(nameof(sorter));
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));
        _tags = new LocalLibraryTagController(
            _view, mediaLibraryRepository, mediaAssetRegistrar, _tagRepository,
            assignTags, removeTags, searchTags, getOrCreateTag,
            _allImagesRecords, _imagesRecords, ApplyLocalLibrarySearchFilterAsync, LocalSearchCanMatchTags);
        _duplicates = new LocalLibraryDuplicateController(
            _owner, _view.StatusLabel,
            duplicateRepository ?? throw new ArgumentNullException(nameof(duplicateRepository)),
            duplicateScanner ?? throw new ArgumentNullException(nameof(duplicateScanner)),
            _allImagesRecords, _imagesRecords);

        _view.ImageList.ItemsSource = _imagesRecords;
    }

    public ObservableCollection<ImageFileRecord> ImagesRecords => _imagesRecords;

    public void Attach()
    {
        _view.OpenSourceButton.Click += async (_, _) => await ChooseSourceAsync();
        _view.RescanButton.Click += async (_, _) => await ScanAsync();
        _view.SearchBox.TextChanged += async (_, _) => await ApplyLocalLibrarySearchFilterAsync();
        _view.AddDestinationButton.Click += async (_, _) => await AddDestinationAsync();
        _view.PreviousButton.Click += (_, _) => Navigate(-1);
        _view.SkipButton.Click += (_, _) => Navigate(1);
        _view.UndoButton.Click += async (_, _) => await UndoAsync();
        _view.RetouchButton.Click += (_, _) => OpenRetouchWindow();
        _view.RetouchSelectedButton.Click += (_, _) => OpenRetouchWindow();
        _view.DuplicateFinderButton.Click += (_, _) => _duplicates.OpenFinder();
        _tags.Attach();
        _view.ImageList.SelectionChanged += async (_, _) =>
        {
            if (_view.ImageList.SelectedIndex >= 0 && _view.ImageList.SelectedIndex != _index)
            {
                _index = _view.ImageList.SelectedIndex;
                await ShowImageAsync();
            }
        };
        UpdateControls();
    }

    public async void HandleKeyDown(object? sender, KeyEventArgs e)
    {
        // Do not steal navigation/editing keys while the user is typing in a control.
        if (_view.SearchBox.IsKeyboardFocusWithin ||
            _view.ModeComboBox.IsKeyboardFocusWithin ||
            _view.LocalTagInput.IsKeyboardFocusWithin ||
            _view.LocalTagSuggestions.IsKeyboardFocusWithin ||
            _view.IncludeTagInput.IsKeyboardFocusWithin ||
            _view.IncludeTagSuggestions.IsKeyboardFocusWithin ||
            _view.ExcludeTagInput.IsKeyboardFocusWithin ||
            _view.ExcludeTagSuggestions.IsKeyboardFocusWithin)
            return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Z)
        {
            e.Handled = true;
            await UndoAsync();
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                e.Handled = true;
                Navigate(-1);
                break;
            case Key.Right:
                e.Handled = true;
                Navigate(1);
                break;
            case Key.C:
                e.Handled = true;
                if (_activeDestination is not null)
                    await SortCurrentAsync(_activeDestination, SortMode.Copy);
                else
                    _view.StatusLabel.Text = "Choose a destination folder first";
                break;
            case Key.M:
                e.Handled = true;
                if (_activeDestination is not null)
                    await SortCurrentAsync(_activeDestination, SortMode.Move);
                else
                    _view.StatusLabel.Text = "Choose a destination folder first";
                break;
            case Key.Enter:
                if (_activeDestination is not null)
                {
                    e.Handled = true;
                    await SortCurrentAsync(_activeDestination);
                }
                break;
        }
    }

    private async Task ChooseSourceAsync()
    {
        var path = await _pickFolder("Choose source folder");
        if (string.IsNullOrWhiteSpace(path))
            return;
        _source = path;
        _view.SourceLabel.Text = path;
        await ScanAsync();
    }

    private async Task AddDestinationAsync()
    {
        var path = await _pickFolder("Choose destination folder");
        if (string.IsNullOrWhiteSpace(path) ||
            _destinations.Any(destination =>
                string.Equals(destination.DirectoryPath, path, StringComparison.OrdinalIgnoreCase)))
            return;

        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var destination = new SortDestination(string.IsNullOrEmpty(name) ? path : name, path);
        _destinations.Add(destination);
        var button = new Button
        {
            Content = destination.Name,
            MinHeight = 44,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left
        };
        button.Click += async (_, _) =>
        {
            SetActiveDestination(destination);
            await SortCurrentAsync(destination);
        };
        _destinationButtons.Add(button);
        _view.DestinationButtons.Children.Add(button);
        if (_activeDestination is null)
            SetActiveDestination(destination);
        _view.StatusLabel.Text = $"Added {path}";
    }

    private async Task ScanAsync()
    {
        if (_source is null)
            return;

        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _scanCancellation = new CancellationTokenSource();
        var token = _scanCancellation.Token;

        _previewCancellation?.Cancel();
        _localSearchCancellation?.Cancel();
        _allImagesRecords.Clear();
        _imagesRecords.Clear();
        _index = 0;
        ClearPreview();
        _view.QueueLabel.Text = "Scanning…";
        _view.StatusLabel.Text = "Enumerating images…";
        _view.OpenSourceButton.IsEnabled = _view.RescanButton.IsEnabled = false;
        _activeSourceId = $"local-folder:{Path.GetFullPath(_source)}";
        var request = new ImageSourceRequest(_activeSourceId, _source, Recursive: true);
        var pending = new List<ImageFileRecord>(ScanBatchSize);
        var total = 0;

        try
        {
            await Task.Run(async () =>
            {
                await foreach (var asset in _catalog.ExecuteAsync(request, token).ConfigureAwait(false))
                {
                    pending.Add(new ImageFileRecord(
                        asset.LocalPath!, asset.SizeBytes ?? 0, asset.LastModified?.UtcDateTime ?? DateTime.MinValue));
                    if (pending.Count < ScanBatchSize)
                        continue;
                    var batch = pending.ToArray();
                    pending.Clear();
                    total += batch.Length;
                    await Dispatcher.UIThread.InvokeAsync(() => AppendBatch(batch, token));
                }

                if (pending.Count > 0)
                {
                    var batch = pending.ToArray();
                    total += batch.Length;
                    await Dispatcher.UIThread.InvokeAsync(() => AppendBatch(batch, token));
                }
            }, token);

            _view.StatusLabel.Text = $"Scan complete · {total:N0} images";
            _view.QueueLabel.Text = BuildLocalLibraryCountText();
            // The final tag filter runs after enumeration so it includes every file,
            // not only the batches that happened to arrive before the current query.
            await ApplyLocalLibrarySearchFilterAsync();
            await _duplicates.RefreshHighlightsAsync();
        }
        catch (OperationCanceledException)
        {
            _view.StatusLabel.Text = "Scan cancelled";
        }
        catch (Exception ex)
        {
            _view.StatusLabel.Text = $"Scan failed: {ex.Message}";
        }
        finally
        {
            _view.OpenSourceButton.IsEnabled = _view.RescanButton.IsEnabled = true;
            UpdateControls();
        }
    }

    private void AppendBatch(IReadOnlyList<ImageFileRecord> batch, CancellationToken cancellationToken)
    {
        var query = _view.SearchBox.Text?.Trim() ?? string.Empty;
        foreach (var image in batch)
            _allImagesRecords.Add(image);

        if (LocalSearchCanMatchTags())
        {
            _ = HydrateAndAppendBatchAsync(batch, query, cancellationToken);
        }
        else
        {
            var wasEmpty = _imagesRecords.Count == 0;
            foreach (var image in batch)
            {
                if (MatchesLocalLibrarySearch(image, query))
                    _imagesRecords.Add(image);
            }

            if (wasEmpty && _imagesRecords.Count > 0)
            {
                _index = 0;
                _view.ImageList.SelectedIndex = 0;
                _ = ShowImageAsync();
            }
        }

        _view.QueueLabel.Text = BuildLocalLibraryCountText();
    }

    private async Task HydrateAndAppendBatchAsync(
        IReadOnlyList<ImageFileRecord> batch,
        string initialQuery,
        CancellationToken cancellationToken)
    {
        try
        {
            var hydrated = await HydrateLocalTagMetadataAsync(batch, cancellationToken);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                    return;

                var currentPath = GetSelectedVisiblePath();
                var query = _view.SearchBox.Text?.Trim() ?? initialQuery;
                foreach (var image in hydrated)
                {
                    var masterIndex = FindImageRecordIndex(image.FullPath);
                    if (masterIndex < 0)
                        continue;

                    _allImagesRecords[masterIndex] = image;
                    var visibleIndex = FindVisibleImageRecordIndex(image.FullPath);
                    var matches = MatchesLocalLibrarySearch(image, query);
                    if (matches)
                    {
                        if (visibleIndex < 0)
                            _imagesRecords.Add(image);
                        else
                            _imagesRecords[visibleIndex] = image;
                    }
                    else if (visibleIndex >= 0)
                    {
                        _imagesRecords.RemoveAt(visibleIndex);
                    }
                }

                _view.QueueLabel.Text = BuildLocalLibraryCountText();
                RestoreVisibleSelection(currentPath);
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested)
                _view.StatusLabel.Text = $"Could not load tags for new files: {exception.Message}";
        }
    }

    private string? GetSelectedVisiblePath() =>
        _imagesRecords.Count > 0 && _index >= 0 && _index < _imagesRecords.Count
            ? _imagesRecords[_index].FullPath
            : null;

    private void RestoreVisibleSelection(string? preferredPath)
    {
        if (_imagesRecords.Count == 0)
        {
            _index = 0;
            _view.ImageList.SelectedIndex = -1;
            ClearPreview();
            UpdateControls();
            return;
        }

        var nextIndex = preferredPath is null ? -1 : FindVisibleImageRecordIndex(preferredPath);
        if (nextIndex < 0)
            nextIndex = 0;

        var selectionChanged = preferredPath is null ||
            !string.Equals(preferredPath, _imagesRecords[nextIndex].FullPath, StringComparison.OrdinalIgnoreCase);
        _index = nextIndex;
        _view.ImageList.SelectedIndex = nextIndex;
        if (selectionChanged)
            _ = ShowImageAsync();
        UpdateControls();
    }

    private string BuildLocalLibraryCountText()
    {
        var visible = _imagesRecords.Count;
        var total = _allImagesRecords.Count;
        var hasFilters = !string.IsNullOrWhiteSpace(_view.SearchBox.Text) ||
                         _tags.HasFilters;
        return !hasFilters
            ? $"{total:N0} images loaded…"
            : $"{visible:N0} of {total:N0} images · filtered by name and tags";
    }

    private async Task ApplyLocalLibrarySearchFilterAsync()
    {
        _localSearchCancellation?.Cancel();
        _localSearchCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _localSearchCancellation = cancellation;
        var token = cancellation.Token;
        var query = _view.SearchBox.Text?.Trim() ?? string.Empty;
        var snapshot = _allImagesRecords.ToArray();

        try
        {
            await Task.Delay(140, token);

            // Hydrate tags for every indexed file in one SQLite batch when the query
            // can match tags. Files without a Media Library location are not hashed or
            // registered here; they simply have no persisted tags to match yet.
            if (LocalSearchCanMatchTags())
                snapshot = (await HydrateLocalTagMetadataAsync(snapshot, token)).ToArray();

            var results = await Task.Run(
                () => snapshot.Where(image => MatchesLocalLibrarySearch(image, query)).ToArray(),
                token);
            if (token.IsCancellationRequested)
                return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested)
                    return;
                if (_allImagesRecords.Count != snapshot.Length)
                {
                    _ = ApplyLocalLibrarySearchFilterAsync();
                    return;
                }

                // Preserve hydrated tag metadata in the master collection. It is reused
                // by subsequent searches without another SQLite lookup when filenames
                // are filtered, and is shared by the list row and selected-item editor.
                for (var index = 0; index < snapshot.Length; index++)
                    _allImagesRecords[index] = snapshot[index];

                var currentPath = _imagesRecords.Count > 0 &&
                                  _index >= 0 && _index < _imagesRecords.Count
                    ? _imagesRecords[_index].FullPath
                    : null;
                _imagesRecords.Clear();
                foreach (var image in results)
                    _imagesRecords.Add(image);

                _view.QueueLabel.Text = BuildLocalLibraryCountText();
                if (_imagesRecords.Count == 0)
                {
                    _index = 0;
                    _view.ImageList.SelectedIndex = -1;
                    ClearPreview();
                    _view.StatusLabel.Text = string.IsNullOrWhiteSpace(query)
                        ? "No images loaded"
                        : "No files match the current search";
                    return;
                }

                var nextIndex = currentPath is null
                    ? -1
                    : FindVisibleImageRecordIndex(currentPath);
                if (nextIndex < 0)
                    nextIndex = 0;

                var selectionChanged = currentPath is null ||
                    !string.Equals(
                        currentPath,
                        _imagesRecords[nextIndex].FullPath,
                        StringComparison.OrdinalIgnoreCase);
                _index = nextIndex;
                _view.ImageList.SelectedIndex = nextIndex;
                if (selectionChanged)
                    _ = ShowImageAsync();

                _view.StatusLabel.Text = string.IsNullOrWhiteSpace(query)
                    ? $"{_imagesRecords.Count:N0} images"
                    : $"Showing {_imagesRecords.Count:N0} of {_allImagesRecords.Count:N0} files";
                UpdateControls();
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_localSearchCancellation, cancellation))
                _localSearchCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task<IReadOnlyList<ImageFileRecord>> HydrateLocalTagMetadataAsync(
        IReadOnlyList<ImageFileRecord> images,
        CancellationToken cancellationToken)
    {
        var unhydrated = images.Where(image => !image.TagMetadataLoaded).ToArray();
        if (unhydrated.Length == 0)
            return images;

        var tagAssignments = await _tagRepository.GetAssignmentsByLocationPathsAsync(
            unhydrated.Select(image => image.FullPath).ToArray(),
            cancellationToken);

        var hydratedByPath = new Dictionary<string, ImageFileRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var image in unhydrated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!tagAssignments.TryGetValue(image.FullPath, out var assignments))
            {
                hydratedByPath[image.FullPath] = image with
                {
                    LocalTags = [],
                    ProviderTags = [],
                    TagMetadataLoaded = true
                };
                continue;
            }

            var localTags = assignments
                .Where(assignment => assignment.Origin == TagOrigin.Local)
                .Select(assignment => assignment.OriginalTag)
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var providerTags = assignments
                .Where(assignment => assignment.Origin == TagOrigin.Provider)
                .Select(assignment =>
                {
                    var tag = assignment.OriginalTag;
                    return string.IsNullOrWhiteSpace(assignment.SourceId)
                        ? tag
                        : string.IsNullOrWhiteSpace(tag) ? null : $"{assignment.SourceId}: {tag}";
                })
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            hydratedByPath[image.FullPath] = image with
            {
                LocalTags = localTags,
                ProviderTags = providerTags,
                TagMetadataLoaded = true
            };
        }

        return images.Select(image =>
            hydratedByPath.TryGetValue(image.FullPath, out var updated) ? updated : image).ToArray();
    }

    private bool LocalSearchCanMatchTags() =>
        LocalLibrarySearch.RequiresTagMetadata(
            _view.SearchBox.Text?.Trim() ?? string.Empty,
            _tags.HasFilters);

    private bool MatchesLocalLibrarySearch(ImageFileRecord image, string query) =>
        LocalLibrarySearch.Matches(
            image,
            query,
            _tags.IncludedFilters,
            _tags.ExcludedFilters);

    private int FindVisibleImageRecordIndex(string fullPath)
    {
        for (var index = 0; index < _imagesRecords.Count; index++)
        {
            if (string.Equals(_imagesRecords[index].FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return -1;
    }

    private async Task SortCurrentAsync(SortDestination destination, SortMode? modeOverride = null)
    {
        if (_imagesRecords.Count == 0 || _index < 0 || _index >= _imagesRecords.Count)
            return;
        if (_sortInProgress)
            return;

        var item = _imagesRecords[_index];
        _sortInProgress = true;
        UpdateControls();
        try
        {
            var mode = modeOverride ?? (_view.ModeComboBox.SelectedIndex == 1 ? SortMode.Copy : SortMode.Move);
            var operation = await Task.Run(() => _sorter.Sort(item.FullPath, destination.DirectoryPath, mode));
            _undo.Push(operation);
            _previewCancellation?.Cancel();
            if (mode == SortMode.Move)
            {
                _imagesRecords.RemoveAt(_index);
                var allIndex = FindImageRecordIndex(item.FullPath);
                if (allIndex >= 0)
                    _allImagesRecords.RemoveAt(allIndex);
                _index = Math.Min(_index, Math.Max(0, _imagesRecords.Count - 1));
            }
            else
            {
                _index = Math.Min(_index + 1, _imagesRecords.Count - 1);
            }

            _view.QueueLabel.Text = BuildLocalLibraryCountText();
            if (_imagesRecords.Count == 0)
                ClearPreview();
            else
            {
                _view.ImageList.SelectedIndex = _index;
                _ = ShowImageAsync();
            }
            _view.StatusLabel.Text = $"{mode}: {item.FileName} → {destination.Name}";
        }
        catch (Exception ex)
        {
            _view.StatusLabel.Text = $"Sort failed: {ex.Message}";
        }
        finally
        {
            _sortInProgress = false;
            UpdateControls();
        }
    }

    private void SetActiveDestination(SortDestination destination)
    {
        _activeDestination = destination;
        for (var i = 0; i < _destinations.Count && i < _destinationButtons.Count; i++)
        {
            var isActive = ReferenceEquals(_destinations[i], destination);
            _destinationButtons[i].Content = isActive ? $"✓ {_destinations[i].Name}" : _destinations[i].Name;
        }
        _view.StatusLabel.Text = $"Active destination: {destination.Name}";
    }

    private void Navigate(int delta)
    {
        if (_imagesRecords.Count == 0)
            return;
        _index = Math.Clamp(_index + delta, 0, _imagesRecords.Count - 1);
        _view.ImageList.SelectedIndex = _index;
        _ = ShowImageAsync();
    }

    private async Task UndoAsync()
    {
        if (!_undo.TryPeek(out var operation) || _sortInProgress)
            return;

        _sortInProgress = true;
        UpdateControls();
        try
        {
            await Task.Run(() => _sorter.Undo(operation));
            _undo.Pop();
            if (operation.Mode == SortMode.Move)
            {
                var info = new FileInfo(operation.SourcePath);
                var restored = new ImageFileRecord(operation.SourcePath, info.Length, info.LastWriteTimeUtc);
                _allImagesRecords.Add(restored);
                await ApplyLocalLibrarySearchFilterAsync();
            }
            _index = Math.Clamp(_index, 0, Math.Max(0, _imagesRecords.Count - 1));
            _view.ImageList.SelectedIndex = _index;
            _ = ShowImageAsync();
            _view.StatusLabel.Text = "Last operation undone";
        }
        catch (Exception ex)
        {
            _view.StatusLabel.Text = $"Undo failed: {ex.Message}";
        }
        finally
        {
            _sortInProgress = false;
            UpdateControls();
        }
    }

    private async Task ShowImageAsync()
    {
        if (_imagesRecords.Count == 0 || _index < 0 || _index >= _imagesRecords.Count)
        {
            ClearPreview();
            return;
        }

        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = new CancellationTokenSource();
        var token = _previewCancellation.Token;
        var item = _imagesRecords[_index];
        _view.FileInfoLabel.Text = $"{item.FileName} · {item.SizeBytes / 1024d:N0} KB";
        _view.StatusLabel.Text = $"{_index + 1:N0} / {_imagesRecords.Count:N0}";
        _ = _tags.LoadForImageAsync(item);

        try
        {
            var asset = CreateAsset(item);
            var preview = await _previewProvider.LoadAsync(asset, 2560, 1600, token);
            if (token.IsCancellationRequested)
                return;
            var bitmap = CreateBitmap(preview, item.FileName);
            _bitmap?.Dispose();
            _bitmap = bitmap;
            _view.PreviewImage.Source = bitmap;
            _ = PrefetchAdjacentAsync(_index + 1, token);
            _ = PrefetchAdjacentAsync(_index - 1, token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // A synchronous Skia decode can fail after navigation has already cancelled
            // this request. A stale request must not clear the newer selection's preview.
            if (token.IsCancellationRequested)
                return;

            ClearPreview();
            Trace.WriteLine($"[LocalBrowser.Preview] FAILED file={item.FullPath}: {ex}");
            _view.StatusLabel.Text = $"Preview failed: {ex.Message}";
        }
        UpdateControls();
    }

    private async Task PrefetchAdjacentAsync(int index, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= _imagesRecords.Count)
            return;

        try
        {
            await _previewProvider.LoadAsync(CreateAsset(_imagesRecords[index]), 2560, 1600, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (InvalidDataException)
        {
        }
    }













    private int FindImageRecordIndex(string fullPath)
    {
        for (var index = 0; index < _allImagesRecords.Count; index++)
        {
            if (string.Equals(_allImagesRecords[index].FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return -1;
    }


    private ImageAsset CreateAsset(ImageFileRecord item) =>
        new(item.FullPath, _activeSourceId ?? "local-folder:unknown", item.FileName,
            GetContentType(Path.GetExtension(item.FullPath)), item.SizeBytes, item.LastModifiedUtc,
            LocalPath: item.FullPath);

    private static WriteableBitmap CreateBitmap(ImagePreview preview, string sourceName)
    {
        long transparent = 0, translucent = 0, opaque = 0, invalidPremul = 0;
        byte minAlpha = 255, maxAlpha = 0;

        for (var y = 0; y < preview.Height; y++)
        {
            var row = checked(y * preview.RowBytes);
            for (var x = 0; x < preview.Width; x++)
            {
                var offset = row + x * 4;
                var b = preview.Pixels[offset];
                var g = preview.Pixels[offset + 1];
                var r = preview.Pixels[offset + 2];
                var a = preview.Pixels[offset + 3];

                if (a == 0) transparent++;
                else if (a == 255) opaque++;
                else translucent++;

                minAlpha = Math.Min(minAlpha, a);
                maxAlpha = Math.Max(maxAlpha, a);
                if (b > a || g > a || r > a) invalidPremul++;
            }
        }

        Trace.WriteLine(
            $"[LocalBrowser.Preview] SKIA_BUFFER file='{sourceName}' size={preview.Width}x{preview.Height} " +
            $"format=BGRA8888 alpha=Premul rowBytes={preview.RowBytes} length={preview.Pixels.Length}; " +
            $"alpha0={transparent} alpha1-254={translucent} alpha255={opaque} " +
            $"alphaRange={minAlpha}..{maxAlpha} premulViolations={invalidPremul}");

        var bitmap = new WriteableBitmap(
            new PixelSize(preview.Width, preview.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        try
        {
            using var target = bitmap.Lock();
            var copyLength = checked(preview.Width * 4);
            for (var y = 0; y < preview.Height; y++)
            {
                Marshal.Copy(
                    preview.Pixels,
                    checked(y * preview.RowBytes),
                    IntPtr.Add(target.Address, checked(y * target.RowBytes)),
                    copyLength);
            }

            var copied = new byte[checked(target.RowBytes * preview.Height)];
            for (var y = 0; y < preview.Height; y++)
            {
                Marshal.Copy(
                    IntPtr.Add(target.Address, checked(y * target.RowBytes)),
                    copied,
                    checked(y * target.RowBytes),
                    target.RowBytes);
            }

            long copiedTransparent = 0, copiedTranslucent = 0, copiedOpaque = 0;
            for (var y = 0; y < preview.Height; y++)
            {
                var row = y * target.RowBytes;
                for (var x = 0; x < preview.Width; x++)
                {
                    var alpha = copied[row + x * 4 + 3];
                    if (alpha == 0) copiedTransparent++;
                    else if (alpha == 255) copiedOpaque++;
                    else copiedTranslucent++;
                }
            }

            Trace.WriteLine(
                $"[LocalBrowser.Preview] AVALONIA_BITMAP file='{sourceName}' size={preview.Width}x{preview.Height} " +
                $"format={bitmap.Format} alpha={bitmap.AlphaFormat} rowBytes={target.RowBytes}; " +
                $"alpha0={copiedTransparent} alpha1-254={copiedTranslucent} alpha255={copiedOpaque}");

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static string GetContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "application/octet-stream"
    };

    private void ClearPreview()
    {
        // Also invalidate an in-flight load when the list becomes empty (for example,
        // after applying a filter). Otherwise it can repopulate a cleared preview.
        _previewCancellation?.Cancel();
        _tags.ClearSelection();
        _view.PreviewImage.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        _view.FileInfoLabel.Text = "";
        UpdateControls();
    }

    private void UpdateControls()
    {
        _view.PreviousButton.IsEnabled = _imagesRecords.Count > 0 && _index > 0;
        _view.SkipButton.IsEnabled = _imagesRecords.Count > 0 && _index < _imagesRecords.Count - 1;
        _view.UndoButton.IsEnabled = _undo.Count > 0 && !_sortInProgress;
        _view.RetouchButton.IsEnabled = _imagesRecords.Count > 0 && !_sortInProgress;
        _view.RetouchSelectedButton.IsEnabled = _imagesRecords.Count > 0 && !_sortInProgress;
        _view.DestinationButtons.IsEnabled = !_sortInProgress;
        _view.ImageList.IsEnabled = !_sortInProgress;
        _view.PreviousButton.IsEnabled &= !_sortInProgress;
        _view.SkipButton.IsEnabled &= !_sortInProgress;
    }

    private void OpenRetouchWindow()
    {
        var selectedImage = _view.ImageList.SelectedItem as ImageFileRecord;
        if (selectedImage is null && _index >= 0 && _index < _imagesRecords.Count)
            selectedImage = _imagesRecords[_index];

        if (selectedImage is null)
        {
            _view.StatusLabel.Text = "Select an image in the local image library before opening Retouch";
            return;
        }

        try
        {
            var imagePath = selectedImage.FullPath;
            new RetouchWindow(imagePath).Show(_owner);
            _view.StatusLabel.Text = $"Retouch opened · {Path.GetFileName(imagePath)}";
        }
        catch (Exception ex)
        {
            _view.StatusLabel.Text = $"Could not open Retouch: {ex.Message}";
        }
    }

    internal Task ReviewDuplicateGroupAsync(
        object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        _duplicates.ReviewGroupAsync(sender, e);

    public void Dispose()
    {
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _localSearchCancellation?.Cancel();
        _localSearchCancellation?.Dispose();
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _tags.Dispose();
        _bitmap?.Dispose();
    }
}
