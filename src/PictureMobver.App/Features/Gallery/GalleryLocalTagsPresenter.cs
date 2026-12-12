using PictureMobver.App.Resources;
using Avalonia.Controls;
using Avalonia.Media;
using PictureMobver.App.Features.Shell;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Owns the local-tag side panel: the currently tagged asset, tag chips, the tagged tag
/// suggestions popup and the cancellation of stale loads. Persistent tag storage stays in
/// <see cref="GalleryLocalTagService"/>; discovery filtering is delegated back to the controller.
/// </summary>
internal sealed class GalleryLocalTagsPresenter
{
    private readonly GalleryView _view;
    private readonly GalleryLocalTagService _tags;
    private readonly Func<GalleryPostPreview, bool> _isDiscovered;
    private readonly Func<bool> _hasActiveFilters;
    private readonly Action<GalleryPostPreview> _invalidateLocalFile;
    private readonly Action _applyFilters;

    private CancellationTokenSource? _localTagsCancellation;
    private CancellationTokenSource? _suggestionsCancellation;
    private Guid? _assetId;
    private GalleryPostPreview? _preview;

    public GalleryLocalTagsPresenter(
        GalleryView view,
        GalleryLocalTagService tags,
        Func<GalleryPostPreview, bool> isDiscovered,
        Func<bool> hasActiveFilters,
        Action<GalleryPostPreview> invalidateLocalFile,
        Action applyFilters)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _tags = tags ?? throw new ArgumentNullException(nameof(tags));
        _isDiscovered = isDiscovered ?? throw new ArgumentNullException(nameof(isDiscovered));
        _hasActiveFilters = hasActiveFilters ?? throw new ArgumentNullException(nameof(hasActiveFilters));
        _invalidateLocalFile = invalidateLocalFile ?? throw new ArgumentNullException(nameof(invalidateLocalFile));
        _applyFilters = applyFilters ?? throw new ArgumentNullException(nameof(applyFilters));
    }

    /// <summary>Clears the panel, the selection and any in-flight tag request.</summary>
    public void Reset()
    {
        _localTagsCancellation?.Cancel();
        _localTagsCancellation?.Dispose();
        _localTagsCancellation = null;
        _suggestionsCancellation?.Cancel();
        _assetId = null;
        _preview = null;
        _view.GalleryLocalTagsPanel.Children.Clear();
        SetEditorEnabled(false);
    }

    public async Task LoadAsync(GalleryPostPreview preview)
    {
        _localTagsCancellation?.Cancel();
        _localTagsCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _localTagsCancellation = cancellation;
        var token = cancellation.Token;

        _preview = preview;
        _assetId = null;
        _view.GalleryLocalTagsPanel.Children.Clear();
        _view.GalleryLocalTagSuggestions.IsVisible = false;
        _view.GalleryLocalTagSuggestions.ItemsSource = null;

        var localPath = preview.LocalFilePath;
        if (string.IsNullOrWhiteSpace(localPath))
        {
            SetEditorEnabled(false);
            _view.GalleryLocalTagsPanel.Children.Add(Message(
                "Download this post to manage persistent local tags.",
                AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC")));
            return;
        }

        SetEditorEnabled(false);
        _view.GalleryLocalTagsPanel.Children.Add(Message(
            "Loading local tags…",
            AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC")));

        try
        {
            if (!File.Exists(localPath))
            {
                _invalidateLocalFile(preview);
                SetEditorEnabled(false);
                _view.GalleryLocalTagsPanel.Children.Clear();
                _view.GalleryLocalTagsPanel.Children.Add(Message(
                    "Local file is unavailable. Download it again to edit tags.",
                    AppThemeManager.GetBrush("WarningBrush", "#F0A35A")));
                return;
            }

            var snapshot = await _tags.LoadLocalTagsAsync(localPath, preview.Post, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_preview, preview))
                return;

            _assetId = snapshot.AssetId;
            var localNames = snapshot.Tags.Select(tag => tag.FullName).ToArray();
            Render(snapshot.Tags.Select(tag => (tag.TagId, tag.FullName)).ToArray());

            var previousLocalTags = preview.LocalTags;
            preview.SetLocalTags(localNames);
            SetEditorEnabled(true);

            // A local tag may be the reason an already-received post should become
            // visible (or hidden). Re-evaluate only when this item's tag set changed.
            if (!previousLocalTags.SequenceEqual(preview.LocalTags, StringComparer.OrdinalIgnoreCase) &&
                _hasActiveFilters())
            {
                _applyFilters();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (token.IsCancellationRequested)
                return;
            SetEditorEnabled(false);
            _view.GalleryLocalTagsPanel.Children.Clear();
            _view.GalleryLocalTagsPanel.Children.Add(Message(
                $"Could not load local tags: {exception.Message}",
                AppThemeManager.GetBrush("WarningBrush", "#F0A35A")));
        }
    }

    /// <summary>Updates the input suggestion popup for the selected asset.</summary>
    public async Task RefreshSuggestionsAsync()
    {
        _suggestionsCancellation?.Cancel();
        _suggestionsCancellation?.Dispose();

        var prefix = _view.GalleryLocalTagInput.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2 || !_assetId.HasValue)
        {
            _view.GalleryLocalTagSuggestions.IsVisible = false;
            _view.GalleryLocalTagSuggestions.ItemsSource = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        _suggestionsCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(250, token);
            var tags = await _tags.SearchSuggestionsAsync(prefix, 30, token);
            if (token.IsCancellationRequested ||
                !string.Equals(_view.GalleryLocalTagInput.Text?.Trim(), prefix, StringComparison.Ordinal))
                return;

            _view.GalleryLocalTagSuggestions.ItemsSource = tags.ToArray();
            _view.GalleryLocalTagSuggestions.IsVisible = tags.Count > 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested)
                _view.GalleryLocalTagSuggestions.IsVisible = false;
        }
        finally
        {
            if (ReferenceEquals(_suggestionsCancellation, cancellation))
                _suggestionsCancellation = null;
            cancellation.Dispose();
        }
    }

    public async Task AddAsync(string? rawTag)
    {
        if (!_assetId.HasValue || _preview is not { } preview)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_LocalSelectImageForTags;
            return;
        }

        var assetId = _assetId.Value;
        try
        {
            await _tags.AddLocalTagAsync(assetId, rawTag);
            _view.GalleryLocalTagInput.Text = string.Empty;
            _view.GalleryLocalTagSuggestions.IsVisible = false;
            if (ReferenceEquals(_preview, preview))
                await LoadAsync(preview);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_LocalAssignTagFailed, exception.Message);
        }
    }

    public async Task RemoveAsync(Guid tagId)
    {
        if (!_assetId.HasValue || _preview is not { } preview)
            return;

        var assetId = _assetId.Value;
        try
        {
            await _tags.RemoveLocalTagAsync(assetId, tagId);
            if (ReferenceEquals(_preview, preview))
                await LoadAsync(preview);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_LocalRemoveTagFailed, exception.Message);
        }
    }

    /// <summary>Cheap tag hydration while posts stream in; must never interrupt discovery.</summary>
    public async Task LoadKnownTagsForDiscoveredPostAsync(GalleryPostPreview preview)
    {
        if (string.IsNullOrWhiteSpace(preview.LocalFilePath))
            return;

        try
        {
            var localTags = await _tags.LoadKnownLocalTagsAsync(preview.LocalFilePath);
            if (!_isDiscovered(preview))
                return;

            var previousTags = preview.LocalTags;
            preview.SetLocalTags(localTags);
            if (!previousTags.SequenceEqual(preview.LocalTags, StringComparer.OrdinalIgnoreCase) &&
                _hasActiveFilters())
            {
                _applyFilters();
            }
        }
        catch (Exception)
        {
            // A stale local tag index must never interrupt network discovery.
        }
    }

    public void Dispose()
    {
        _localTagsCancellation?.Cancel();
        _localTagsCancellation?.Dispose();
        _localTagsCancellation = null;
        _suggestionsCancellation?.Cancel();
        _suggestionsCancellation?.Dispose();
        _suggestionsCancellation = null;
    }

    private void Render(IReadOnlyList<(Guid TagId, string FullName)> tags)
    {
        _view.GalleryLocalTagsPanel.Children.Clear();
        if (tags.Count == 0)
        {
            _view.GalleryLocalTagsPanel.Children.Add(Message(
                "No local tags yet.",
                AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC")));
            return;
        }

        foreach (var tag in tags)
        {
            var chip = new Button
            {
                Content = $"{tag.FullName}  ×",
                Padding = new Avalonia.Thickness(7, 3),
                Margin = new Avalonia.Thickness(2),
                MinHeight = 24,
                FontSize = 9,
                Background = new SolidColorBrush(Color.Parse("#244A38")),
                Foreground = new SolidColorBrush(Color.Parse("#A7E3BC")),
                BorderThickness = new Avalonia.Thickness(0),
                CornerRadius = new Avalonia.CornerRadius(5)
            };
            ToolTip.SetTip(chip, $"Remove local tag '{tag.FullName}'");
            chip.Click += async (_, _) => await RemoveAsync(tag.TagId);
            _view.GalleryLocalTagsPanel.Children.Add(chip);
        }
    }

    private void SetEditorEnabled(bool enabled)
    {
        _view.GalleryLocalTagInput.IsEnabled = enabled;
        _view.GalleryAddLocalTagButton.IsEnabled = enabled;
        if (!enabled)
        {
            _view.GalleryLocalTagInput.Text = string.Empty;
            _view.GalleryLocalTagSuggestions.ItemsSource = null;
            _view.GalleryLocalTagSuggestions.IsVisible = false;
        }
    }

    private static TextBlock Message(string text, IBrush brush) => new()
    {
        Text = text,
        FontSize = 9,
        Foreground = brush,
        TextWrapping = TextWrapping.Wrap
    };
}
