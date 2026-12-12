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
        public string RequestStatus { get; set; } = "Waiting for first page response";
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
                Text = "Waiting for provider response · total unknown",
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

        state.RequestStatus = $"Requesting pages {progress.FirstPage:N0}–{progress.LastPage:N0}";
        state.Details.Text = BuildLiveGallerySourceDetails(state);
        _view.GalleryStatusLabel.Text =
            $"Loading {progress.DisplayName} · pages {progress.FirstPage:N0}–{progress.LastPage:N0} · {progress.CollectedPosts:N0} posts merged";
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
            state.LastError = $"Page {progress.Page}: {progress.Error}";
            state.RequestStatus = "Page request failed";
        }
        else
        {
            state.RequestStatus =
                $"Batch responses {progress.PagesCompletedInBatch}/{progress.PagesInBatch} · last page {progress.Page}";
            if (!progress.HasMore && progress.TotalPages is null)
                state.TotalPages ??= progress.Page;
        }

        state.Details.Text = BuildLiveGallerySourceDetails(state);
        var totalText = state.TotalCount.HasValue
            ? $"{(state.IsTotalCountExact ? string.Empty : "≈")}{state.TotalCount.Value:N0} images"
            : "total unknown";
        var pagesText = state.TotalPages.HasValue ? $"{state.TotalPages.Value:N0} pages" : "page count unknown";
        _view.GalleryStatusLabel.Text =
            $"{progress.DisplayName} · pages received {state.PagesReceived:N0} · {state.LoadedPosts:N0} posts added · {totalText} · {pagesText}" +
            (progress.Error is null ? string.Empty : $" · {state.LastError}");
    }

    private static string BuildLiveGallerySourceDetails(LiveGallerySourceProgress state)
    {
        var totalText = state.TotalCount.HasValue
            ? $"{(state.IsTotalCountExact ? string.Empty : "≈")}{state.TotalCount.Value:N0} images"
            : "total unknown";
        var pagesText = state.TotalPages.HasValue ? $"{state.TotalPages.Value:N0} pages" : "page count unknown";
        var errorText = state.LastError is null ? string.Empty : $" · {state.LastError}";
        return $"{state.RequestStatus} · received pages {state.PagesReceived:N0} · " +
               $"{state.LoadedPosts:N0} added / {state.ReturnedPosts:N0} returned · {totalText} · {pagesText}{errorText}";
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
                $"Local destination index unavailable: {exception.Message}";
        }
    }

    private async Task LoadGalleryQueueAsync()
    {
        try
        {
            var loadResult = await _galleryQueueViewModel.LoadAsync();
            if (loadResult.IsFailure)
            {
                _view.GalleryStatusLabel.Text = $"Queue restore failed: {loadResult.Error!.Message}";
                return;
            }

            _isApplyingQueueOrder = true;
            _view.GalleryQueueOrderComboBox.SelectedIndex = _galleryQueueViewModel.QueueOrder switch
            {
                GalleryDownloadOrder.NewestFirst => 1,
                GalleryDownloadOrder.PostIdAscending => 2,
                GalleryDownloadOrder.PostIdDescending => 3,
                _ => 0
            };
            _isApplyingQueueOrder = false;
            RefreshGalleryQueueView();
        }
        catch (Exception ex)
        {
            _isApplyingQueueOrder = false;
            _view.GalleryStatusLabel.Text = $"Queue restore failed: {ex.Message}";
        }
    }

    private async Task SearchGalleryAsync(bool resetPage, int? fallbackPage = null)
    {
        if (_gallerySearchInProgress)
            return;
        if (_downloadAllRunning && !_downloadAllStartingDiscovery && !_downloadAllNavigating)
        {
            _view.GalleryStatusLabel.Text = "Stop Download all before changing the search or page";
            return;
        }

        var selectedProviders = GetSelectedGalleryProviders();
        if (selectedProviders.Count == 0)
        {
            _view.GalleryStatusLabel.Text = "Select at least one gallery source";
            return;
        }

        var pinterestSelected = selectedProviders.Any(provider =>
            provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase));
        if (pinterestSelected && selectedProviders.Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Pinterest Board loading must run by itself because board_id is a provider-specific query.";
            return;
        }
        var pinterestQuery = _criteria.WithAdvancedQuery(_view.GallerySearchBox.Text).BuildQuery();
        if (pinterestSelected && !pinterestQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(term => term.StartsWith("board_id:", StringComparison.OrdinalIgnoreCase)))
        {
            _view.GalleryStatusLabel.Text = "Pinterest text search is not enabled yet. Enter board_id:<numeric-board-id> in the query.";
            return;
        }

        if (!_downloadAllRunning)
            _downloadAllSearchCancellationRequested = false;
        _galleryPage = _browserNavigation.BeginSearch(resetPage);

        _criteria = _criteria.WithAdvancedQuery(_view.GallerySearchBox.Text);
        ResetGalleryResultsPipeline();
        _gallerySearchInProgress = true;
        UpdateGalleryLoadingPauseButton();
        SetGallerySearchUiState(isLoading: true);
        InitializeLiveGallerySourceProgress(selectedProviders);
        _view.GalleryStatusLabel.Text = $"Preparing search across {selectedProviders.Count} source(s)…";

        _gallerySearchCancellation?.Cancel();
        _gallerySearchCancellation?.Dispose();
        _gallerySearchCancellation = new CancellationTokenSource();
        using var linkedCancellation = _downloadAllRunning && _downloadAllCancellation is { } downloadAllToken
            ? CancellationTokenSource.CreateLinkedTokenSource(
                _gallerySearchCancellation.Token, downloadAllToken.Token)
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
                PageLimit = _downloadAllRunning && _downloadAllPageLimit > 0 ? _downloadAllPageLimit : null,
                ImageLimit = _downloadAllRunning && _downloadAllImageLimit > 0 ? _downloadAllImageLimit : null,
                NavigateOnly = _downloadAllNavigating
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
                HasReachedImageLimit = () => _downloadAllRunning &&
                    _downloadAllImageLimit > 0 &&
                    _downloadAllRun is { } run &&
                    run.Total >= _downloadAllImageLimit
            };

            var outcome = await _searchService.SearchAsync(
                selectedProviders, _criteria, options, callbacks, token);
            ApplyGallerySearchOutcome(outcome, selectedProviders);
        }
        catch (OperationCanceledException)
        {
            // Download all was paused/stopped, or a new search replaced this one.
            if (!_downloadAllRunning)
                _view.GalleryStatusLabel.Text = "Gallery search canceled.";
        }
        catch (Exception ex)
        {
            if (_downloadAllRun is not null)
                _downloadAllDiscoveryFailed = true;
            _view.GalleryStatusLabel.Text = $"Search failed: {ex.Message}";
            if (!resetPage && fallbackPage.HasValue)
                _galleryPage = fallbackPage.Value;
            _view.GalleryPageLabel.Text = $"Page {_galleryPage}";
        }
        finally
        {
            _gallerySearchInProgress = false;
            if (!_downloadAllSeedingExistingPosts)
                _downloadAllRun?.CompleteDiscovery(failed: _downloadAllDiscoveryFailed);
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
        _view.GallerySelectedPostLabel.Text = "Select an image to preview";
        _galleryLocalTagsCancellation?.Cancel();
        _galleryLocalTagsCancellation?.Dispose();
        _galleryLocalTagsCancellation = null;
        _galleryLocalTagSuggestionsCancellation?.Cancel();
        _selectedGalleryTagAssetId = null;
        _selectedGalleryTagsPreview = null;
        _view.GalleryLocalTagsPanel.Children.Clear();
        SetGalleryLocalTagEditorEnabled(false);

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
        _ = LoadKnownLocalTagsForDiscoveredPostAsync(preview);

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

            if (_downloadAllRun is not null)
                await QueueDiscoveredDownloadAsync(preview, page);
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
            var pageCount = !_downloadAllNavigating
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

        var completeGalleryLoaded = !_downloadAllNavigating && outcome.IncompleteReasons.Count == 0;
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

    private void ToggleGalleryLoadingPause()
    {
        if (_galleryLoadingPauseGate.IsPaused)
        {
            _galleryLoadingPauseGate.Resume();
            _view.GalleryStatusLabel.Text = "Resuming gallery page and thumbnail loading…";
        }
        else
        {
            _galleryLoadingPauseGate.Pause();
            _view.GalleryStatusLabel.Text =
                "Gallery loading paused · current page/batch will finish, then workers wait";
        }

        SaveGalleryBrowserState();
        UpdateGalleryLoadingPauseButton();
    }

    private void UpdateGalleryLoadingPauseButton()
    {
        if (_view.GalleryLoadingPauseButton is null)
            return;
        var isActive = _gallerySearchInProgress || _galleryThumbnailBatchLoading ||
                       _galleryThumbnailRestoreLoading;
        _view.GalleryLoadingPauseButton.IsEnabled = isActive || _galleryLoadingPauseGate.IsPaused;
        _view.GalleryLoadingPauseButton.Content = _galleryLoadingPauseGate.IsPaused
            ? "Resume loading"
            : "Pause loading";
    }

    private void SetGallerySearchUiState(bool isLoading)
    {
        _view.GallerySearchProgressBar.IsVisible = isLoading;
        _view.GallerySearchProgressBar.IsIndeterminate = isLoading;
        _view.GallerySearchButton.IsEnabled = !_downloadAllRunning;
        _view.GallerySearchButton.Content = isLoading ? "Apply filters" : "Search";
        _view.GalleryDownloadCurrentButton.IsEnabled = !isLoading && !_downloadAllRunning;
        _view.GalleryDownloadAllButton.IsEnabled = !isLoading && !_downloadAllRunning;
        // Keep the button active during Download all's internal page transition so it can be paused.
        _view.GalleryDownloadAllPagesButton.IsEnabled =
            !isLoading || _downloadAllRunning || _galleryPosts.Count > 0;
        UpdateGalleryQueueControlState();
        UpdateGalleryLoadingPauseButton();
    }

    private void UpdateGalleryQueueControlState()
    {
        var hasPendingItems = _galleryQueueViewModel.Items.Any(item =>
            item.Status is GalleryDownloadStatus.Pending
                or GalleryDownloadStatus.Downloading);

        _view.GalleryQueuePauseButton.IsEnabled = _galleryDownloadRunning;
        _view.GalleryQueueResumeButton.IsEnabled =
            hasPendingItems && !_galleryDownloadRunning && !_gallerySearchInProgress && !_downloadAllRunning;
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
            _view.GalleryStatusLabel.Text = "Stop Download all before resetting the gallery";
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
                _view.GalleryStatusLabel.Text = "Filter updated · it will be applied as the first posts arrive";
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
            _view.GallerySelectedPostLabel.Text = "Select an image to preview";
            _view.GalleryPreviewDetailsLabel.Text = string.Empty;
            _view.GalleryPreviewTagsPanel.Children.Clear();
            _view.GalleryLocalTagsPanel.Children.Clear();
            _galleryLocalTagsCancellation?.Cancel();
            _galleryLocalTagsCancellation?.Dispose();
            _galleryLocalTagsCancellation = null;
            _galleryLocalTagSuggestionsCancellation?.Cancel();
            _selectedGalleryTagAssetId = null;
            _selectedGalleryTagsPreview = null;
            SetGalleryLocalTagEditorEnabled(false);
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

    private void SaveGalleryBrowserState()
    {
        var state = _services.BrowserSession.Capture(
            _browserNavigation.SelectedSourceIds,
            _criteria,
            _view.GallerySearchBox.Text,
            _galleryPage,
            _galleryThumbnailNextIndex,
            _galleryResultsScrollViewer?.Offset.Y ?? _galleryBrowserState.ScrollOffset,
            _view.GalleryLargeResultThumbnailsCheckBox.IsChecked == true,
            _view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true,
            GetGalleryThumbnailConcurrency(),
            _galleryLoadingPauseGate.IsPaused,
            Volatile.Read(ref _galleryThumbnailLoadedCount),
            Volatile.Read(ref _galleryThumbnailErrorCount));

        _galleryBrowserState = state;
        try
        {
            _services.BrowserSession.Save(state);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _view.GalleryStatusLabel.Text = $"Could not save gallery session: {exception.Message}";
        }
    }

    private async Task RestoreGalleryBrowserSessionAsync()
    {
        var state = _galleryBrowserState;
        if (!_services.BrowserSession.HasRestorableSearch(state))
            return;

        _criteria = _services.BrowserSession.CreateSearchCriteria(state);
        _view.GallerySearchBox.Text = state.AdvancedQuery;
        _galleryPage = Math.Max(1, state.Page);
        _galleryRestoreThumbnailCursor = Math.Max(0, state.ThumbnailNextIndex);
        _galleryRestoreScrollOffset = Math.Max(0, state.ScrollOffset);
        _isRestoringGallerySession = true;
        RenderGallerySelectedTags();

        await SearchGalleryAsync(false);

        if (_galleryResultsScrollViewer is not null)
            _galleryResultsScrollViewer.Offset = new Vector(
                _galleryResultsScrollViewer.Offset.X, _galleryRestoreScrollOffset);

        if (_view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true)
            _ = LoadNextGalleryThumbnailBatchAsync();
        else
            await RestoreVisibleGalleryThumbnailWindowAsync();

        UpdateGalleryThumbnailCounters();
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

    private void SyncGallerySelectionFromList()
    {
        if (_isSyncingGallerySelection)
            return;
        _isSyncingGallerySelection = true;
        try
        {
            var selected = _view.GalleryResultsList.SelectedItems?
                .OfType<GalleryPostPreview>()
                .ToHashSet() ?? [];
            foreach (var item in _galleryPosts)
                item.IsSelected = selected.Contains(item);
        }
        finally
        {
            _isSyncingGallerySelection = false;
        }
    }

    private void OnGalleryPostPreviewPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_isSyncingGallerySelection || e.PropertyName != nameof(GalleryPostPreview.IsSelected) ||
            sender is not GalleryPostPreview item || _view.GalleryResultsList.SelectedItems is not { } selectedItems)
            return;

        _isSyncingGallerySelection = true;
        try
        {
            if (item.IsSelected)
            {
                if (!selectedItems.Contains(item))
                    selectedItems.Add(item);
            }
            else if (selectedItems.Contains(item))
            {
                selectedItems.Remove(item);
            }
        }
        finally
        {
            _isSyncingGallerySelection = false;
        }
    }

    private async Task ChooseGalleryDestinationAsync()
    {
        var path = await _pickFolder("Choose gallery download folder");
        if (string.IsNullOrWhiteSpace(path))
            return;
        _galleryDestination = path;
        PersistGalleryDestination(path);
        _view.GalleryDestinationButton.Content =
            Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        _view.XBrowserDestinationLabel.Text = path;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        _view.GalleryStatusLabel.Text =
            $"Download folder indexed · {_localGalleryFileIndex.Count:N0} local images";
    }

    private async Task<bool> EnsureGalleryDestinationAsync()
    {
        if (!string.IsNullOrWhiteSpace(_galleryDestination))
            return true;
        await ChooseGalleryDestinationAsync();
        return !string.IsNullOrWhiteSpace(_galleryDestination);
    }

    private async Task EnsureLocalGalleryFileIndexAsync(bool forceRefresh = false, bool reloadThumbnails = false)
    {
        var directory = _galleryDestination;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return;

        if (!forceRefresh &&
            string.Equals(_localGalleryIndexedDirectory, directory, StringComparison.OrdinalIgnoreCase))
            return;

        if (!forceRefresh &&
            string.Equals(_localGalleryIndexBuildingDirectory, directory, StringComparison.OrdinalIgnoreCase))
        {
            await _localGalleryIndexRefreshTask;
            return;
        }

        _localGalleryIndexBuildingDirectory = directory;
        var refreshTask = Task.Run(() => _services.LocalGalleryFileIndexFactory.Build(directory));
        _localGalleryIndexRefreshTask = refreshTask;
        try
        {
            var index = await refreshTask;
            // A forced refresh can supersede an earlier build for the same destination.
            if (!ReferenceEquals(_localGalleryIndexRefreshTask, refreshTask) ||
                !string.Equals(_galleryDestination, directory, StringComparison.OrdinalIgnoreCase))
                return;

            var previousLocalPaths = _galleryPosts
                .Select(preview => (Preview: preview, LocalFilePath: preview.LocalFilePath))
                .ToArray();
            _localGalleryFileIndex = index;
            _localGalleryIndexedDirectory = directory;
            foreach (var preview in _galleryPosts)
                ApplyLocalGalleryFile(preview);
            var localAssignmentsChanged = previousLocalPaths.Any(previous =>
                !string.Equals(previous.LocalFilePath, previous.Preview.LocalFilePath,
                    StringComparison.OrdinalIgnoreCase));
            if (reloadThumbnails && localAssignmentsChanged)
                RestartGalleryThumbnailPipeline();
        }
        finally
        {
            if (ReferenceEquals(_localGalleryIndexRefreshTask, refreshTask))
                _localGalleryIndexBuildingDirectory = null;
        }
    }

    private void ApplyLocalGalleryFile(GalleryPostPreview preview)
    {
        if (_localGalleryFileIndex.TryGet(preview.Post.SourceId, preview.Post.Id, out var file))
        {
            preview.SetLocalFile(file);
            preview.SetDownloadState(
                file.IsSample ? GalleryDownloadState.ReducedQuality : GalleryDownloadState.Done,
                message: file.IsSample ? "Local sample file · original is not present" : "Already downloaded · using local file");
        }
        else
        {
            var hadLocalFile = preview.HasLocalFile;
            preview.SetLocalFile(null);
            if (hadLocalFile)
                preview.SetDownloadState(GalleryDownloadState.None);
        }
    }

    private void InvalidateLocalGalleryFile(GalleryPostPreview preview)
    {
        var stem = $"{preview.Post.SourceId}_{preview.Post.Id}";
        _localGalleryFileIndex.Remove(preview.Post.SourceId, preview.Post.Id);
        _downloadAllRun?.RemoveExistingTarget(stem);
        _downloadAllRun?.RemoveExistingTarget(stem + GalleryFileNaming.SampleSuffix);
        preview.SetLocalFile(null);
        preview.SetDownloadState(GalleryDownloadState.None);
    }

    private void PersistGalleryDestination(string path)
    {
        _downloadAllSettings.Destination = path;
        SaveDownloadAllSettings();
    }

    private async Task ShowGalleryPostAsync()
    {
        if (_view.GalleryResultsList.SelectedItem is not GalleryPostPreview selected)
            return;
        _galleryThumbnailBitmapCache.Touch(selected);
        var post = selected.Post;
        _view.GallerySelectedPostLabel.Text =
            $"{post.SourceId} · Post #{post.Id}" +
            (post.Rating is null ? string.Empty : $" · Rating {post.Rating}");
        _view.GalleryPreviewDetailsLabel.Text =
            $"{post.DimensionsText} · {post.FileExtension.ToUpperInvariant()} · {post.FileSizeText}";
        RenderGalleryPostTags(post);
        _ = LoadGalleryLocalTagsAsync(selected);
        _view.GalleryPreviewErrorLabel.Text = "Loading preview…";
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryPreviewCancellation = new CancellationTokenSource();
        var token = _galleryPreviewCancellation.Token;
        _view.GalleryPreviewImage.Source = null;
        _galleryPreviewBitmap?.Dispose();
        _galleryPreviewBitmap = null;

        if (selected.LocalFilePath is { } localPreviewPath)
        {
            if (!File.Exists(localPreviewPath))
            {
                InvalidateLocalGalleryFile(selected);
            }
            else
            {
                try
                {
                    var localBitmap = await Task.Run(() =>
                    {
                        using var localStream = File.OpenRead(localPreviewPath);
                        return SkiaPreviewBitmapFactory.Create(SkiaGalleryThumbnailRenderer.DecodePreview(localStream, 1400, 1400));
                    }, token);
                    if (token.IsCancellationRequested)
                    {
                        localBitmap.Dispose();
                        return;
                    }
                    _galleryPreviewBitmap = localBitmap;
                    _view.GalleryPreviewImage.Source = localBitmap;
                    _view.GalleryPreviewErrorLabel.Text = string.Empty;
                    var localInfo = new FileInfo(localPreviewPath);
                    _view.GalleryPreviewDetailsLabel.Text =
                        $"{post.Width?.ToString() ?? localBitmap.PixelSize.Width.ToString("N0")} × {post.Height?.ToString() ?? localBitmap.PixelSize.Height.ToString("N0")} · " +
                        $"{post.FileExtension.ToUpperInvariant()} · {DisplayFormat.Bytes(localInfo.Length)} local {(selected.LocalFileIsSample ? "sample" : "original")}";
                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // Fall through to the remote preview if the local file disappeared or cannot be decoded.
                    if (!File.Exists(localPreviewPath))
                        InvalidateLocalGalleryFile(selected);
                }
            }
        }

        var candidates = new[] { post.PreviewUrl, post.FileUrl }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase);
        Exception? lastError = null;
        foreach (var url in candidates)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var mediaUri) ||
                    mediaUri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("The provider returned an invalid or non-HTTPS media URL.");

                byte[] bytes;
                if (_galleryThumbnailCache.TryGet(url, out var cachedBytes))
                {
                    bytes = cachedBytes;
                }
                else
                {
                    await using var requestPermit =
                        await _galleryQueueViewModel.AcquireProviderRequestAsync(post.SourceId, token);
                    var provider = _galleryProviders.GetRequired(post.SourceId);
                    await using var input = string.Equals(url, post.FileUrl, StringComparison.OrdinalIgnoreCase)
                        ? await provider.OpenViewerReadAsync(post, 0, token)
                        : await provider.OpenReadAsync(mediaUri, token);
                    bytes = await ReadGalleryImageBytesAsync(input, 32 * 1024 * 1024, token);
                    if (LooksLikeHtmlResponse(bytes))
                        throw new InvalidDataException(
                            "The server returned HTML instead of an image (possible hotlink protection or access challenge).");
                    if (bytes.Length <= 512 * 1024)
                        _galleryThumbnailCache.Set(url, bytes, bytes.Length);
                }

                using var memory = new MemoryStream(bytes, writable: false);
                var bitmap = await Task.Run(() =>
                    SkiaPreviewBitmapFactory.Create(SkiaGalleryThumbnailRenderer.DecodePreview(memory, 1600, 1600)), token);
                if (token.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }
                _galleryQueueViewModel.ReportProviderRequestSuccess(post.SourceId);
                _galleryPreviewBitmap = bitmap;
                _view.GalleryPreviewImage.Source = bitmap;
                _view.GalleryPreviewErrorLabel.Text = string.Empty;
                _view.GalleryPreviewDetailsLabel.Text =
                    $"{post.Width?.ToString() ?? "?"} × {post.Height?.ToString() ?? "?"} · {post.FileExtension.ToUpperInvariant()} · {DisplayFormat.Bytes(bytes.LongLength)} actual response · {post.FileSizeText} reported by source";
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (ex is HttpRequestException httpError && IsTransientGalleryHttpFailure(httpError))
                    _galleryQueueViewModel.ReportProviderRequestFailure(post.SourceId,
                        httpError.StatusCode == System.Net.HttpStatusCode.TooManyRequests);
                else if (ex is IOException or InvalidDataException)
                    _galleryQueueViewModel.ReportProviderRequestFailure(post.SourceId);
                lastError = new InvalidDataException($"{post.SourceId} #{post.Id}: {ex.Message}", ex);
            }
        }

        if (!token.IsCancellationRequested)
        {
            var reason = lastError?.Message ?? "No usable image URL";
            _view.GalleryPreviewErrorLabel.Text = $"Preview unavailable: {reason}";
            _view.GalleryPreviewDetailsLabel.Text =
                $"{post.SourceId} · #{post.Id} · {post.DimensionsText} · {post.FileExtension.ToUpperInvariant()} · {post.FileSizeText}";
            RenderGalleryPostTags(post);
            _view.GalleryStatusLabel.Text = $"Preview failed: {reason}";
        }
    }

    private void RenderGalleryPostTags(GalleryPost post)
    {
        _view.GalleryPreviewTagsPanel.Children.Clear();
        foreach (var tag in post.Tags
                     .Where(value => !string.IsNullOrWhiteSpace(value))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var alreadyIncluded = _criteria.IncludedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            var alreadyExcluded = _criteria.ExcludedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            var chip = new Button
            {
                Content = tag,
                Padding = new Thickness(7, 3),
                Margin = new Thickness(2),
                MinHeight = 25,
                FontSize = 10,
                Background = new SolidColorBrush(Color.Parse(
                    alreadyIncluded ? "#244A38" : alreadyExcluded ? "#4A292D" : "#303640")),
                Foreground = new SolidColorBrush(Color.Parse(
                    alreadyIncluded ? "#A7E3BC" : alreadyExcluded ? "#F0B8B8" : "#D8DDE7")),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5),
            };
            ToolTip.SetTip(chip, alreadyIncluded
                ? $"Already included: {tag}"
                : alreadyExcluded
                    ? $"Currently excluded: {tag}"
                    : $"Add '{tag}' to included search tags");
            chip.Click += (_, _) =>
            {
                AddGalleryTag(tag);
                RenderGalleryPostTags(post);
            };
            _view.GalleryPreviewTagsPanel.Children.Add(chip);
        }
    }

    private static bool IsTransientGalleryHttpFailure(HttpRequestException exception)
    {
        if (exception.StatusCode is null)
            return true;
        var statusCode = (int)exception.StatusCode.Value;
        return statusCode is 408 or 429 || statusCode >= 500;
    }

    private static async Task<byte[]> ReadGalleryImageBytesAsync(
        Stream input, int maximumBytes, CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > maximumBytes)
                throw new InvalidDataException($"Image response exceeds {maximumBytes / 1024 / 1024} MB.");
            await memory.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (memory.Length == 0)
            throw new InvalidDataException("The image server returned an empty response.");
        return memory.ToArray();
    }

    private static bool LooksLikeHtmlResponse(byte[] bytes)
    {
        var prefix = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 512))
            .TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return prefix.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("<", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("{", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("[", StringComparison.OrdinalIgnoreCase);
    }

    private async Task EnqueueSelectedGalleryPostAsync()
    {
        if (_gallerySearchInProgress)
        {
            _view.GalleryStatusLabel.Text = "Wait until the gallery finishes loading before starting downloads";
            return;
        }
        var selectedPreviews = _view.GalleryResultsList.SelectedItems?.OfType<GalleryPostPreview>().ToArray() ?? [];
        if (selectedPreviews.Length == 0 && _view.GalleryResultsList.SelectedItem is GalleryPostPreview current)
            selectedPreviews = [current];
        if (selectedPreviews.Length == 0)
        {
            _view.GalleryStatusLabel.Text = "Select one or more gallery posts";
            return;
        }
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync())
            return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        foreach (var preview in selectedPreviews)
            ApplyLocalGalleryFile(preview);
        var extensionAllowed = selectedPreviews.Where(preview => IsDownloadExtensionAllowed(preview.Post)).ToArray();
        var ignored = selectedPreviews.Length - extensionAllowed.Length;
        var missing = extensionAllowed.Where(preview => !preview.HasLocalFile)
            .Select(preview => preview.Post).ToArray();
        if (missing.Length == 0)
        {
            _view.GalleryStatusLabel.Text =
                $"No new downloads · {selectedPreviews.Length - ignored - missing.Length:N0} already local · {ignored:N0} ignored by extension filter";
            return;
        }
        var added = await _galleryQueueViewModel.EnqueueAsync(missing, _galleryDestination!);
        RefreshGalleryQueueView();
        _view.GalleryStatusLabel.Text =
            $"Queued {added:N0} images · {selectedPreviews.Length - ignored - missing.Length:N0} already local · {ignored:N0} ignored by extension filter";
        await ResumeGalleryDownloadsAsync();
    }
}
