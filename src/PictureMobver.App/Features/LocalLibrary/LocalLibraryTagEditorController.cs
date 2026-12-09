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

internal sealed class LocalLibraryTagEditorController : IDisposable
{
    private readonly LocalLibraryView _view;
    private readonly IMediaLibraryRepository _mediaLibraryRepository;
    private readonly IMediaAssetRegistrar _mediaAssetRegistrar;
    private readonly ITagRepository _tagRepository;
    private readonly AssignTagsUseCase _assignTags;
    private readonly RemoveTagsUseCase _removeTags;
    private readonly SearchTagsUseCase _searchTags;
    private readonly ObservableCollection<ImageFileRecord> _allImages;
    private readonly ObservableCollection<ImageFileRecord> _visibleImages;
    private readonly Func<Task> _applySearchFilter;
    private readonly Func<bool> _shouldRefreshSearch;

    private CancellationTokenSource? _editorCancellation;
    private CancellationTokenSource? _localSuggestionsCancellation;
    private Guid? _selectedAssetId;
    private string? _selectedPath;

    public LocalLibraryTagEditorController(
        LocalLibraryView view,
        IMediaLibraryRepository mediaLibraryRepository,
        IMediaAssetRegistrar mediaAssetRegistrar,
        ITagRepository tagRepository,
        AssignTagsUseCase assignTags,
        RemoveTagsUseCase removeTags,
        SearchTagsUseCase searchTags,
        ObservableCollection<ImageFileRecord> allImages,
        ObservableCollection<ImageFileRecord> visibleImages,
        Func<Task> applySearchFilter,
        Func<bool> shouldRefreshSearch)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _mediaLibraryRepository = mediaLibraryRepository ?? throw new ArgumentNullException(nameof(mediaLibraryRepository));
        _mediaAssetRegistrar = mediaAssetRegistrar ?? throw new ArgumentNullException(nameof(mediaAssetRegistrar));
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));
        _assignTags = assignTags ?? throw new ArgumentNullException(nameof(assignTags));
        _removeTags = removeTags ?? throw new ArgumentNullException(nameof(removeTags));
        _searchTags = searchTags ?? throw new ArgumentNullException(nameof(searchTags));
        _allImages = allImages ?? throw new ArgumentNullException(nameof(allImages));
        _visibleImages = visibleImages ?? throw new ArgumentNullException(nameof(visibleImages));
        _applySearchFilter = applySearchFilter ?? throw new ArgumentNullException(nameof(applySearchFilter));
        _shouldRefreshSearch = shouldRefreshSearch ?? throw new ArgumentNullException(nameof(shouldRefreshSearch));
    }

    public void Attach()
    {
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
        if (_shouldRefreshSearch())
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
    }
}
