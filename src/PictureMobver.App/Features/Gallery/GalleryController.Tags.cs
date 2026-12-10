using Avalonia.Controls;
using Avalonia.Media;
using PictureMobver.Core.Models;
using PictureMobver.App.Features.Shell;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private async Task HandleGallerySearchActionAsync()
    {
        if (_gallerySearchInProgress)
        {
            // The provider query is already in flight. Do not cancel or restart it:
            // include/exclude chips are applied locally to all current and incoming posts.
            ApplyGalleryFiltersToCurrentResults();
            return;
        }

        await SearchGalleryAsync(true);
    }

    private async Task LoadGalleryLocalTagsAsync(GalleryPostPreview preview)
    {
        _galleryLocalTagsCancellation?.Cancel();
        _galleryLocalTagsCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _galleryLocalTagsCancellation = cancellation;
        var token = cancellation.Token;

        _selectedGalleryTagsPreview = preview;
        _selectedGalleryTagAssetId = null;
        _view.GalleryLocalTagsPanel.Children.Clear();
        _view.GalleryLocalTagSuggestions.IsVisible = false;
        _view.GalleryLocalTagSuggestions.ItemsSource = null;

        var localPath = preview.LocalFilePath;
        if (string.IsNullOrWhiteSpace(localPath))
        {
            SetGalleryLocalTagEditorEnabled(false);
            _view.GalleryLocalTagsPanel.Children.Add(new TextBlock
            {
                Text = "Download this post to manage persistent local tags.",
                FontSize = 9,
                Foreground = AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC"),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        SetGalleryLocalTagEditorEnabled(false);
        _view.GalleryLocalTagsPanel.Children.Add(new TextBlock
        {
            Text = "Loading local tags…",
            FontSize = 9,
            Foreground = AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC")
        });

        try
        {
            if (!File.Exists(localPath))
            {
                InvalidateLocalGalleryFile(preview);
                SetGalleryLocalTagEditorEnabled(false);
                _view.GalleryLocalTagsPanel.Children.Clear();
                _view.GalleryLocalTagsPanel.Children.Add(new TextBlock
                {
                    Text = "Local file is unavailable. Download it again to edit tags.",
                    FontSize = 9,
                    Foreground = AppThemeManager.GetBrush("WarningBrush", "#F0A35A"),
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            var snapshot = await _galleryTags.LoadLocalTagsAsync(localPath, preview.Post, token);
            if (token.IsCancellationRequested ||
                !ReferenceEquals(_selectedGalleryTagsPreview, preview))
                return;

            _selectedGalleryTagAssetId = snapshot.AssetId;
            var localNames = snapshot.Tags.Select(tag => tag.FullName).ToArray();
            var renderItems = snapshot.Tags
                .Select(tag => (tag.TagId, tag.FullName))
                .ToArray();

            var previousLocalTags = preview.LocalTags;
            preview.SetLocalTags(localNames);
            RenderGalleryLocalTags(renderItems);
            SetGalleryLocalTagEditorEnabled(true);

            // A local tag may be the reason an already-received post should become
            // visible (or hidden). Re-evaluate only when this item's tag set changed.
            if (!previousLocalTags.SequenceEqual(preview.LocalTags, StringComparer.OrdinalIgnoreCase) &&
                (_criteria.IncludedTags.Count > 0 || _criteria.ExcludedTags.Count > 0) &&
                _galleryDiscoveredPosts.Count > 0)
            {
                ApplyGalleryFiltersToCurrentResults();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (token.IsCancellationRequested)
                return;
            SetGalleryLocalTagEditorEnabled(false);
            _view.GalleryLocalTagsPanel.Children.Clear();
            _view.GalleryLocalTagsPanel.Children.Add(new TextBlock
            {
                Text = $"Could not load local tags: {exception.Message}",
                FontSize = 9,
                Foreground = AppThemeManager.GetBrush("WarningBrush", "#F0A35A"),
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    private void RenderGalleryLocalTags(IReadOnlyList<(Guid TagId, string FullName)> tags)
    {
        _view.GalleryLocalTagsPanel.Children.Clear();
        if (tags.Count == 0)
        {
            _view.GalleryLocalTagsPanel.Children.Add(new TextBlock
            {
                Text = "No local tags yet.",
                FontSize = 9,
                Foreground = AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC")
            });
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
            chip.Click += async (_, _) => await RemoveLocalGalleryTagAsync(tag.TagId);
            _view.GalleryLocalTagsPanel.Children.Add(chip);
        }
    }

    private void SetGalleryLocalTagEditorEnabled(bool enabled)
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

    private async Task RefreshGalleryLocalTagSuggestionsAsync()
    {
        _galleryLocalTagSuggestionsCancellation?.Cancel();
        _galleryLocalTagSuggestionsCancellation?.Dispose();

        var prefix = _view.GalleryLocalTagInput.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2 || !_selectedGalleryTagAssetId.HasValue)
        {
            _view.GalleryLocalTagSuggestions.IsVisible = false;
            _view.GalleryLocalTagSuggestions.ItemsSource = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        _galleryLocalTagSuggestionsCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(250, token);
            var tags = await _galleryTags.SearchSuggestionsAsync(prefix, 30, token);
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
            if (ReferenceEquals(_galleryLocalTagSuggestionsCancellation, cancellation))
                _galleryLocalTagSuggestionsCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task AddLocalGalleryTagAsync(string? rawTag)
    {
        if (!_selectedGalleryTagAssetId.HasValue ||
            _selectedGalleryTagsPreview is not { } preview)
        {
            _view.GalleryStatusLabel.Text = "Select a downloaded or local image before assigning local tags";
            return;
        }

        var assetId = _selectedGalleryTagAssetId.Value;
        try
        {
            await _galleryTags.AddLocalTagAsync(assetId, rawTag);
            _view.GalleryLocalTagInput.Text = string.Empty;
            _view.GalleryLocalTagSuggestions.IsVisible = false;
            if (ReferenceEquals(_selectedGalleryTagsPreview, preview))
                await LoadGalleryLocalTagsAsync(preview);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text = $"Could not assign local tag: {exception.Message}";
        }
    }

    private async Task RemoveLocalGalleryTagAsync(Guid tagId)
    {
        if (!_selectedGalleryTagAssetId.HasValue ||
            _selectedGalleryTagsPreview is not { } preview)
            return;

        var assetId = _selectedGalleryTagAssetId.Value;
        try
        {
            await _galleryTags.RemoveLocalTagAsync(assetId, tagId);
            if (ReferenceEquals(_selectedGalleryTagsPreview, preview))
                await LoadGalleryLocalTagsAsync(preview);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text = $"Could not remove local tag: {exception.Message}";
        }
    }

    private async Task LoadKnownLocalTagsForDiscoveredPostAsync(GalleryPostPreview preview)
    {
        if (string.IsNullOrWhiteSpace(preview.LocalFilePath))
            return;

        try
        {
            var localTags = await _galleryTags.LoadKnownLocalTagsAsync(preview.LocalFilePath);
            if (!_galleryDiscoveredPosts.Contains(preview))
                return;


            var previousTags = preview.LocalTags;
            preview.SetLocalTags(localTags);
            if (!previousTags.SequenceEqual(preview.LocalTags, StringComparer.OrdinalIgnoreCase) &&
                (_criteria.IncludedTags.Count > 0 || _criteria.ExcludedTags.Count > 0))
            {
                ApplyGalleryFiltersToCurrentResults();
            }
        }
        catch (Exception)
        {
            // A stale local tag index must never interrupt network discovery.
        }
    }
}
