using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using PictureMobver.App.Composition;
using PictureMobver.App.Features.Duplicates;
using PictureMobver.App.Features.Gallery;
using PictureMobver.App.Features.Retouch.Views;
using PictureMobver.Application.Catalog;
using PictureMobver.Core;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Duplicates;
using PictureMobver.Core.Models;
using PictureMobver.Core.Media;
using PictureMobver.Core.Tags;
using PictureMobver.Infrastructure.Duplicates;
using PictureMobver.Infrastructure.Media;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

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
    private readonly SqliteDuplicateIndexRepository _duplicateRepository;
    private readonly IDuplicateScanner _duplicateScanner;
    private readonly MediaAssetRegistrar _mediaAssetRegistrar;
    private readonly IMediaLibraryRepository _mediaLibraryRepository;
    private readonly ITagRepository _tagRepository;

    // Master scan result and current filtered view are separate so search never loses files.
    private readonly ObservableCollection<ImageFileRecord> _allImagesRecords = [];
    private readonly ObservableCollection<ImageFileRecord> _imagesRecords = [];
    private readonly List<SortDestination> _destinations = [];
    private readonly List<Button> _destinationButtons = [];
    private readonly Stack<SortOperation> _undo = new(); 
    private readonly List<string> _includedTagFilters = [];
    private readonly List<string> _excludedTagFilters = [];

    private SortDestination? _activeDestination;
    private WriteableBitmap? _bitmap;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _localSearchCancellation;
    private CancellationTokenSource? _tagEditorCancellation;
    private CancellationTokenSource? _tagSuggestionsCancellation;
    private CancellationTokenSource? _includeTagSuggestionsCancellation;
    private CancellationTokenSource? _excludeTagSuggestionsCancellation;
    private Guid? _selectedTagAssetId;
    private string? _selectedTagPath;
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
        MediaAssetRegistrar mediaAssetRegistrar,
        IMediaLibraryRepository mediaLibraryRepository,
        ITagRepository tagRepository)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _pickFolder = pickFolder ?? throw new ArgumentNullException(nameof(pickFolder));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _previewProvider = previewProvider ?? throw new ArgumentNullException(nameof(previewProvider));
        _sorter = sorter ?? throw new ArgumentNullException(nameof(sorter));
        _duplicateRepository = duplicateRepository ?? throw new ArgumentNullException(nameof(duplicateRepository));
        _duplicateScanner = duplicateScanner ?? throw new ArgumentNullException(nameof(duplicateScanner));
        _mediaAssetRegistrar = mediaAssetRegistrar ?? throw new ArgumentNullException(nameof(mediaAssetRegistrar));
        _mediaLibraryRepository = mediaLibraryRepository ?? throw new ArgumentNullException(nameof(mediaLibraryRepository));
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));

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
        _view.DuplicateFinderButton.Click += (_, _) => OpenDuplicateFinderWindow();
        SetLocalTagEditorEnabled(false);
        _view.LocalTagInput.TextChanged += async (_, _) => await RefreshLocalTagSuggestionsAsync();
        _view.AddLocalTagButton.Click += async (_, _) => await AddLocalTagAsync(_view.LocalTagInput.Text);
        _view.LocalTagInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await AddLocalTagAsync(_view.LocalTagInput.Text);
            }
        };
        _view.LocalTagSuggestions.PointerReleased += async (_, e) =>
        {
            if (e.GetCurrentPoint(_view.LocalTagSuggestions).Properties.PointerUpdateKind ==
                    PointerUpdateKind.LeftButtonReleased &&
                _view.LocalTagSuggestions.SelectedItem is string tag)
                await AddLocalTagAsync(tag);
        };
        _view.LocalTagSuggestions.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _view.LocalTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                await AddLocalTagAsync(tag);
                _view.LocalTagInput.Focus();
            }
        };
        _view.AddIncludeTagButton.Click += async (_, _) =>
            await AddTagFilterAsync(_view.IncludeTagInput.Text, include: true);
        _view.IncludeTagInput.TextChanged += async (_, _) =>
            await RefreshTagFilterSuggestionsAsync(include: true);
        _view.IncludeTagInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await AddTagFilterAsync(_view.IncludeTagInput.Text, include: true);
            }
        };
        _view.IncludeTagSuggestions.PointerReleased += async (_, e) =>
        {
            if (e.GetCurrentPoint(_view.IncludeTagSuggestions).Properties.PointerUpdateKind ==
                    PointerUpdateKind.LeftButtonReleased &&
                _view.IncludeTagSuggestions.SelectedItem is string tag)
                await AddTagFilterAsync(tag, include: true);
        };
        _view.IncludeTagSuggestions.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _view.IncludeTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                await AddTagFilterAsync(tag, include: true);
                _view.IncludeTagInput.Focus();
            }
        };

        _view.AddExcludeTagButton.Click += async (_, _) =>
            await AddTagFilterAsync(_view.ExcludeTagInput.Text, include: false);
        _view.ExcludeTagInput.TextChanged += async (_, _) =>
            await RefreshTagFilterSuggestionsAsync(include: false);
        _view.ExcludeTagInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await AddTagFilterAsync(_view.ExcludeTagInput.Text, include: false);
            }
        };
        _view.ExcludeTagSuggestions.PointerReleased += async (_, e) =>
        {
            if (e.GetCurrentPoint(_view.ExcludeTagSuggestions).Properties.PointerUpdateKind ==
                    PointerUpdateKind.LeftButtonReleased &&
                _view.ExcludeTagSuggestions.SelectedItem is string tag)
                await AddTagFilterAsync(tag, include: false);
        };
        _view.ExcludeTagSuggestions.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _view.ExcludeTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                await AddTagFilterAsync(tag, include: false);
                _view.ExcludeTagInput.Focus();
            }
        };
        _view.AddIncludeTagButton.IsEnabled = true;
        _view.AddExcludeTagButton.IsEnabled = true;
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
            await RefreshDuplicateHighlightsAsync();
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
                         _includedTagFilters.Count > 0 ||
                         _excludedTagFilters.Count > 0;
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

    private bool LocalSearchCanMatchTags()
    {
        if (_includedTagFilters.Count > 0 || _excludedTagFilters.Count > 0)
            return true;

        var query = _view.SearchBox.Text?.Trim() ?? string.Empty;
        if (query.Length < 2)
            return false;

        var terms = Regex.Matches(query, "\"(?:\\\\.|[^\"\\\\])*\"|\\S+")
            .Select(match => match.Value.Trim('"'))
            .Where(term => term.Length > 0)
            .Select(term => term.Length > 1 && term[0] == '-' ? term[1..] : term);

        return terms.Any(term =>
            !term.StartsWith("name:", StringComparison.OrdinalIgnoreCase) &&
            !term.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) &&
            !term.StartsWith("re:", StringComparison.OrdinalIgnoreCase));
    }

    private bool MatchesLocalLibrarySearch(ImageFileRecord image, string query)
    {
        if (!LocalMediaTagFilter.Matches(
                image.LocalTags,
                image.ProviderTags,
                _includedTagFilters,
                _excludedTagFilters))
            return false;

        if (string.IsNullOrWhiteSpace(query))
            return true;

        var terms = Regex.Matches(query, "\"(?:\\\\.|[^\"\\\\])*\"|\\S+")
            .Select(match => match.Value.Trim('"'))
            .Where(term => term.Length > 0)
            .ToArray();
        foreach (var rawTerm in terms)
        {
            var negative = rawTerm.Length > 1 && rawTerm[0] == '-';
            var term = negative ? rawTerm[1..] : rawTerm;
            var matches = MatchesLocalLibraryTerm(image, term);
            if (negative ? matches : !matches)
                return false;
        }

        return true;
    }

    private static bool MatchesLocalLibraryTerm(ImageFileRecord image, string term)
    {
        if (term.StartsWith("re:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return Regex.IsMatch(
                    image.FileName,
                    term[3..],
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException) { return false; }
            catch (RegexMatchTimeoutException) { return false; }
        }

        if (term.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
        {
            var extension = term[4..].TrimStart('.', '*');
            return extension.Length > 0 &&
                   Path.GetExtension(image.FullPath).Equals("." + extension, StringComparison.OrdinalIgnoreCase);
        }

        if (term.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            return image.FileName.Contains(term[5..], StringComparison.OrdinalIgnoreCase);

        if (term.StartsWith("local:", StringComparison.OrdinalIgnoreCase))
            return image.LocalTags.Any(tag => tag.Contains(term[6..], StringComparison.OrdinalIgnoreCase));

        if (term.StartsWith("source:", StringComparison.OrdinalIgnoreCase))
            return image.ProviderTags.Any(tag => tag.Contains(term[7..], StringComparison.OrdinalIgnoreCase));

        if (term.StartsWith("tag:", StringComparison.OrdinalIgnoreCase))
        {
            var tag = term[4..];
            return image.LocalTags.Any(value => value.Contains(tag, StringComparison.OrdinalIgnoreCase)) ||
                   image.ProviderTags.Any(value => value.Contains(tag, StringComparison.OrdinalIgnoreCase));
        }

        var extensionTerm = term.TrimStart('.');
        return image.FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
               (extensionTerm.Length > 0 &&
                Path.GetExtension(image.FullPath).Contains(extensionTerm, StringComparison.OrdinalIgnoreCase)) ||
               image.LocalTags.Any(tag => tag.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
               image.ProviderTags.Any(tag => tag.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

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
        _ = LoadLocalTagsForImageAsync(item);

        try
        {
            var asset = CreateAsset(item);
            var preview = await _previewProvider.LoadAsync(asset, 2560, 1600, token);
            if (token.IsCancellationRequested)
                return;
            var bitmap = CreateBitmap(preview);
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
            ClearPreview();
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

    private async Task LoadLocalTagsForImageAsync(ImageFileRecord item)
    {
        _tagEditorCancellation?.Cancel();
        _tagEditorCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _tagEditorCancellation = cancellation;
        var token = cancellation.Token;

        _selectedTagAssetId = null;
        _selectedTagPath = item.FullPath;
        _view.ProviderTagsPanel.Children.Clear();
        _view.LocalTagsPanel.Children.Clear();
        SetLocalTagEditorEnabled(false);
        _view.LocalTagsPanel.Children.Add(new TextBlock
        {
            Text = "Loading local tags…",
            FontSize = 9,
            Foreground = new SolidColorBrush(Color.Parse("#AAB0BC"))
        });

        try
        {
            var fileInfo = new FileInfo(item.FullPath);
            if (!fileInfo.Exists)
                throw new FileNotFoundException("The selected local image no longer exists.", item.FullPath);

            var location = await _mediaLibraryRepository.FindLocationByPathAsync(item.FullPath, token);
            var locationIsCurrent = location is { IsAvailable: true } &&
                location.FileSize == fileInfo.Length &&
                location.LastWriteTimeUtc.ToUniversalTime().Ticks == fileInfo.LastWriteTimeUtc.Ticks;
            var assetId = locationIsCurrent ? location!.AssetId : (Guid?)null;
            if (!assetId.HasValue)
            {
                // Index the file currently at this path. An overwritten file gets its
                // own content identity rather than inheriting stale tags.
                var asset = await _mediaAssetRegistrar.RegisterFileAsync(item.FullPath, token);
                assetId = asset.Id;
            }

            if (token.IsCancellationRequested ||
                !string.Equals(_selectedTagPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
                return;

            _selectedTagAssetId = assetId.Value;
            await RefreshLocalTagsForImageAsync(item, assetId.Value, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (token.IsCancellationRequested)
                return;
            _view.LocalTagsPanel.Children.Clear();
            _view.LocalTagsPanel.Children.Add(new TextBlock
            {
                Text = $"Could not load local tags: {exception.Message}",
                FontSize = 9,
                Foreground = new SolidColorBrush(Color.Parse("#F0A35A")),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            });
        }
    }

    private async Task RefreshLocalTagsForImageAsync(
        ImageFileRecord item,
        Guid assetId,
        CancellationToken cancellationToken = default)
    {
        var assignments = await _tagRepository.GetAssetTagsAsync(
            assetId, cancellationToken);
        var providerAssignments = assignments
            .Where(assignment => assignment.Origin == TagOrigin.Provider)
            .ToArray();
        var providerNames = new List<string>(providerAssignments.Length);
        foreach (var assignment in providerAssignments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var providerTag = assignment.OriginalTag;
            if (string.IsNullOrWhiteSpace(providerTag))
            {
                var tag = await _tagRepository.GetByIdAsync(assignment.TagId, cancellationToken);
                providerTag = tag?.FullName;
            }

            if (!string.IsNullOrWhiteSpace(providerTag))
            {
                var label = string.IsNullOrWhiteSpace(assignment.SourceId)
                    ? providerTag
                    : $"{assignment.SourceId}: {providerTag}";
                if (!providerNames.Contains(label, StringComparer.OrdinalIgnoreCase))
                    providerNames.Add(label);
            }
        }

        var localAssignments = assignments
            .Where(assignment => assignment.Origin == TagOrigin.Local)
            .ToArray();

        var names = new List<string>(localAssignments.Length);
        var renderItems = new List<(Guid Id, string Name)>(localAssignments.Length);
        foreach (var assignment in localAssignments)
        {
            var name = assignment.OriginalTag;
            if (string.IsNullOrWhiteSpace(name))
            {
                var tag = await _tagRepository.GetByIdAsync(assignment.TagId, cancellationToken);
                name = tag?.FullName ?? assignment.TagId.ToString("N");
            }
            names.Add(name);
            renderItems.Add((assignment.TagId, name));
        }

        if (cancellationToken.IsCancellationRequested ||
            !string.Equals(_selectedTagPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
            return;

        var recordIndex = FindImageRecordIndex(item.FullPath);
        if (recordIndex >= 0)
            _allImagesRecords[recordIndex] = _allImagesRecords[recordIndex] with
            {
                LocalTags = names,
                ProviderTags = providerNames,
                TagMetadataLoaded = true
            };
        var visibleRecordIndex = FindVisibleImageRecordIndex(item.FullPath);
        if (visibleRecordIndex >= 0 && recordIndex >= 0)
            _imagesRecords[visibleRecordIndex] = _allImagesRecords[recordIndex];

        RenderProviderTags(providerNames);
        _view.LocalTagsPanel.Children.Clear();
        if (renderItems.Count == 0)
        {
            _view.LocalTagsPanel.Children.Add(new TextBlock
            {
                Text = "No local tags yet.",
                FontSize = 9,
                Foreground = new SolidColorBrush(Color.Parse("#AAB0BC"))
            });
        }
        else
        {
            foreach (var tag in renderItems)
            {
                var chip = new Button
                {
                    Content = $"{tag.Name}  ×",
                    Padding = new Thickness(7, 3),
                    Margin = new Thickness(2),
                    MinHeight = 24,
                    FontSize = 9,
                    Background = new SolidColorBrush(Color.Parse("#244A38")),
                    Foreground = new SolidColorBrush(Color.Parse("#A7E3BC")),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(5)
                };
                ToolTip.SetTip(chip, $"Remove local tag '{tag.Name}'");
                chip.Click += async (_, _) => await RemoveLocalTagAsync(item, assetId, tag.Id);
                _view.LocalTagsPanel.Children.Add(chip);
            }
        }

        SetLocalTagEditorEnabled(true);
        if (LocalSearchCanMatchTags())
            await ApplyLocalLibrarySearchFilterAsync();
    }

    private void RenderProviderTags(IReadOnlyList<string> providerTags)
    {
        _view.ProviderTagsPanel.Children.Clear();
        if (providerTags.Count == 0)
        {
            _view.ProviderTagsPanel.Children.Add(new TextBlock
            {
                Text = "No imported source tags.",
                FontSize = 9,
                Foreground = new SolidColorBrush(Color.Parse("#AAB0BC"))
            });
            return;
        }

        foreach (var tag in providerTags)
        {
            var chip = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#28394D")),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 3),
                Margin = new Thickness(2),
                Child = new TextBlock
                {
                    Text = tag,
                    FontSize = 9,
                    Foreground = new SolidColorBrush(Color.Parse("#B7D4F5"))
                }
            };
            ToolTip.SetTip(chip, "Imported from a gallery source · read-only");
            _view.ProviderTagsPanel.Children.Add(chip);
        }
    }

    private async Task AddLocalTagAsync(string? rawTag)
    {
        if (!_selectedTagAssetId.HasValue || _selectedTagPath is null)
        {
            _view.StatusLabel.Text = "Select an image to edit its local tags";
            return;
        }

        var (tagNamespace, name) = SplitLocalTag(rawTag);
        if (name.Length == 0)
            return;

        var path = _selectedTagPath;
        var assetId = _selectedTagAssetId.Value;
        var item = _imagesRecords.FirstOrDefault(image =>
            string.Equals(image.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            return;

        try
        {
            var tag = await _tagRepository.GetOrCreateAsync(tagNamespace, name);
            await _tagRepository.AssignAsync(
            [
                new MediaTagAssignment(
                    assetId,
                    tag.Id,
                    TagOrigin.Local,
                    null,
                    tag.FullName,
                    null,
                    DateTimeOffset.UtcNow)
            ]);
            _view.LocalTagInput.Text = string.Empty;
            _view.LocalTagSuggestions.IsVisible = false;
            await RefreshLocalTagsForImageAsync(item, assetId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.StatusLabel.Text = $"Could not assign local tag: {exception.Message}";
        }
    }

    private async Task RemoveLocalTagAsync(ImageFileRecord item, Guid assetId, Guid tagId)
    {
        try
        {
            await _tagRepository.RemoveAsync(assetId, tagId, TagOrigin.Local);
            await RefreshLocalTagsForImageAsync(item, assetId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.StatusLabel.Text = $"Could not remove local tag: {exception.Message}";
        }
    }

    private async Task RefreshLocalTagSuggestionsAsync()
    {
        _tagSuggestionsCancellation?.Cancel();
        _tagSuggestionsCancellation?.Dispose();
        var prefix = _view.LocalTagInput.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2 || !_selectedTagAssetId.HasValue)
        {
            _view.LocalTagSuggestions.IsVisible = false;
            _view.LocalTagSuggestions.ItemsSource = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        _tagSuggestionsCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(250, token);
            var tags = await _tagRepository.SearchAsync(prefix, 30, token);
            if (token.IsCancellationRequested ||
                !string.Equals(_view.LocalTagInput.Text?.Trim(), prefix, StringComparison.Ordinal))
                return;

            _view.LocalTagSuggestions.ItemsSource = tags.Select(tag => tag.FullName).ToArray();
            _view.LocalTagSuggestions.IsVisible = tags.Count > 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested)
                _view.LocalTagSuggestions.IsVisible = false;
        }
        finally
        {
            if (ReferenceEquals(_tagSuggestionsCancellation, cancellation))
                _tagSuggestionsCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task AddTagFilterAsync(string? rawTag, bool include)
    {
        var (tagNamespace, name) = SplitLocalTag(rawTag);
        if (name.Length == 0)
            return;

        try
        {
            var tag = await _tagRepository.GetOrCreateAsync(tagNamespace, name);
            var target = include ? _includedTagFilters : _excludedTagFilters;
            var opposite = include ? _excludedTagFilters : _includedTagFilters;
            if (!target.Contains(tag.FullName, StringComparer.OrdinalIgnoreCase))
                target.Add(tag.FullName);
            opposite.RemoveAll(value =>
                string.Equals(value, tag.FullName, StringComparison.OrdinalIgnoreCase));

            var input = include ? _view.IncludeTagInput : _view.ExcludeTagInput;
            var suggestions = include ? _view.IncludeTagSuggestions : _view.ExcludeTagSuggestions;
            input.Text = string.Empty;
            suggestions.ItemsSource = null;
            suggestions.IsVisible = false;
            RenderTagFilterChips();
            await ApplyLocalLibrarySearchFilterAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.StatusLabel.Text = $"Could not add tag filter: {exception.Message}";
        }
    }

    private void RemoveTagFilter(string tag, bool include)
    {
        var target = include ? _includedTagFilters : _excludedTagFilters;
        target.RemoveAll(value => string.Equals(value, tag, StringComparison.OrdinalIgnoreCase));
        RenderTagFilterChips();
        _ = ApplyLocalLibrarySearchFilterAsync();
    }

    private void RenderTagFilterChips()
    {
        _view.IncludedTagChips.Children.Clear();
        _view.ExcludedTagChips.Children.Clear();
        RenderTagFilterChipList(_includedTagFilters, include: true);
        RenderTagFilterChipList(_excludedTagFilters, include: false);
    }

    private void RenderTagFilterChipList(IReadOnlyList<string> tags, bool include)
    {
        var panel = include ? _view.IncludedTagChips : _view.ExcludedTagChips;
        foreach (var tag in tags)
        {
            var chip = new Button
            {
                Content = $"{tag}  ×",
                Padding = new Thickness(6, 2),
                Margin = new Thickness(2),
                MinHeight = 22,
                FontSize = 9,
                Background = new SolidColorBrush(Color.Parse(include ? "#244A38" : "#4A292B")),
                Foreground = new SolidColorBrush(Color.Parse(include ? "#A7E3BC" : "#F0B0B2")),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5)
            };
            ToolTip.SetTip(chip, include
                ? $"Require tag '{tag}' on every result"
                : $"Exclude every result with tag '{tag}'");
            chip.Click += (_, _) => RemoveTagFilter(tag, include);
            panel.Children.Add(chip);
        }
    }

    private async Task RefreshTagFilterSuggestionsAsync(bool include)
    {
        var input = include ? _view.IncludeTagInput : _view.ExcludeTagInput;
        var list = include ? _view.IncludeTagSuggestions : _view.ExcludeTagSuggestions;
        var selected = include ? _includedTagFilters : _excludedTagFilters;
        var previous = include ? _includeTagSuggestionsCancellation : _excludeTagSuggestionsCancellation;
        previous?.Cancel();
        previous?.Dispose();

        var prefix = input.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2)
        {
            list.ItemsSource = null;
            list.IsVisible = false;
            if (include) _includeTagSuggestionsCancellation = null;
            else _excludeTagSuggestionsCancellation = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        if (include) _includeTagSuggestionsCancellation = cancellation;
        else _excludeTagSuggestionsCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(220, token);
            var tags = await _tagRepository.SearchAsync(prefix, 30, token);
            if (token.IsCancellationRequested ||
                !string.Equals(input.Text?.Trim(), prefix, StringComparison.Ordinal))
                return;

            var suggestions = tags
                .Select(tag => tag.FullName)
                .Where(tag => !selected.Contains(tag, StringComparer.OrdinalIgnoreCase))
                .ToArray();
            list.ItemsSource = suggestions;
            list.IsVisible = suggestions.Length > 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested)
            {
                list.ItemsSource = null;
                list.IsVisible = false;
            }
        }
        finally
        {
            if (include && ReferenceEquals(_includeTagSuggestionsCancellation, cancellation))
                _includeTagSuggestionsCancellation = null;
            if (!include && ReferenceEquals(_excludeTagSuggestionsCancellation, cancellation))
                _excludeTagSuggestionsCancellation = null;
            cancellation.Dispose();
        }
    }

    private void SetLocalTagEditorEnabled(bool enabled)
    {
        _view.LocalTagInput.IsEnabled = enabled;
        _view.AddLocalTagButton.IsEnabled = enabled;
        if (!enabled)
        {
            _view.LocalTagInput.Text = string.Empty;
            _view.LocalTagSuggestions.ItemsSource = null;
            _view.LocalTagSuggestions.IsVisible = false;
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

    private static (string Namespace, string Name) SplitLocalTag(string? rawTag)
    {
        if (string.IsNullOrWhiteSpace(rawTag))
            return (string.Empty, string.Empty);

        var value = rawTag.Trim();
        var separator = value.IndexOf(':');
        if (separator > 0 && separator < value.Length - 1)
            return (value[..separator].Trim(), value[(separator + 1)..].Trim().Replace(' ', '_'));
        return (string.Empty, value.Replace(' ', '_'));
    }

    private ImageAsset CreateAsset(ImageFileRecord item) =>
        new(item.FullPath, _activeSourceId ?? "local-folder:unknown", item.FileName,
            GetContentType(Path.GetExtension(item.FullPath)), item.SizeBytes, item.LastModifiedUtc,
            LocalPath: item.FullPath);

    private static WriteableBitmap CreateBitmap(ImagePreview preview)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(preview.Width, preview.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        using var target = bitmap.Lock();
        var copyLength = preview.Width * 4;
        for (var y = 0; y < preview.Height; y++)
        {
            Marshal.Copy(
                preview.Pixels,
                y * preview.RowBytes,
                IntPtr.Add(target.Address, y * target.RowBytes),
                copyLength);
        }
        return bitmap;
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
        _tagEditorCancellation?.Cancel();
        _tagEditorCancellation?.Dispose();
        _tagEditorCancellation = null;
        _tagSuggestionsCancellation?.Cancel();
        _tagSuggestionsCancellation?.Dispose();
        _tagSuggestionsCancellation = null;
        _selectedTagAssetId = null;
        _selectedTagPath = null;
        _view.ProviderTagsPanel.Children.Clear();
        _view.LocalTagsPanel.Children.Clear();
        SetLocalTagEditorEnabled(false);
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

    private void OpenDuplicateFinderWindow()
    {
        var window = new DuplicateFinderWindow(_duplicateRepository, _duplicateScanner);
        window.Closed += async (_, _) => await RefreshDuplicateHighlightsAsync();
        window.Show(_owner);
    }

    internal async Task ReviewDuplicateGroupAsync(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Control control || control.DataContext is not ImageFileRecord image)
            return;

        try
        {
            var result = await _duplicateRepository.LoadLastCompletedScanAsync();
            var fullPath = Path.GetFullPath(image.FullPath);
            var group = result?.ExactGroups.Concat(result.VisualGroups).FirstOrDefault(candidate =>
                candidate.Files.Any(file =>
                    Path.GetFullPath(file.FullPath).Equals(fullPath, StringComparison.OrdinalIgnoreCase)));
            if (group is null)
            {
                _view.StatusLabel.Text =
                    "Duplicate group is no longer present in the last completed scan. Run Find duplicates again.";
                await RefreshDuplicateHighlightsAsync();
                return;
            }

            await new DuplicateReviewWindow(group, _duplicateRepository).ShowDialog(_owner);
            await RefreshDuplicateHighlightsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _view.StatusLabel.Text = $"Could not open duplicate review: {ex.Message}";
        }
    }

    private async Task RefreshDuplicateHighlightsAsync()
    {
        try
        {
            var result = await _duplicateRepository.LoadLastCompletedScanAsync();
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (result is not null)
            {
                foreach (var file in result.Files)
                    labels[Path.GetFullPath(file.FullPath)] = "UNIQUE · scanned, no duplicate match";

                for (var index = 0; index < result.ExactGroups.Count; index++)
                {
                    var group = result.ExactGroups[index];
                    var label =
                        $"EXACT DUPLICATE · group {index + 1} · {group.Files.Count} files · recoverable {DisplayFormat.Bytes(group.WastedBytes)}";
                    foreach (var file in group.Files)
                        labels[Path.GetFullPath(file.FullPath)] = label;
                }

                for (var index = 0; index < result.VisualGroups.Count; index++)
                {
                    var group = result.VisualGroups[index];
                    var label =
                        $"VISUAL MATCH · group {index + 1} · {group.Files.Count} files · recoverable {DisplayFormat.Bytes(group.WastedBytes)}";
                    foreach (var file in group.Files)
                        labels.TryAdd(Path.GetFullPath(file.FullPath), label);
                }
            }

            for (var index = 0; index < _allImagesRecords.Count; index++)
            {
                var image = _allImagesRecords[index];
                labels.TryGetValue(Path.GetFullPath(image.FullPath), out var label);
                if (!string.Equals(image.DuplicateLabel, label, StringComparison.Ordinal))
                    _allImagesRecords[index] = image with { DuplicateLabel = label };
            }

            for (var index = 0; index < _imagesRecords.Count; index++)
            {
                var masterIndex = FindImageRecordIndex(_imagesRecords[index].FullPath);
                if (masterIndex >= 0)
                    _imagesRecords[index] = _allImagesRecords[masterIndex];
            }

            if (labels.Count > 0)
                _view.StatusLabel.Text =
                    $"Duplicate highlights loaded · {labels.Count:N0} files · based on the last completed scan";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _view.StatusLabel.Text = $"Could not load duplicate highlights: {ex.Message}";
        }
    }

    public void Dispose()
    {
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _localSearchCancellation?.Cancel();
        _localSearchCancellation?.Dispose();
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _tagEditorCancellation?.Cancel();
        _tagEditorCancellation?.Dispose();
        _tagSuggestionsCancellation?.Cancel();
        _tagSuggestionsCancellation?.Dispose();
        _includeTagSuggestionsCancellation?.Cancel();
        _includeTagSuggestionsCancellation?.Dispose();
        _excludeTagSuggestionsCancellation?.Cancel();
        _excludeTagSuggestionsCancellation?.Dispose();
        _bitmap?.Dispose();
    }
}
