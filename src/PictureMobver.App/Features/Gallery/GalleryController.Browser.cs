using PictureMobver.App.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Shell;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Imaging;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private CancellationTokenSource? _gallerySearchCancellation;
    private readonly Dictionary<string, LiveGallerySourceProgress> _liveGallerySourceProgress =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed class LiveGallerySourceProgress(TextBlock details)
    {
        public TextBlock Details { get; } = details;
        public int PagesReceived { get; set; }
        public int ReturnedPosts { get; set; }
        public int LoadedPosts { get; set; }
        public int? TotalPages { get; set; }
        public long? TotalCount { get; set; }
        public bool IsTotalCountExact { get; set; }
        public string RequestStatus { get; set; } = Strings.Status_GalleryWaitingFirstPage;
        public string? LastError { get; set; }
    }

    private void InitializeLiveGallerySourceProgress(IReadOnlyList<IGallerySourceProvider> providers)
    {
        _liveGallerySourceProgress.Clear();
        _view.GallerySourceStatsPanel.Children.Clear();

        foreach (var provider in providers)
        {
            var details = new TextBlock
            {
                Text = Strings.Status_GalleryWaitingProvider,
                FontSize = 10,
                Foreground = AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC"),
                TextWrapping = TextWrapping.Wrap
            };
            var content = new StackPanel { Spacing = 3 };
            content.Children.Add(new TextBlock
            {
                Text = provider.DisplayName,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = AppThemeManager.GetBrush("PrimaryTextBrush", "#E8EAF0")
            });
            content.Children.Add(details);
            _view.GallerySourceStatsPanel.Children.Add(new Border
            {
                Background = AppThemeManager.GetBrush("ElevatedSurfaceBrush", "#202329"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 5),
                Child = content
            });
            _liveGallerySourceProgress[provider.SourceId] = new LiveGallerySourceProgress(details);
        }
    }

    private void UpdateLiveGallerySourceProgress(GallerySearchProgress progress)
    {
        if (!_liveGallerySourceProgress.TryGetValue(progress.SourceId, out var state))
            return;

        state.RequestStatus = string.Format(Strings.Status_GalleryRequestingPages, progress.FirstPage, progress.LastPage);
        state.Details.Text = BuildLiveGallerySourceDetails(state);
        _view.GalleryStatusLabel.Text =
            string.Format(Strings.Status_GalleryLoadingProviderPages, progress.DisplayName, progress.FirstPage, progress.LastPage, progress.CollectedPosts);
    }

    private void UpdateLiveGalleryPageProgress(GallerySearchPageProgress progress)
    {
        if (!_liveGallerySourceProgress.TryGetValue(progress.SourceId, out var state))
            return;

        state.PagesReceived++;
        state.ReturnedPosts += progress.ReturnedPostCount;
        if (progress.TotalCount.HasValue &&
            (!state.TotalCount.HasValue || progress.IsTotalCountExact || !state.IsTotalCountExact))
        {
            state.TotalCount = progress.TotalCount;
            state.IsTotalCountExact = progress.IsTotalCountExact;
        }
        state.TotalPages ??= progress.TotalPages;
        if (progress.Error is not null)
        {
            state.LastError = string.Format(Strings.Status_GalleryPageError, progress.Page, progress.Error);
            state.RequestStatus = Strings.Status_GalleryPageRequestFailed;
        }
        else
        {
            state.RequestStatus =
                string.Format(Strings.Status_GalleryBatchResponses, progress.PagesCompletedInBatch, progress.PagesInBatch, progress.Page);
            if (!progress.HasMore && progress.TotalPages is null)
                state.TotalPages ??= progress.Page;
        }

        state.Details.Text = BuildLiveGallerySourceDetails(state);
        var totalText = state.TotalCount.HasValue
            ? string.Format(Strings.Status_GalleryTotalImages, state.IsTotalCountExact ? string.Empty : "≈", state.TotalCount.Value)
            : Strings.Status_GalleryTotalUnknown;
        var pagesText = state.TotalPages.HasValue ? string.Format(Strings.Status_GalleryPagesCount, state.TotalPages.Value) : Strings.Status_GalleryPageCountUnknown;
        _view.GalleryStatusLabel.Text =
            string.Format(Strings.Status_GalleryPageProgress, progress.DisplayName, state.PagesReceived, state.LoadedPosts, totalText, pagesText, progress.Error is null ? string.Empty : $" · {state.LastError}");
    }

    private static string BuildLiveGallerySourceDetails(LiveGallerySourceProgress state)
    {
        var totalText = state.TotalCount.HasValue
            ? string.Format(Strings.Status_GalleryTotalImages, state.IsTotalCountExact ? string.Empty : "≈", state.TotalCount.Value)
            : Strings.Status_GalleryTotalUnknown;
        var pagesText = state.TotalPages.HasValue ? string.Format(Strings.Status_GalleryPagesCount, state.TotalPages.Value) : Strings.Status_GalleryPageCountUnknown;
        var errorText = state.LastError is null ? string.Empty : $" · {state.LastError}";
        return string.Format(Strings.Status_GallerySourceDetails, state.RequestStatus, state.PagesReceived, state.LoadedPosts, state.ReturnedPosts, totalText, pagesText, errorText);
    }

    private async Task EnsureLocalGalleryFileIndexForSearchAsync()
    {
        try
        {
            await EnsureLocalGalleryFileIndexAsync();
        }
        catch (Exception exception)
        {
            _view.GalleryFooterLabel.Text =
                string.Format(Strings.Status_GalleryLocalIndexUnavailable, exception.Message);
        }
    }

    private async Task SearchGalleryAsync(bool resetPage, int? fallbackPage = null)
    {
        if (_gallerySearchInProgress)
            return;
        if (_downloadAllPresenter.IsRunning &&
            !_downloadAllPresenter.IsStartingDiscovery &&
            !_downloadAllPresenter.IsNavigating)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_GalleryStopDownloadAllFirst;
            return;
        }

        var selectedProviders = GetSelectedGalleryProviders();
        if (selectedProviders.Count == 0)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_GallerySelectSource;
            return;
        }

        var pinterestSelected = selectedProviders.Any(provider =>
            provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase));
        if (pinterestSelected && selectedProviders.Count > 1)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_GalleryPinterestBoardAlone;
            return;
        }
        var pinterestQuery = _criteria.WithAdvancedQuery(_view.GallerySearchBox.Text).BuildQuery();
        if (pinterestSelected && !pinterestQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(term => term.StartsWith("board_id:", StringComparison.OrdinalIgnoreCase)))
        {
            _view.GalleryStatusLabel.Text = Strings.Status_GalleryPinterestSearchDisabled;
            return;
        }

        if (!_downloadAllPresenter.IsRunning)
            _downloadAllPresenter.SearchCancellationRequested = false;
        _galleryPage = _browserNavigation.BeginSearch(resetPage);

        _criteria = _criteria.WithAdvancedQuery(_view.GallerySearchBox.Text);
        ResetGalleryResultsPipeline();
        _gallerySearchInProgress = true;
        UpdateGalleryLoadingPauseButton();
        SetGallerySearchUiState(isLoading: true);
        InitializeLiveGallerySourceProgress(selectedProviders);
        _view.GalleryStatusLabel.Text = string.Format(Strings.Status_GalleryPreparingSearch, selectedProviders.Count);

        _gallerySearchCancellation?.Cancel();
        _gallerySearchCancellation?.Dispose();
        _gallerySearchCancellation = new CancellationTokenSource();
        using var linkedCancellation = _downloadAllPresenter.IsRunning &&
                                       _downloadAllPresenter.CancellationToken is { } downloadAllToken
            ? CancellationTokenSource.CreateLinkedTokenSource(
                _gallerySearchCancellation.Token, downloadAllToken)
            : null;
        var token = linkedCancellation?.Token ?? _gallerySearchCancellation.Token;

        try
        {
            // Destination indexing can inspect thousands of image headers. It is useful
            // for local-file badges, but must never delay the remote gallery search.
            _ = EnsureLocalGalleryFileIndexForSearchAsync();
            var pageSize = (int)_view.GalleryPageSizeSlider.Value;
            var options = new GallerySearchOptions(
                _galleryPage,
                pageSize,
                GallerySearchSafetyPageLimit,
                GallerySearchPageConcurrency)
            {
                PageLimit = _downloadAllPresenter.IsRunning && _downloadAllPresenter.PageLimit > 0
                    ? _downloadAllPresenter.PageLimit
                    : null,
                ImageLimit = _downloadAllPresenter.IsRunning && _downloadAllPresenter.ImageLimit > 0
                    ? _downloadAllPresenter.ImageLimit
                    : null,
                NavigateOnly = _downloadAllPresenter.IsNavigating
            };

            var callbacks = new GallerySearchCallbacks
            {
                WaitWhilePaused = cancellationToken =>
                    new ValueTask(_galleryLoadingPauseGate.WaitAsync(cancellationToken)),
                OnProgress = UpdateLiveGallerySourceProgress,
                OnPageCompleted = UpdateLiveGalleryPageProgress,
                OnPageMerged = (page, _, _) =>
                {
                    OnGalleryPageMerged(page, pageSize);
                    return ValueTask.CompletedTask;
                },
                OnPostDiscovered = (post, page, cancellationToken) =>
                    OnGalleryPostDiscoveredAsync(post, page, cancellationToken),
                HasReachedImageLimit = () => _downloadAllPresenter.HasReachedImageLimit
            };

            var outcome = await _searchService.SearchAsync(
                selectedProviders, _criteria, options, callbacks, token);
            ApplyGallerySearchOutcome(outcome, selectedProviders);
        }
        catch (OperationCanceledException)
        {
            // Download all was paused/stopped, or a new search replaced this one.
            if (!_downloadAllRunning)
                _view.GalleryStatusLabel.Text = Strings.Status_GallerySearchCanceled;
        }
        catch (Exception ex)
        {
            _downloadAllPresenter.MarkDiscoveryFailed();
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_GallerySearchFailed, ex.Message);
            if (!resetPage && fallbackPage.HasValue)
                _galleryPage = fallbackPage.Value;
            _view.GalleryPageLabel.Text = $"Page {_galleryPage}";
        }
        finally
        {
            _gallerySearchInProgress = false;
            _downloadAllPresenter.CompleteDiscoveryAfterSearch();
            SetGallerySearchUiState(isLoading: false);
            UpdateGalleryLoadingPauseButton();
        }
    }

    private void ResetGalleryResultsPipeline()
    {
        // A preview request belongs to the previous result selection. Prevent it from
        // completing after a new search and replacing the next search's selected preview.
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryPreviewCancellation = null;
        _galleryPreviewBitmap?.Dispose();
        _galleryPreviewBitmap = null;
        _view.GalleryPreviewImage.Source = null;
        _view.GalleryPreviewErrorLabel.Text = string.Empty;
        _view.GalleryPreviewDetailsLabel.Text = string.Empty;
        _view.GallerySelectedPostLabel.Text = Strings.Main_SelectAnImageToPreview;
        _localTagsPresenter.Reset();

        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailsCancellation?.Dispose();
        _galleryThumbnailsCancellation = new CancellationTokenSource();
        _galleryThumbnailGeneration++;
        _galleryThumbnailBatchLoading = false;
        _galleryThumbnailRestoreLoading = false;
        _galleryThumbnailsSuppressedForLargeResult = false;
        _galleryThumbnailItems = [];
        _galleryThumbnailNextIndex = 0;
        Interlocked.Exchange(ref _galleryThumbnailLoadedCount, 0);
        Interlocked.Exchange(ref _galleryThumbnailErrorCount, 0);
        Interlocked.Exchange(ref _galleryThumbnailSettledCount, 0);
        _galleryThumbnailBitmapCache.Clear();
        foreach (var oldItem in _galleryDiscoveredPosts)
        {
            oldItem.PropertyChanged -= OnGalleryPostPreviewPropertyChanged;
            oldItem.Dispose();
        }
        _galleryDiscoveredPosts.Clear();
        _galleryPosts.Clear();
    }

    private void OnGalleryPageMerged(GallerySearchPage page, int pageSize)
    {
        if (!_galleryThumbnailsSuppressedForLargeResult && page.Page == 1)
        {
            var estimatedTotal = page.TotalCount ??
                (page.TotalPages is int totalPages ? (long)totalPages * pageSize : 0);
            if (_thumbnailScheduler.ShouldSuppressForLargeResult(
                    _view.GalleryLargeResultThumbnailsCheckBox.IsChecked == true,
                    estimatedTotal,
                    _galleryPosts.Count,
                    page.Posts.Count))
            {
                SuppressGalleryThumbnailsForLargeResult(
                    Math.Max(estimatedTotal, _galleryPosts.Count + page.Posts.Count));
            }
        }

        UpdateGalleryThumbnailCounters();
        if (_galleryRestoreThumbnailCursor is null &&
            _view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true &&
            !_galleryThumbnailBatchLoading &&
            _galleryThumbnailNextIndex < _galleryThumbnailItems.Count)
            _ = LoadNextGalleryThumbnailBatchAsync();
        SaveGalleryBrowserState();
    }

    private async ValueTask OnGalleryPostDiscoveredAsync(
        GalleryPost post, int page, CancellationToken cancellationToken)
    {
        var preview = new GalleryPostPreview(post, page);
        ApplyLocalGalleryFile(preview);
        preview.PropertyChanged += OnGalleryPostPreviewPropertyChanged;
        _galleryDiscoveredPosts.Add(preview);
        _ = _localTagsPresenter.LoadKnownTagsForDiscoveredPostAsync(preview);

        // The filter is read for every post, not captured when the network search starts.
        // This lets tags added mid-search affect both already loaded and future results.
        if (GalleryPostTagFilter.Matches(post, preview.LocalTags, _criteria.IncludedTags, _criteria.ExcludedTags))
        {
            _galleryPosts.Add(preview);
            _galleryThumbnailItems.Add(preview);
            if (_liveGallerySourceProgress.TryGetValue(post.SourceId, out var sourceProgress))
            {
                sourceProgress.LoadedPosts++;
                sourceProgress.Details.Text = BuildLiveGallerySourceDetails(sourceProgress);
            }

            // OnPageMerged runs before individual posts are added. Start thumbnail work
            // after the first visible item enters the collection.
            if (_view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true &&
                !_galleryThumbnailsSuppressedForLargeResult &&
                !_galleryThumbnailBatchLoading &&
                !_galleryThumbnailRestoreLoading)
            {
                _ = LoadNextGalleryThumbnailBatchAsync();
            }
            else if (!_galleryThumbnailsSuppressedForLargeResult &&
                     _view.GalleryBackgroundThumbnailsCheckBox.IsChecked != true)
            {
                _ = RestoreVisibleGalleryThumbnailWindowAsync();
            }

            await _downloadAllPresenter.QueueDiscoveredAsync(preview, page);
        }

        if (!_downloadAllRunning)
            _view.GalleryDownloadAllPagesButton.IsEnabled = true;
    }

    private void ApplyGallerySearchOutcome(
        GallerySearchOutcome outcome,
        IReadOnlyList<IGallerySourceProvider> selectedProviders)
    {
        _browserNavigation.ApplySearchOutcome(outcome.Page, outcome.HasMore);
        _view.GallerySourceStatsPanel.Children.Clear();
        _liveGallerySourceProgress.Clear();
        foreach (var (page, index) in outcome.Sources.Select((value, index) => (value, index)))
        {
            var provider = index < selectedProviders.Count
                ? selectedProviders[index]
                : selectedProviders[0];
            var imageCount = page.TotalCount.HasValue
                ? $"{(page.IsTotalCountExact ? string.Empty : "≈")}{page.TotalCount.Value:N0} images"
                : "image total unknown";
            var pageCount = !_downloadAllPresenter.IsNavigating
                ? $"{page.PostCount:N0} posts loaded"
                : page.TotalPages.HasValue
                    ? $"page {_galleryPage:N0} of {(page.IsTotalCountExact ? string.Empty : "≈")}{page.TotalPages.Value:N0}"
                    : page.HasMore
                        ? $"page {_galleryPage:N0} · more pages available, total unknown"
                        : $"page {_galleryPage:N0} · last page reached, total unknown";
            var row = new Border
            {
                Background = AppThemeManager.GetBrush("ElevatedSurfaceBrush", "#202329"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 5),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = provider.DisplayName,
                            FontWeight = FontWeight.SemiBold,
                            FontSize = 10,
                            Foreground = AppThemeManager.GetBrush("PrimaryTextBrush", "#E8EAF0")
                        },
                        new TextBlock
                        {
                            Text = $"{imageCount} · {pageCount}",
                            FontSize = 10,
                            Foreground = AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC"),
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock
                        {
                            Text = string.Join(Environment.NewLine, page.IncompleteReasons),
                            IsVisible = page.IncompleteReasons.Count > 0,
                            FontSize = 9,
                            Foreground = AppThemeManager.GetBrush("WarningBrush", "#F0A35A"),
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                }
            };
            _view.GallerySourceStatsPanel.Children.Add(row);
        }

        var knownTotals = outcome.KnownTotals;
        var countSummary = outcome.CombinedExactTotal.HasValue
            ? $"{outcome.CombinedExactTotal.Value:N0} exact images across selected sources"
            : knownTotals.Count > 0
                ? "Some source totals are estimates or unavailable"
                : "Source totals unavailable";

        var completeGalleryLoaded = !_downloadAllPresenter.IsNavigating && outcome.IncompleteReasons.Count == 0;
        _view.GalleryPageLabel.Text = completeGalleryLoaded
            ? "All pages loaded"
            : outcome.IncompleteReasons.Count > 0
                ? "Partial results · inspect source details"
                : $"Page {_galleryPage}";
        _view.GalleryMetadataLabel.Text =
            $"{_galleryPosts.Count:N0} posts shown · {countSummary}\nQuery: {(string.IsNullOrWhiteSpace(outcome.Query) ? "(all)" : outcome.Query)}";
        UpdateGalleryThumbnailCounters();
        _view.GalleryStatusLabel.Text = completeGalleryLoaded
            ? $"Loaded {_galleryPosts.Count:N0} results from {selectedProviders.Count} source(s)"
            : $"Page {_galleryPage} · {_galleryPosts.Count} results from {selectedProviders.Count} source(s)";
        _view.GalleryResultsList.SelectedIndex = _galleryPosts.Count > 0 ? 0 : -1;

        // Keep the search-scoped token alive: the new gallery prefetch pipeline
        // must use the token created at search start, not an already-cancelled one.
        _galleryThumbnailNextIndex = _galleryThumbnailsSuppressedForLargeResult
            ? _galleryThumbnailItems.Count
            : _galleryRestoreThumbnailCursor.HasValue
                ? Math.Clamp(_galleryRestoreThumbnailCursor.Value, 0, _galleryThumbnailItems.Count)
                : 0;
        _galleryRestoreThumbnailCursor = null;
        if (_isRestoringGallerySession)
        {
            Interlocked.Exchange(ref _galleryThumbnailLoadedCount,
                Math.Clamp(_galleryBrowserState.LoadedThumbnailCount, 0, _galleryThumbnailItems.Count));
            Interlocked.Exchange(ref _galleryThumbnailErrorCount,
                Math.Clamp(_galleryBrowserState.ThumbnailErrorCount, 0, _galleryThumbnailItems.Count));
            for (var i = 0; i < _galleryThumbnailNextIndex; i++)
                _galleryThumbnailItems[i].ThumbnailLoaded = true;
            _isRestoringGallerySession = false;
        }
        _galleryThumbnailSettledCount = _galleryThumbnailItems.Count(
            item => item.ThumbnailLoaded || item.ThumbnailFailed);
        UpdateGalleryThumbnailCounters();

        var finalSearchStatus = outcome.IncompleteReasons.Count == 0
            ? $"Loaded {_galleryPosts.Count:N0} results from {selectedProviders.Count} source(s)"
            : $"Loaded {_galleryPosts.Count:N0} results, but some sources may be incomplete: {string.Join("; ", outcome.IncompleteReasons)}";
        _view.GalleryStatusLabel.Text = _galleryThumbnailsSuppressedForLargeResult
            ? $"{finalSearchStatus} · thumbnails disabled for large gallery"
            : finalSearchStatus;
        if (!_galleryThumbnailsSuppressedForLargeResult &&
            _view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true &&
            _galleryPosts.Count > 0)
            _ = LoadNextGalleryThumbnailBatchAsync();
    }

}