using PictureMobver.App.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PictureMobver.App.Features.Shell;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;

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

    private void AddGalleryTag(string? rawTag, bool negative = false)
    {
        var normalized = GallerySearchCriteria.NormalizeTag(rawTag);
        if (normalized.Length == 0)
            return;

        _criteria = _criteria.WithTag(normalized, negative);
        if (negative)
        {
            _view.GalleryNegativeTagInput.Text = string.Empty;
            _view.GalleryNegativeTagSuggestions.IsVisible = false;
        }
        else
        {
            _view.GalleryTagInput.Text = string.Empty;
            _view.GalleryTagSuggestions.IsVisible = false;
        }
        RenderGallerySelectedTags();
        ApplyGalleryFiltersToCurrentResults();
        if (_view.GalleryResultsList.SelectedItem is GalleryPostPreview selected)
            RenderGalleryPostTags(selected.Post);
    }

    private void ResetGallerySearchFilters()
    {
        if (_downloadAllRunning)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_GalleryStopBeforeReset;
            return;
        }

        // Cancel the previous search and discard its result/thumbnail session.
        _gallerySearchCancellation?.Cancel();
        _galleryTagSuggestionCancellation?.Cancel();
        _galleryNegativeTagSuggestionCancellation?.Cancel();

        _criteria = GallerySearchCriteria.Empty;
        _view.GalleryTagInput.Text = string.Empty;
        _view.GalleryNegativeTagInput.Text = string.Empty;
        _view.GallerySearchBox.Text = string.Empty;
        _view.GalleryTagSuggestions.ItemsSource = null;
        _view.GalleryTagSuggestions.IsVisible = false;
        _view.GalleryNegativeTagSuggestions.ItemsSource = null;
        _view.GalleryNegativeTagSuggestions.IsVisible = false;

        // This releases all in-memory thumbnails and old result previews. It does not
        // delete downloaded source files or modify any tag/media database records.
        ResetGalleryResultsPipeline();
        _galleryRestoreThumbnailCursor = null;
        _galleryRestoreScrollOffset = 0;
        _browserNavigation.ResetPage();
        _view.GalleryPageLabel.Text = "Page 1";
        _view.GalleryResultsList.SelectedItem = null;
        if (_galleryResultsScrollViewer is not null)
            _galleryResultsScrollViewer.Offset = new Vector(_galleryResultsScrollViewer.Offset.X, 0);

        RenderGallerySelectedTags();
        _view.GallerySourceStatsPanel.Children.Clear();
        _view.GalleryMetadataLabel.Text = "Results: 0 posts";
        _view.GallerySearchProgressBar.IsVisible = false;
        _view.GallerySearchProgressBar.IsIndeterminate = false;
        _view.GallerySearchProgressBar.Value = 0;
        UpdateGalleryThumbnailCounters();

        // Persist an empty browser session so the previous run's thumbnail cursor,
        // loaded/error counters and scroll position are not restored next time.
        SaveGalleryBrowserState();
        _view.GalleryStatusLabel.Text = _gallerySearchInProgress
            ? "Previous search canceled · filters and previous thumbnails cleared"
            : "Filters and thumbnails from the previous session cleared · press Search to load posts";
    }

    private void RemoveGalleryTag(string tag, bool negative = false)
    {
        _criteria = _criteria.WithoutTag(tag, negative);
        RenderGallerySelectedTags();
        ApplyGalleryFiltersToCurrentResults();
    }

    private void ApplyGalleryFiltersToCurrentResults()
    {
        if (_galleryDiscoveredPosts.Count == 0)
        {
            if (_gallerySearchInProgress)
                _view.GalleryStatusLabel.Text = Strings.Status_GalleryFilterUpdated;
            return;
        }

        var previouslySelected = _view.GalleryResultsList.SelectedItem as GalleryPostPreview;
        var visible = _galleryDiscoveredPosts
            .Where(item => GalleryPostTagFilter.Matches(
                item.Post, item.LocalTags, _criteria.IncludedTags, _criteria.ExcludedTags))
            .ToArray();

        _galleryPosts.Clear();
        _galleryThumbnailItems = visible.ToList();
        foreach (var item in visible)
            _galleryPosts.Add(item);

        // Remove decoded bitmaps for the previous visible window, then rehydrate only
        // the newly visible result set using the same bounded thumbnail workers.
        RestartGalleryThumbnailPipeline();

        if (previouslySelected is not null && visible.Contains(previouslySelected))
        {
            _view.GalleryResultsList.SelectedItem = previouslySelected;
        }
        else if (previouslySelected is not null)
        {
            _view.GalleryResultsList.SelectedItem = null;
            _view.GalleryPreviewImage.Source = null;
            _galleryPreviewCancellation?.Cancel();
            _galleryPreviewBitmap?.Dispose();
            _galleryPreviewBitmap = null;
            _view.GallerySelectedPostLabel.Text = Strings.Main_SelectAnImageToPreview;
            _view.GalleryPreviewDetailsLabel.Text = string.Empty;
            _view.GalleryPreviewTagsPanel.Children.Clear();
            _localTagsPresenter.Reset();
        }

        UpdateGalleryThumbnailCounters();
        _view.GalleryMetadataLabel.Text =
            $"{visible.Length:N0} visible · {_galleryDiscoveredPosts.Count:N0} received · " +
            $"include: {(_criteria.IncludedTags.Count == 0 ? "(any)" : string.Join(", ", _criteria.IncludedTags))} · " +
            $"exclude: {(_criteria.ExcludedTags.Count == 0 ? "(none)" : string.Join(", ", _criteria.ExcludedTags))}";
        _view.GalleryStatusLabel.Text = _gallerySearchInProgress
            ? $"Filters applied to {visible.Length:N0}/{_galleryDiscoveredPosts.Count:N0} received posts · incoming posts will use the same filter"
            : $"Showing {visible.Length:N0} of {_galleryDiscoveredPosts.Count:N0} loaded posts";
        SaveGalleryBrowserState();
    }


    private void RenderGallerySelectedTags()
    {
        _view.GallerySelectedTags.Children.Clear();
        foreach (var tag in _criteria.IncludedTags.ToArray())
        {
            var chip = new Button
            {
                Content = $"+ {tag}  ×",
                Padding = new Thickness(7, 3),
                Margin = new Thickness(2),
                MinHeight = 28,
                FontSize = 10
            };
            chip.Click += (_, _) => RemoveGalleryTag(tag);
            _view.GallerySelectedTags.Children.Add(chip);
        }

        _view.GalleryNegativeSelectedTags.Children.Clear();
        foreach (var tag in _criteria.ExcludedTags.ToArray())
        {
            var chip = new Button
            {
                Content = $"− {tag}  ×",
                Padding = new Thickness(7, 3),
                Margin = new Thickness(2),
                MinHeight = 28,
                FontSize = 10,
                Background = new SolidColorBrush(Color.Parse("#4A292D")),
                Foreground = new SolidColorBrush(Color.Parse("#F0B8B8"))
            };
            chip.Click += (_, _) => RemoveGalleryTag(tag, negative: true);
            _view.GalleryNegativeSelectedTags.Children.Add(chip);
        }
    }

    private async Task RefreshGalleryTagSuggestionsAsync(bool negative = false)
    {
        var input = negative ? _view.GalleryNegativeTagInput : _view.GalleryTagInput;
        var suggestionsList = negative ? _view.GalleryNegativeTagSuggestions : _view.GalleryTagSuggestions;
        var previousCancellation = negative
            ? _galleryNegativeTagSuggestionCancellation
            : _galleryTagSuggestionCancellation;
        previousCancellation?.Cancel();

        var prefix = input.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2)
        {
            suggestionsList.IsVisible = false;
            suggestionsList.ItemsSource = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        if (negative)
            _galleryNegativeTagSuggestionCancellation = cancellation;
        else
            _galleryTagSuggestionCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(300, token);
            var provider = GetSelectedGalleryProviders().FirstOrDefault();
            if (provider is null)
                return;

            var suggestions = await provider.SuggestTagsAsync(prefix, token);
            if (token.IsCancellationRequested ||
                !string.Equals(input.Text?.Trim(), prefix, StringComparison.Ordinal))
                return;

            suggestionsList.ItemsSource = suggestions;
            suggestionsList.IsVisible = suggestions.Count > 0;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested)
                suggestionsList.IsVisible = false;
        }
        finally
        {
            if (negative && ReferenceEquals(_galleryNegativeTagSuggestionCancellation, cancellation))
                _galleryNegativeTagSuggestionCancellation = null;
            else if (!negative && ReferenceEquals(_galleryTagSuggestionCancellation, cancellation))
                _galleryTagSuggestionCancellation = null;
            cancellation.Dispose();
        }
    }
}