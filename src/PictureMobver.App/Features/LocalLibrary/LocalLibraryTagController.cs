using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PictureMobver.Application.Tags;
using PictureMobver.Core;
using PictureMobver.Core.Media;
using PictureMobver.Core.Tags;
using System.Collections.ObjectModel;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Owns tag editing and tag-filter interactions for the Local Library.
/// Persistence remains behind the existing Media Library and tag repository contracts.
/// </summary>
internal sealed class LocalLibraryTagController : IDisposable
{
    private readonly LocalLibraryView _view;
    private readonly IMediaLibraryRepository _mediaLibraryRepository;
    private readonly IMediaAssetRegistrar _mediaAssetRegistrar;
    private readonly ITagRepository _tagRepository;
    private readonly AssignTagsUseCase _assignTags;
    private readonly RemoveTagsUseCase _removeTags;
    private readonly SearchTagsUseCase _searchTags;
    private readonly GetOrCreateTagUseCase _getOrCreateTag;
    private readonly ObservableCollection<ImageFileRecord> _allImages;
    private readonly ObservableCollection<ImageFileRecord> _visibleImages;
    private readonly Func<Task> _applySearchFilter;
    private readonly List<string> _includedFilters = [];
    private readonly List<string> _excludedFilters = [];

    private CancellationTokenSource? _editorCancellation;
    private CancellationTokenSource? _localSuggestionsCancellation;
    private CancellationTokenSource? _includeSuggestionsCancellation;
    private CancellationTokenSource? _excludeSuggestionsCancellation;
    private Guid? _selectedAssetId;
    private string? _selectedPath;

    public LocalLibraryTagController(
        LocalLibraryView view,
        IMediaLibraryRepository mediaLibraryRepository,
        IMediaAssetRegistrar mediaAssetRegistrar,
        ITagRepository tagRepository,
        AssignTagsUseCase assignTags,
        RemoveTagsUseCase removeTags,
        SearchTagsUseCase searchTags,
        GetOrCreateTagUseCase getOrCreateTag,
        ObservableCollection<ImageFileRecord> allImages,
        ObservableCollection<ImageFileRecord> visibleImages,
        Func<Task> applySearchFilter)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _mediaLibraryRepository = mediaLibraryRepository ?? throw new ArgumentNullException(nameof(mediaLibraryRepository));
        _mediaAssetRegistrar = mediaAssetRegistrar ?? throw new ArgumentNullException(nameof(mediaAssetRegistrar));
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));
        _assignTags = assignTags ?? throw new ArgumentNullException(nameof(assignTags));
        _removeTags = removeTags ?? throw new ArgumentNullException(nameof(removeTags));
        _searchTags = searchTags ?? throw new ArgumentNullException(nameof(searchTags));
        _getOrCreateTag = getOrCreateTag ?? throw new ArgumentNullException(nameof(getOrCreateTag));
        _allImages = allImages ?? throw new ArgumentNullException(nameof(allImages));
        _visibleImages = visibleImages ?? throw new ArgumentNullException(nameof(visibleImages));
        _applySearchFilter = applySearchFilter ?? throw new ArgumentNullException(nameof(applySearchFilter));
    }

    public IReadOnlyList<string> IncludedFilters => _includedFilters;
    public IReadOnlyList<string> ExcludedFilters => _excludedFilters;
    public bool HasFilters => _includedFilters.Count > 0 || _excludedFilters.Count > 0;

    public void Attach()
    {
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
    }

    public async Task LoadForImageAsync(ImageFileRecord item)
    {
        _editorCancellation?.Cancel();
        _editorCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _editorCancellation = cancellation;
        var token = cancellation.Token;

        _selectedAssetId = null;
        _selectedPath = item.FullPath;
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
                // A file replaced at the same path must receive its own content identity.
                var asset = await _mediaAssetRegistrar.RegisterFileAsync(item.FullPath, token);
                assetId = asset.Id;
            }

            if (token.IsCancellationRequested ||
                !string.Equals(_selectedPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
                return;

            _selectedAssetId = assetId.Value;
            await RefreshTagsForImageAsync(item, assetId.Value, token);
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

    public void ClearSelection()
    {
        Cancel(ref _editorCancellation);
        Cancel(ref _localSuggestionsCancellation);
        _selectedAssetId = null;
        _selectedPath = null;
        _view.ProviderTagsPanel.Children.Clear();
        _view.LocalTagsPanel.Children.Clear();
        SetLocalTagEditorEnabled(false);
    }

    private async Task RefreshTagsForImageAsync(
        ImageFileRecord item,
        Guid assetId,
        CancellationToken cancellationToken = default)
    {
        var assignments = await _tagRepository.GetAssetTagsAsync(assetId, cancellationToken);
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
        var localNames = new List<string>(localAssignments.Length);
        var renderItems = new List<(Guid Id, string Name)>(localAssignments.Length);
        foreach (var assignment in localAssignments)
        {
            var name = assignment.OriginalTag;
            if (string.IsNullOrWhiteSpace(name))
            {
                var tag = await _tagRepository.GetByIdAsync(assignment.TagId, cancellationToken);
                name = tag?.FullName ?? assignment.TagId.ToString("N");
            }
            localNames.Add(name);
            renderItems.Add((assignment.TagId, name));
        }

        if (cancellationToken.IsCancellationRequested ||
            !string.Equals(_selectedPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
            return;

        var recordIndex = FindRecordIndex(_allImages, item.FullPath);
        if (recordIndex >= 0)
            _allImages[recordIndex] = _allImages[recordIndex] with
            {
                LocalTags = localNames,
                ProviderTags = providerNames,
                TagMetadataLoaded = true
            };
        var visibleIndex = FindRecordIndex(_visibleImages, item.FullPath);
        if (visibleIndex >= 0 && recordIndex >= 0)
            _visibleImages[visibleIndex] = _allImages[recordIndex];

        RenderProviderTags(providerNames);
        RenderLocalTags(item, assetId, renderItems);
        SetLocalTagEditorEnabled(true);
        if (LocalLibrarySearch.RequiresTagMetadata(_view.SearchBox.Text?.Trim() ?? string.Empty, HasFilters))
            await _applySearchFilter();
    }

    private void RenderLocalTags(
        ImageFileRecord item,
        Guid assetId,
        IReadOnlyList<(Guid Id, string Name)> tags)
    {
        _view.LocalTagsPanel.Children.Clear();
        if (tags.Count == 0)
        {
            _view.LocalTagsPanel.Children.Add(new TextBlock
            {
                Text = "No local tags yet.",
                FontSize = 9,
                Foreground = new SolidColorBrush(Color.Parse("#AAB0BC"))
            });
            return;
        }

        foreach (var tag in tags)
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
        if (!_selectedAssetId.HasValue || _selectedPath is null)
        {
            _view.StatusLabel.Text = "Select an image to edit its local tags";
            return;
        }

        var (tagNamespace, name) = LocalLibraryTagName.Parse(rawTag);
        if (name.Length == 0)
            return;

        var path = _selectedPath;
        var assetId = _selectedAssetId.Value;
        var item = _allImages.FirstOrDefault(image =>
            string.Equals(image.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            return;

        try
        {
            await _assignTags.ExecuteAsync(
                assetId,
                [new TagInput(tagNamespace, name)],
                TagOrigin.Local);
            _view.LocalTagInput.Text = string.Empty;
            _view.LocalTagSuggestions.IsVisible = false;
            await RefreshTagsForImageAsync(item, assetId);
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
            await _removeTags.ExecuteAsync(assetId, [tagId], TagOrigin.Local);
            await RefreshTagsForImageAsync(item, assetId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.StatusLabel.Text = $"Could not remove local tag: {exception.Message}";
        }
    }

    private async Task RefreshLocalTagSuggestionsAsync()
    {
        Cancel(ref _localSuggestionsCancellation);
        var prefix = _view.LocalTagInput.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2 || !_selectedAssetId.HasValue)
        {
            _view.LocalTagSuggestions.IsVisible = false;
            _view.LocalTagSuggestions.ItemsSource = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        _localSuggestionsCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(250, token);
            var tags = await _searchTags.ExecuteAsync(prefix, 30, token);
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
            if (ReferenceEquals(_localSuggestionsCancellation, cancellation))
                _localSuggestionsCancellation = null;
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
            var tag = await _getOrCreateTag.ExecuteAsync(new TagInput(tagNamespace, name));
            var target = include ? _includedFilters : _excludedFilters;
            var opposite = include ? _excludedFilters : _includedFilters;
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
            await _applySearchFilter();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.StatusLabel.Text = $"Could not add tag filter: {exception.Message}";
        }
    }

    private void RemoveTagFilter(string tag, bool include)
    {
        var target = include ? _includedFilters : _excludedFilters;
        target.RemoveAll(value => string.Equals(value, tag, StringComparison.OrdinalIgnoreCase));
        RenderTagFilterChips();
        _ = _applySearchFilter();
    }

    private void RenderTagFilterChips()
    {
        _view.IncludedTagChips.Children.Clear();
        _view.ExcludedTagChips.Children.Clear();
        RenderTagFilterChipList(_includedFilters, include: true);
        RenderTagFilterChipList(_excludedFilters, include: false);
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
        var selected = include ? _includedFilters : _excludedFilters;
        var previous = include ? _includeSuggestionsCancellation : _excludeSuggestionsCancellation;
        previous?.Cancel();
        previous?.Dispose();

        var prefix = input.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2)
        {
            list.ItemsSource = null;
            list.IsVisible = false;
            if (include) _includeSuggestionsCancellation = null;
            else _excludeSuggestionsCancellation = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        if (include) _includeSuggestionsCancellation = cancellation;
        else _excludeSuggestionsCancellation = cancellation;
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
            if (include && ReferenceEquals(_includeSuggestionsCancellation, cancellation))
                _includeSuggestionsCancellation = null;
            if (!include && ReferenceEquals(_excludeSuggestionsCancellation, cancellation))
                _excludeSuggestionsCancellation = null;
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

    private static int FindRecordIndex(
        ObservableCollection<ImageFileRecord> records,
        string fullPath)
    {
        for (var index = 0; index < records.Count; index++)
        {
            if (string.Equals(records[index].FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return -1;
    }


    private static void Cancel(ref CancellationTokenSource? cancellation)
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
    }

    public void Dispose()
    {
        Cancel(ref _editorCancellation);
        Cancel(ref _localSuggestionsCancellation);
        Cancel(ref _includeSuggestionsCancellation);
        Cancel(ref _excludeSuggestionsCancellation);
    }
}
