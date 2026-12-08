using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.App.Configuration;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using System.Threading.Channels;

namespace PictureMobver.App;

public sealed partial class MainWindow
{
    private async Task LoadGalleryQueueAsync()
    {
        try
        {
            var loadResult = await _galleryQueueViewModel.LoadAsync();
            if (loadResult.IsFailure)
            {
                GalleryStatusLabel.Text = $"Queue restore failed: {loadResult.Error!.Message}";
                return;
            }

            _isApplyingQueueOrder = true;
            GalleryQueueOrderComboBox.SelectedIndex = _galleryQueueViewModel.QueueOrder switch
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
            GalleryStatusLabel.Text = $"Queue restore failed: {ex.Message}";
        }
    }

    private string BuildGalleryQuery()
    {
        var parts = new List<string>(_gallerySelectedTags);
        parts.AddRange(_galleryExcludedTags.Select(tag => $"-{tag}"));
        var advanced = GallerySearchBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(advanced))
            parts.AddRange(advanced.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return string.Join(' ', parts.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private async Task SearchGalleryAsync(bool resetPage, int? fallbackPage = null)
    {
        if (_gallerySearchInProgress) return;
        if (_downloadAllRunning && !_downloadAllStartingDiscovery && !_downloadAllNavigating)
        {
            GalleryStatusLabel.Text = "Stop Download all before changing the search or page";
            return;
        }
        var selectedProviders = GetSelectedGalleryProviders();
        if (selectedProviders.Count == 0)
        {
            GalleryStatusLabel.Text = "Select at least one gallery source";
            return;
        }
        if (!_downloadAllRunning)
            _downloadAllSearchCancellationRequested = false;
        if (resetPage) _galleryPage = 1;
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
        _galleryThumbnailViewportPrioritySeen.Clear();
        _gallerySearchInProgress = true;
        UpdateGalleryLoadingPauseButton();
        var livePostKeys = new HashSet<(string SourceId, long Id)>();
        _galleryThumbnailBitmapCache.Clear();
        foreach (var oldItem in _galleryPosts)
        {
            oldItem.PropertyChanged -= OnGalleryPostPreviewPropertyChanged;
            oldItem.Dispose();
        }
        _galleryPosts.Clear();
        _galleryThumbnailItems = [];
        SetGallerySearchUiState(isLoading: true);
        GalleryStatusLabel.Text = $"Loading all results from {selectedProviders.Count} source(s)…";
        try
        {
            await EnsureLocalGalleryFileIndexAsync();
            var query = BuildGalleryQuery();
            var pages = new List<GallerySearchPage>(selectedProviders.Count);
            var incompleteSources = new List<string>();
            var batchSize = (int)GalleryPageSizeSlider.Value;

            foreach (var provider in selectedProviders)
            {
                if (_downloadAllNavigating)
                {
                    // The background Download all workflow intentionally advances one page at a time.
                    GalleryStatusLabel.Text = $"Searching {provider.DisplayName} · page {_galleryPage}…";
                    pages.Add(await SearchGalleryPageWithRetriesAsync(
                        provider, new GallerySearchRequest(query, _galleryPage, batchSize)));
                    continue;
                }

                // Gelbooru limits a single search window on some deployments even when
                // the site contains more matching posts. Walk the result set in stable ID
                // ranges so searches larger than the server window are not silently truncated.
                const int gelbooruSearchWindowLimit = 8_400; // 42 HTML posts × 200 pages
                const int maxGelbooruCursorWindows = 100;
                var allProviderPosts = new List<GalleryPost>();
                var seenPostIds = new HashSet<long>();
                var cursorWindows = 0;
                GallerySearchPage? summaryMetadataPage = null;
                long estimatedCountAcrossWindows = 0;
                var allWindowsHaveEstimatedCount = true;
                var canUseGelbooruCursor = provider.SourceId.Equals("gelbooru", StringComparison.OrdinalIgnoreCase) &&
                    !query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Any(term => term.StartsWith("id:", StringComparison.OrdinalIgnoreCase));
                var activeQuery = canUseGelbooruCursor
                    ? $"{string.Join(' ', query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Where(term => !term.StartsWith("sort:", StringComparison.OrdinalIgnoreCase) &&
                                       !term.StartsWith("order:", StringComparison.OrdinalIgnoreCase)))} sort:id:desc"
                    : query;

                while (true)
                {
                    var chunkPosts = new List<GalleryPost>();
                    GallerySearchPage? lastPage = null;
                    GallerySearchPage? windowFirstPage = null;
                    var stopLoading = false;
                    var reachedSafetyLimit = false;
                    string? earlyTerminationReason = null;

                    var providerPageLimit = _downloadAllRunning && _downloadAllPageLimit > 0
                        ? Math.Min(GallerySearchSafetyPageLimit, _downloadAllPageLimit)
                        : GallerySearchSafetyPageLimit;
                    // E-Hentai pagination is cursor-based: page N depends on the next-link
                    // returned by page N-1. Do not schedule these pages concurrently.
                    var pageConcurrency = provider.SourceId.Equals("e-hentai", StringComparison.OrdinalIgnoreCase)
                        ? 1
                        : GallerySearchPageConcurrency;
                    for (var firstPageNumber = 1;
                         firstPageNumber <= providerPageLimit && !stopLoading;
                         firstPageNumber += pageConcurrency)
                    {
                        await _galleryLoadingPauseGate.WaitAsync(
                            _downloadAllRunning ? _downloadAllCancellation?.Token ?? CancellationToken.None : CancellationToken.None);
                        if (_downloadAllSearchCancellationRequested)
                            throw new OperationCanceledException();
                        if (_downloadAllRunning)
                            _downloadAllCancellation?.Token.ThrowIfCancellationRequested();

                        var pageNumbers = Enumerable.Range(firstPageNumber, pageConcurrency)
                            .Where(pageNumber => pageNumber <= providerPageLimit)
                            .ToArray();
                        GalleryStatusLabel.Text =
                            $"Loading gallery · {provider.DisplayName} · pages {pageNumbers[0]}–{pageNumbers[^1]} · {allProviderPosts.Count:N0} posts collected…";

                        var pageTasks = pageNumbers.Select(pageNumber =>
                            SearchGalleryPageWithRetriesAsync(
                                provider, new GallerySearchRequest(activeQuery, pageNumber, batchSize)));
                        var pageBatch = await Task.WhenAll(pageTasks);
                        await _galleryLoadingPauseGate.WaitAsync(
                            _downloadAllRunning ? _downloadAllCancellation?.Token ?? CancellationToken.None : CancellationToken.None);
                        if (_downloadAllSearchCancellationRequested)
                            throw new OperationCanceledException();
                        if (_downloadAllRunning)
                            _downloadAllCancellation?.Token.ThrowIfCancellationRequested();

                        for (var pageIndex = 0; pageIndex < pageBatch.Length; pageIndex++)
                        {
                            var page = pageBatch[pageIndex];
                            summaryMetadataPage ??= page;
                            windowFirstPage ??= page;
                            lastPage = page;

                            if (!_galleryThumbnailsSuppressedForLargeResult && windowFirstPage.Page == page.Page && page.Page == 1)
                            {
                                var estimatedTotal = estimatedCountAcrossWindows;
                                if (page.TotalCount is long totalCount)
                                    estimatedTotal += totalCount;
                                else if (page.TotalPages is int totalPages)
                                    estimatedTotal += (long)totalPages * batchSize;

                                if (GalleryLargeResultThumbnailsCheckBox.IsChecked != true &&
                                    (estimatedTotal > LargeGalleryThumbnailThreshold ||
                                     _galleryPosts.Count + page.Posts.Count > LargeGalleryThumbnailThreshold))
                                    SuppressGalleryThumbnailsForLargeResult(
                                        Math.Max(estimatedTotal, _galleryPosts.Count + page.Posts.Count));
                            }

                            foreach (var post in page.Posts)
                            {
                                if (seenPostIds.Add(post.Id))
                                {
                                    chunkPosts.Add(post);
                                    allProviderPosts.Add(post);

                                    if (!GalleryPostTagFilter.IsExcludedByTags(post, _galleryExcludedTags) &&
                                        livePostKeys.Add((post.SourceId, post.Id)))
                                    {
                                        var preview = new GalleryPostPreview(post, page.Page);
                                        ApplyLocalGalleryFile(preview);
                                        preview.PropertyChanged += OnGalleryPostPreviewPropertyChanged;
                                        _galleryPosts.Add(preview);
                                        _galleryThumbnailItems.Add(preview);
                                        if (!_downloadAllRunning)
                                            GalleryDownloadAllPagesButton.IsEnabled = true;

                                        if (_downloadAllDiscoveryChannel is not null)
                                            await QueueDiscoveredDownloadAsync(preview, page.Page);
                                    }
                                }
                            }

                            var providerStillHasPages = page.TotalPages.HasValue && page.Page < page.TotalPages.Value;
                            if (page.Posts.Count == 0)
                            {
                                if (providerStillHasPages)
                                    earlyTerminationReason =
                                        $"page {page.Page} was empty although the source reports {page.TotalPages:N0} pages";
                                stopLoading = true;
                                break;
                            }

                            if (!page.HasMore && !providerStillHasPages)
                            {
                                stopLoading = true;
                                break;
                            }

                            if (page.TotalPages.HasValue && page.Page >= page.TotalPages.Value)
                            {
                                stopLoading = true;
                                break;
                            }
                        }

                        UpdateGalleryThumbnailCounters();
                        if (_galleryRestoreThumbnailCursor is null &&
                            GalleryBackgroundThumbnailsCheckBox.IsChecked == true &&
                            !_galleryThumbnailBatchLoading &&
                            _galleryThumbnailNextIndex < _galleryThumbnailItems.Count)
                            _ = LoadNextGalleryThumbnailBatchAsync();
                        SaveGalleryBrowserState();

                        if (_downloadAllRunning && _downloadAllPageLimit > 0 &&
                            firstPageNumber + pageNumbers.Length > _downloadAllPageLimit)
                        {
                            stopLoading = true;
                        }
                        else if (_downloadAllRunning && _downloadAllImageLimit > 0 &&
                                 _downloadAllPipelineState is { } pipelineState &&
                                 Volatile.Read(ref pipelineState.Total) >= _downloadAllImageLimit)
                        {
                            stopLoading = true;
                        }
                        else if (!stopLoading && firstPageNumber + pageNumbers.Length > GallerySearchSafetyPageLimit)
                        {
                            reachedSafetyLimit = true;
                        }
                    }

                    if (!stopLoading && lastPage is not null &&
                        (lastPage.HasMore ||
                         (lastPage.TotalPages.HasValue && lastPage.Page < lastPage.TotalPages.Value)))
                        reachedSafetyLimit = true;

                    if (windowFirstPage?.TotalCount is long windowEstimate)
                        estimatedCountAcrossWindows += windowEstimate;
                    else
                        allWindowsHaveEstimatedCount = false;

                    if (reachedSafetyLimit)
                    {
                        incompleteSources.Add(
                            $"{provider.DisplayName}: safety limit reached ({GallerySearchSafetyPageLimit:N0} pages in one ID range)");
                        break;
                    }

                    // If a server truncates search results at a fixed number of pages,
                    // continue after the largest post ID. This is also safe when the
                    // original result set is smaller: the follow-up query simply returns no posts.
                    var minPostId = chunkPosts.Count > 0 ? chunkPosts.Min(post => post.Id) : 0;
                    var reachedGelbooruWindowBoundary =
                        chunkPosts.Count >= gelbooruSearchWindowLimit ||
                        (lastPage?.Page >= 200 && chunkPosts.Count > 0);
                    var imageLimitReached = _downloadAllRunning &&
                        _downloadAllImageLimit > 0 &&
                        _downloadAllPipelineState is { } stateAtLimit &&
                        Volatile.Read(ref stateAtLimit.Total) >= _downloadAllImageLimit;
                    var shouldContinueById = canUseGelbooruCursor &&
                        !(_downloadAllRunning && _downloadAllPageLimit > 0) &&
                        !imageLimitReached &&
                        reachedGelbooruWindowBoundary &&
                        minPostId > 0 &&
                        cursorWindows < maxGelbooruCursorWindows;

                    if (shouldContinueById)
                    {
                        var stableTerms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .Where(term => !term.StartsWith("sort:", StringComparison.OrdinalIgnoreCase) &&
                                           !term.StartsWith("order:", StringComparison.OrdinalIgnoreCase));
                        activeQuery = $"{string.Join(' ', stableTerms)} id:<{minPostId} sort:id:desc";
                        cursorWindows++;
                        continue;
                    }

                    if (cursorWindows > 0 && chunkPosts.Count == 0 &&
                        !(summaryMetadataPage is { IsTotalCountExact: true, TotalCount: long exactTotal } &&
                          exactTotal <= allProviderPosts.Count))
                    {
                        incompleteSources.Add(
                            $"{provider.DisplayName}: the ID continuation returned no new posts; results beyond the server search window could not be verified");
                    }

                    if (earlyTerminationReason is not null)
                        incompleteSources.Add($"{provider.DisplayName}: {earlyTerminationReason}");

                    if (canUseGelbooruCursor && reachedGelbooruWindowBoundary &&
                        cursorWindows >= maxGelbooruCursorWindows)
                        incompleteSources.Add(
                            $"{provider.DisplayName}: reached {maxGelbooruCursorWindows} ID-range windows");

                    break;
                }

                var hasExactTotal = summaryMetadataPage?.IsTotalCountExact == true;
                var aggregateTotal = hasExactTotal
                    ? summaryMetadataPage?.TotalCount
                    : allWindowsHaveEstimatedCount ? estimatedCountAcrossWindows : null;
                var summaryPage = new GallerySearchPage(
                    allProviderPosts.ToArray(),
                    1,
                    false,
                    aggregateTotal,
                    hasExactTotal,
                    null);
                pages.Add(summaryPage);
            }


            _galleryHasMore = pages.Any(page => page.HasMore);
            GallerySourceStatsPanel.Children.Clear();
            foreach (var (page, index) in pages.Select((value, index) => (value, index)))
            {
                var provider = selectedProviders[index];
                var imageCount = page.TotalCount.HasValue
                    ? $"{(page.IsTotalCountExact ? string.Empty : "≈")}{page.TotalCount.Value:N0} images"
                    : "image total unknown";
                var pageCount = !_downloadAllNavigating
                    ? $"{page.Posts.Count:N0} posts loaded"
                    : page.TotalPages.HasValue
                        ? $"page {_galleryPage:N0} of {(page.IsTotalCountExact ? string.Empty : "≈")}{page.TotalPages.Value:N0}"
                        : page.HasMore
                            ? $"page {_galleryPage:N0} · more pages available, total unknown"
                            : $"page {_galleryPage:N0} · last page reached, total unknown";
                var row = new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#202329")),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 5),
                    Child = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = provider.DisplayName, FontWeight = FontWeight.SemiBold, FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#E8EAF0")) },
                            new TextBlock { Text = $"{imageCount} · {pageCount}", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#AAB0BC")), TextWrapping = TextWrapping.Wrap }
                        }
                    }
                };
                GallerySourceStatsPanel.Children.Add(row);
            }
            var knownTotals = pages.Where(page => page.TotalCount.HasValue).ToArray();
            var allCountsExact = knownTotals.Length == pages.Count && knownTotals.All(page => page.IsTotalCountExact);
            var combinedTotal = allCountsExact ? knownTotals.Sum(page => page.TotalCount!.Value) : (long?)null;
            var countSummary = combinedTotal.HasValue
                ? $"{combinedTotal.Value:N0} exact images across selected sources"
                : knownTotals.Length > 0
                    ? "Some source totals are estimates or unavailable"
                    : "Source totals unavailable";
            var completeGalleryLoaded = !_downloadAllNavigating && incompleteSources.Count == 0;
            GalleryPageLabel.Text = completeGalleryLoaded
                ? "All pages loaded"
                : incompleteSources.Count > 0
                    ? "Partial results · safety limit reached"
                    : $"Page {_galleryPage}";
            GalleryMetadataLabel.Text = $"{_galleryPosts.Count:N0} posts shown · {countSummary}\nQuery: {(string.IsNullOrWhiteSpace(query) ? "(all)" : query)}";
            UpdateGalleryThumbnailCounters();
            GalleryStatusLabel.Text = completeGalleryLoaded
                ? $"Loaded {_galleryPosts.Count:N0} results from {selectedProviders.Count} source(s)"
                : $"Page {_galleryPage} · {_galleryPosts.Count} results from {selectedProviders.Count} source(s)";
            GalleryResultsList.SelectedIndex = _galleryPosts.Count > 0 ? 0 : -1;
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
            var finalSearchStatus = incompleteSources.Count == 0
                ? $"Loaded {_galleryPosts.Count:N0} results from {selectedProviders.Count} source(s)"
                : $"Loaded {_galleryPosts.Count:N0} results, but some sources may be incomplete: {string.Join("; ", incompleteSources)}";
            GalleryStatusLabel.Text = _galleryThumbnailsSuppressedForLargeResult
                ? $"{finalSearchStatus} · thumbnails disabled for large gallery"
                : finalSearchStatus;
            if (!_galleryThumbnailsSuppressedForLargeResult &&
                GalleryBackgroundThumbnailsCheckBox.IsChecked == true &&
                _galleryPosts.Count > 0)
                _ = LoadNextGalleryThumbnailBatchAsync();
        }
        catch (OperationCanceledException)
        {
            // Download all was paused or stopped; the pipeline will be resumed from the saved search.
        }
        catch (Exception ex)
        {
            if (_downloadAllDiscoveryChannel is not null)
                _downloadAllDiscoveryFailed = true;
            GalleryStatusLabel.Text = $"Search failed: {ex.Message}";
            if (!resetPage && fallbackPage.HasValue) _galleryPage = fallbackPage.Value;
            GalleryPageLabel.Text = $"Page {_galleryPage}";
        }
        finally
        {
            _gallerySearchInProgress = false;
            if (!_downloadAllSeedingExistingPosts)
                _downloadAllDiscoveryChannel?.Writer.TryComplete();
            SetGallerySearchUiState(isLoading: false);
            UpdateGalleryLoadingPauseButton();
        }
    }


    private void ToggleGalleryLoadingPause()
    {
        if (_galleryLoadingPauseGate.IsPaused)
        {
            _galleryLoadingPauseGate.Resume();
            GalleryStatusLabel.Text = "Resuming gallery page and thumbnail loading…";
        }
        else
        {
            _galleryLoadingPauseGate.Pause();
            GalleryStatusLabel.Text = "Gallery loading paused · current page/batch will finish, then workers wait";
        }

        SaveGalleryBrowserState();
        UpdateGalleryLoadingPauseButton();
    }

    private void UpdateGalleryLoadingPauseButton()
    {
        if (GalleryLoadingPauseButton is null) return;
        var isActive = _gallerySearchInProgress || _galleryThumbnailBatchLoading ||
                       _galleryThumbnailRestoreLoading;
        GalleryLoadingPauseButton.IsEnabled = isActive || _galleryLoadingPauseGate.IsPaused;
        GalleryLoadingPauseButton.Content = _galleryLoadingPauseGate.IsPaused
            ? "Resume loading"
            : "Pause loading";
    }

    private void SetGallerySearchUiState(bool isLoading)
    {
        GallerySearchProgressBar.IsVisible = isLoading;
        GallerySearchProgressBar.IsIndeterminate = isLoading;
        GallerySearchButton.IsEnabled = !isLoading && !_downloadAllRunning;
        GalleryDownloadCurrentButton.IsEnabled = !isLoading && !_downloadAllRunning;
        GalleryDownloadAllButton.IsEnabled = !isLoading && !_downloadAllRunning;
        // Keep the button active during Download all's internal page transition so it can be paused.
        GalleryDownloadAllPagesButton.IsEnabled = !isLoading || _downloadAllRunning || _galleryPosts.Count > 0;
        UpdateGalleryQueueControlState();
        UpdateGalleryLoadingPauseButton();
    }

    private void UpdateGalleryQueueControlState()
    {
        var hasPendingItems = _galleryQueueViewModel.Items.Any(item =>
            item.Status is global::PictureMobver.Infrastructure.Gallery.GalleryDownloadStatus.Pending
                or global::PictureMobver.Infrastructure.Gallery.GalleryDownloadStatus.Downloading);

        GalleryQueuePauseButton.IsEnabled = _galleryDownloadRunning;
        GalleryQueueResumeButton.IsEnabled =
            hasPendingItems && !_galleryDownloadRunning && !_gallerySearchInProgress && !_downloadAllRunning;
    }

    private void AddGalleryTag(string? rawTag, bool negative = false)
    {
        var tag = rawTag?.Trim();
        if (string.IsNullOrWhiteSpace(tag)) return;
        tag = tag.Replace(' ', '_');

        var target = negative ? _galleryExcludedTags : _gallerySelectedTags;
        var opposite = negative ? _gallerySelectedTags : _galleryExcludedTags;
        opposite.RemoveAll(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase));
        if (!target.Contains(tag, StringComparer.OrdinalIgnoreCase)) target.Add(tag);

        if (negative)
        {
            GalleryNegativeTagInput.Text = string.Empty;
            GalleryNegativeTagSuggestions.IsVisible = false;
        }
        else
        {
            GalleryTagInput.Text = string.Empty;
            GalleryTagSuggestions.IsVisible = false;
        }
        RenderGallerySelectedTags();
        if (GalleryResultsList.SelectedItem is GalleryPostPreview selected)
            RenderGalleryPostTags(selected.Post);
    }

    private void RemoveGalleryTag(string tag, bool negative = false)
    {
        var target = negative ? _galleryExcludedTags : _gallerySelectedTags;
        target.RemoveAll(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase));
        RenderGallerySelectedTags();
    }

    private void SaveGalleryBrowserState()
    {
        if (_galleryBrowserStateStore is null)
            return;

        var state = new GalleryBrowserSessionState
        {
            SelectedSources = _selectedGallerySourceIds.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList(),
            IncludedTags = _gallerySelectedTags.ToList(),
            ExcludedTags = _galleryExcludedTags.ToList(),
            AdvancedQuery = GallerySearchBox.Text ?? string.Empty,
            Page = _galleryPage,
            ThumbnailNextIndex = _galleryThumbnailNextIndex,
            ScrollOffset = _galleryResultsScrollViewer?.Offset.Y ?? _galleryBrowserState.ScrollOffset,
            AllowLargeResultThumbnails = GalleryLargeResultThumbnailsCheckBox.IsChecked == true,
            BackgroundThumbnailLoading = GalleryBackgroundThumbnailsCheckBox.IsChecked == true,
            ThumbnailConcurrency = GetGalleryThumbnailConcurrency(),
            IsPaused = _galleryLoadingPauseGate.IsPaused,
            LoadedThumbnailCount = Volatile.Read(ref _galleryThumbnailLoadedCount),
            ThumbnailErrorCount = Volatile.Read(ref _galleryThumbnailErrorCount)
        };

        _galleryBrowserState = state;
        try
        {
            _galleryBrowserStateStore.Save(state);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            GalleryStatusLabel.Text = $"Could not save gallery session: {exception.Message}";
        }
    }

    private async Task RestoreGalleryBrowserSessionAsync()
    {
        var state = _galleryBrowserState;
        if (string.IsNullOrWhiteSpace(state.AdvancedQuery) &&
            state.IncludedTags.Count == 0 && state.ExcludedTags.Count == 0)
            return;

        _gallerySelectedTags.Clear();
        _gallerySelectedTags.AddRange(state.IncludedTags);
        _galleryExcludedTags.Clear();
        _galleryExcludedTags.AddRange(state.ExcludedTags);
        GallerySearchBox.Text = state.AdvancedQuery;
        _galleryPage = Math.Max(1, state.Page);
        _galleryRestoreThumbnailCursor = Math.Max(0, state.ThumbnailNextIndex);
        _galleryRestoreScrollOffset = Math.Max(0, state.ScrollOffset);
        _isRestoringGallerySession = true;
        RenderGallerySelectedTags();

        await SearchGalleryAsync(false);

        if (_galleryResultsScrollViewer is not null)
            _galleryResultsScrollViewer.Offset = new Avalonia.Vector(
                _galleryResultsScrollViewer.Offset.X, _galleryRestoreScrollOffset);

        if (GalleryBackgroundThumbnailsCheckBox.IsChecked == true)
            _ = LoadNextGalleryThumbnailBatchAsync();
        else
            await RestoreVisibleGalleryThumbnailWindowAsync();

        UpdateGalleryThumbnailCounters();
    }

    private void RenderGallerySelectedTags()
    {
        GallerySelectedTags.Children.Clear();
        foreach (var tag in _gallerySelectedTags.ToArray())
        {
            var chip = new Button { Content = $"+ {tag}  ×", Padding = new Thickness(7, 3), Margin = new Thickness(2), MinHeight = 28, FontSize = 10 };
            chip.Click += (_, _) => RemoveGalleryTag(tag);
            GallerySelectedTags.Children.Add(chip);
        }

        GalleryNegativeSelectedTags.Children.Clear();
        foreach (var tag in _galleryExcludedTags.ToArray())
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
            GalleryNegativeSelectedTags.Children.Add(chip);
        }
    }

    private async Task RefreshGalleryTagSuggestionsAsync(bool negative = false)
    {
        var input = negative ? GalleryNegativeTagInput : GalleryTagInput;
        var suggestionsList = negative ? GalleryNegativeTagSuggestions : GalleryTagSuggestions;
        var previousCancellation = negative ? _galleryNegativeTagSuggestionCancellation : _galleryTagSuggestionCancellation;
        previousCancellation?.Cancel();

        var prefix = input.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2)
        {
            suggestionsList.IsVisible = false;
            suggestionsList.ItemsSource = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        if (negative) _galleryNegativeTagSuggestionCancellation = cancellation;
        else _galleryTagSuggestionCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(300, token);
            var provider = GetSelectedGalleryProviders().FirstOrDefault();
            if (provider is null) return;

            var suggestions = await provider.SuggestTagsAsync(prefix, token);
            if (token.IsCancellationRequested ||
                !string.Equals(input.Text?.Trim(), prefix, StringComparison.Ordinal))
                return;

            suggestionsList.ItemsSource = suggestions;
            suggestionsList.IsVisible = suggestions.Count > 0;
        }
        catch (OperationCanceledException) { }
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

    private void AttachGalleryResultsScrollViewer()
    {
        if (_galleryResultsScrollViewer is not null) return;
        _galleryResultsScrollViewer = GalleryResultsList.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        if (_galleryResultsScrollViewer is not null)
        {
            _galleryResultsScrollViewer.ScrollChanged += OnGalleryResultsScrollChanged;
            if (_galleryRestoreScrollOffset > 0)
                _galleryResultsScrollViewer.Offset = new Avalonia.Vector(
                    _galleryResultsScrollViewer.Offset.X, _galleryRestoreScrollOffset);
            _ = RestoreVisibleGalleryThumbnailWindowAsync();
        }
    }

    private async void OnGalleryResultsScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_galleryResultsScrollViewer is null || _galleryResultsScrollViewer.Viewport.Height <= 0)
            return;

        // The gallery-wide scheduler already owns every pending item. Scrolling only
        // requests restoration of evicted visible bitmaps; it must not start a second
        // producer or compete with the background batch pipeline.
        _galleryBrowserState.ScrollOffset = _galleryResultsScrollViewer.Offset.Y;
        await RestoreVisibleGalleryThumbnailWindowAsync();
    }

    private GalleryPostPreview[] GetVisibleGalleryThumbnailWindow()
    {
        if (_galleryResultsScrollViewer is null ||
            _galleryResultsScrollViewer.Viewport.Height <= 0 ||
            _galleryThumbnailItems.Count == 0)
            return [];

        // Keep the estimate aligned with the VirtualizingWrapPanel's configured item size.
        const double itemWidth = 182d;
        const double itemHeight = 226d;
        var columns = Math.Max(1, (int)(_galleryResultsScrollViewer.Viewport.Width / itemWidth));
        var firstVisibleRow = Math.Max(0, (int)(_galleryResultsScrollViewer.Offset.Y / itemHeight));
        var visibleRows = Math.Max(1, (int)Math.Ceiling(_galleryResultsScrollViewer.Viewport.Height / itemHeight));
        var firstIndex = Math.Max(0, (firstVisibleRow - 2) * columns);
        var itemCount = Math.Min(_galleryThumbnailItems.Count - firstIndex, (visibleRows + 4) * columns);
        if (itemCount <= 0)
            return [];

        var window = new GalleryPostPreview[itemCount];
        for (var i = 0; i < itemCount; i++)
            window[i] = _galleryThumbnailItems[firstIndex + i];
        return window;
    }

    private void SuppressGalleryThumbnailsForLargeResult(long estimatedTotal)
    {
        if (_galleryThumbnailsSuppressedForLargeResult)
            return;

        _galleryThumbnailsSuppressedForLargeResult = true;
        _galleryThumbnailNextIndex = _galleryThumbnailItems.Count;
        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailBitmapCache.Clear();
        GalleryStatusLabel.Text =
            $"Large result set (~{estimatedTotal:N0}+) · thumbnail downloads disabled to reduce disk/network I/O";
        GallerySearchProgressBar.IsVisible = false;
    }

    private async Task RestoreVisibleGalleryThumbnailWindowAsync()
    {
        if (_galleryThumbnailsSuppressedForLargeResult ||
            _galleryThumbnailRestoreLoading || _galleryThumbnailBatchLoading ||
            _galleryResultsScrollViewer is null || _galleryThumbnailItems.Count == 0)
            return;

        // Keep the visible window warm after LRU eviction. Fetching is still performed
        // through the same bounded loader; the background scheduler owns initial acquisition.
        var window = GetVisibleGalleryThumbnailWindow();
        if (window.Length == 0) return;
        foreach (var item in window)
            _galleryThumbnailBitmapCache.Touch(item);

        var missing = window
            .Where(item => item.Thumbnail is null && !item.ThumbnailFailed)
            .ToArray();
        if (missing.Length == 0) return;

        _galleryThumbnailRestoreLoading = true;
        try
        {
            await LoadGalleryThumbnailsAsync(missing, _galleryThumbnailsCancellation?.Token ?? CancellationToken.None);
        }
        finally
        {
            _galleryThumbnailRestoreLoading = false;
        }
    }

    private async Task LoadNextGalleryThumbnailBatchAsync()
    {
        if (_galleryThumbnailsSuppressedForLargeResult ||
            GalleryBackgroundThumbnailsCheckBox.IsChecked != true ||
            _galleryThumbnailBatchLoading || _galleryThumbnailRestoreLoading ||
            _galleryThumbnailNextIndex >= _galleryThumbnailItems.Count)
            return;

        var generation = _galleryThumbnailGeneration;
        var items = _galleryThumbnailItems;
        var token = _galleryThumbnailsCancellation?.Token ?? CancellationToken.None;
        _galleryThumbnailBatchLoading = true;
        UpdateGalleryLoadingPauseButton();
        try
        {
            // Thumbnail acquisition is a gallery-wide background pipeline. It must not
            // depend on the ScrollViewer position or on whether an item is realized by
            // VirtualizingWrapPanel.
            while (_galleryThumbnailNextIndex < items.Count)
            {
                if (GalleryBackgroundThumbnailsCheckBox.IsChecked != true)
                    break;
                token.ThrowIfCancellationRequested();
                if (generation != _galleryThumbnailGeneration) return;

                // Promote newly visible, not-yet-fetched items ahead of the sequential
                // background cursor. The same bounded worker pool handles both priorities.
                var visiblePriority = GetVisibleGalleryThumbnailWindow()
                    .Where(item => item.Thumbnail is null &&
                                   !item.ThumbnailFailed &&
                                   _galleryThumbnailViewportPrioritySeen.Add(item))
                    .Take(Math.Min(24, GalleryThumbnailBatchSize))
                    .ToArray();
                var prioritized = visiblePriority.ToHashSet();
                var background = new List<GalleryPostPreview>(GalleryThumbnailBatchSize - visiblePriority.Length);
                for (var i = _galleryThumbnailNextIndex;
                     i < items.Count && background.Count < GalleryThumbnailBatchSize - visiblePriority.Length;
                     i++)
                {
                    var candidate = items[i];
                    if (!prioritized.Contains(candidate) &&
                        !candidate.ThumbnailLoaded && !candidate.ThumbnailFailed)
                        background.Add(candidate);
                }
                var batch = visiblePriority.Concat(background).Distinct().ToArray();

                if (batch.Length == 0)
                {
                    while (_galleryThumbnailNextIndex < items.Count &&
                           (items[_galleryThumbnailNextIndex].ThumbnailLoaded ||
                            items[_galleryThumbnailNextIndex].ThumbnailFailed))
                        _galleryThumbnailNextIndex++;
                    if (_galleryThumbnailNextIndex >= items.Count)
                        break;

                    // A non-settled item remains at the cursor; do not silently skip it.
                    batch = [items[_galleryThumbnailNextIndex]];
                }

                await LoadGalleryThumbnailsAsync(batch, token);

                if (generation != _galleryThumbnailGeneration) return;
                var batchSettled = batch.All(item => item.ThumbnailLoaded || item.ThumbnailFailed);
                if (!batchSettled)
                    break;

                while (_galleryThumbnailNextIndex < items.Count &&
                       (items[_galleryThumbnailNextIndex].ThumbnailLoaded ||
                        items[_galleryThumbnailNextIndex].ThumbnailFailed))
                    _galleryThumbnailNextIndex++;
            }
        }
        catch (OperationCanceledException)
        {
            // A new search replaced this gallery's thumbnail pipeline.
        }
        finally
        {
            if (generation == _galleryThumbnailGeneration)
                _galleryThumbnailBatchLoading = false;
            UpdateGalleryLoadingPauseButton();
        }

        // The pipeline may have evicted bitmaps that are currently in the viewport.
        // Rehydrate that small visible window once background acquisition has settled.
        if (generation == _galleryThumbnailGeneration && !token.IsCancellationRequested)
        {
            await RestoreVisibleGalleryThumbnailWindowAsync();
            if (GalleryBackgroundThumbnailsCheckBox.IsChecked == true &&
                !_galleryThumbnailBatchLoading &&
                _galleryThumbnailNextIndex < _galleryThumbnailItems.Count)
                _ = LoadNextGalleryThumbnailBatchAsync();
            SaveGalleryBrowserState();
            if (_galleryThumbnailNextIndex >= items.Count &&
                string.Equals(GalleryStatusLabel.Text?.Split('·')[0].Trim(),
                    "Loading gallery thumbnails", StringComparison.Ordinal))
            {
                if (!_downloadAllRunning)
                    GalleryStatusLabel.Text = $"Gallery thumbnails processed · {items.Count:N0}/{items.Count:N0}";
            }
        }
    }

    private async Task LoadGalleryThumbnailsAsync(
        IReadOnlyList<GalleryPostPreview> posts,
        CancellationToken token)
    {
        if (_galleryThumbnailsSuppressedForLargeResult)
            return;

        // All batches and viewport restoration share the gallery-scoped token.
        // Starting a visible-window restore must not cancel the background pipeline.
        // _galleryThumbnailSettledCount is maintained incrementally. Re-scanning the
        // complete result set for every batch would become quadratic for huge galleries.
        var concurrency = GetGalleryThumbnailConcurrency();
        var channel = Channel.CreateBounded<GalleryPostPreview>(
            new BoundedChannelOptions(concurrency * 2)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleWriter = true,
                SingleReader = false
            });

        async Task ProduceAsync()
        {
            try
            {
                foreach (var item in posts)
                {
                    token.ThrowIfCancellationRequested();
                    await _galleryLoadingPauseGate.WaitAsync(token);
                    if (item.Thumbnail is null)
                        await channel.Writer.WriteAsync(item, token);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                channel.Writer.TryComplete();
            }
        }

        async Task ConsumeAsync()
        {
            try
            {
                await foreach (var item in channel.Reader.ReadAllAsync(token))
                {
                    for (var attempt = 1; attempt <= GalleryPreviewMaxAttempts; attempt++)
                    {
                        token.ThrowIfCancellationRequested();
                        await _galleryLoadingPauseGate.WaitAsync(token);
                        try
                        {
                            var bitmap = await TryLoadThumbnailAsync(item, token);
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                if (token.IsCancellationRequested) bitmap.Dispose();
                                else
                                {
                                    var wasSettled = item.ThumbnailLoaded || item.ThumbnailFailed;
                                    item.Thumbnail = bitmap;
                                    item.ThumbnailLoaded = true;
                                    _galleryThumbnailBitmapCache.Touch(item);
                                    if (!wasSettled)
                                        ReportGalleryThumbnailProgress(_galleryThumbnailItems.Count, failed: false);
                                }
                            });
                            break;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception) when (attempt < GalleryPreviewMaxAttempts)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), token);
                        }
                        catch (Exception)
                        {
                            // Keep the result usable even if its thumbnail is unavailable.
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                var wasSettled = item.ThumbnailLoaded || item.ThumbnailFailed;
                                item.ThumbnailFailed = true;
                                if (!wasSettled)
                                    ReportGalleryThumbnailProgress(_galleryThumbnailItems.Count, failed: true);
                            });
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        var producer = ProduceAsync();
        var consumers = Enumerable.Range(0, concurrency)
            .Select(_ => ConsumeAsync())
            .ToArray();

        try
        {
            await Task.WhenAll(consumers.Append(producer));
        }
        catch (OperationCanceledException) { }
    }

    private int _galleryThumbnailSettledCount;
    private int _galleryThumbnailLoadedCount;
    private int _galleryThumbnailErrorCount;

    private int GetGalleryThumbnailConcurrency() =>
        Math.Clamp((int)Math.Round(GalleryThumbnailConcurrencySlider.Value), 1, 8);

    private void UpdateGalleryThumbnailCounters()
    {
        var found = _galleryPosts.Count;
        var loaded = Volatile.Read(ref _galleryThumbnailLoadedCount);
        var errors = Volatile.Read(ref _galleryThumbnailErrorCount);
        var remaining = Math.Max(0, found - loaded - errors);
        GalleryThumbnailStatsLabel.Text =
            $"Posts found: {found:N0} · Thumbnails downloaded: {loaded:N0} · Remaining: {remaining:N0} · Errors: {errors:N0}";
    }

    private void ReportGalleryThumbnailProgress(int total, bool failed)
    {
        var settled = Interlocked.Increment(ref _galleryThumbnailSettledCount);
        if (failed)
            Interlocked.Increment(ref _galleryThumbnailErrorCount);
        else
            Interlocked.Increment(ref _galleryThumbnailLoadedCount);
        if (settled % 16 == 0 || settled >= total)
            UpdateGalleryThumbnailCounters();
        GallerySearchProgressBar.IsVisible = true;
        GallerySearchProgressBar.IsIndeterminate = false;
        GallerySearchProgressBar.Value = total == 0 ? 100 : Math.Clamp(settled * 100d / total, 0d, 100d);
        if (!_downloadAllRunning && !_galleryLoadingPauseGate.IsPaused)
            GalleryStatusLabel.Text = $"Loading gallery thumbnails · {settled:N0}/{total:N0} settled";
    }

    private async Task<Bitmap> TryLoadThumbnailAsync(GalleryPostPreview item, CancellationToken token)
    {
        if (item.LocalFilePath is { } localPath)
        {
            if (!File.Exists(localPath))
            {
                InvalidateLocalGalleryFile(item);
            }
            else
            {
                try
                {
                    return await Task.Run(() =>
                    {
                        using var localStream = File.OpenRead(localPath);
                        return Bitmap.DecodeToWidth(localStream, 320);
                    }, token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception)
                {
                    // Keep a valid indexed file even if this decoder cannot preview its format.
                    if (!File.Exists(localPath))
                        InvalidateLocalGalleryFile(item);
                }
            }
        }

        byte[]? imageBytes = null;
        Exception? lastThumbnailError = null;
        var sourceId = item.Post.SourceId;
        // Never fall back to FileUrl for a thumbnail: it can be the full-size original.
        // The full-size URL is reserved for the image viewer and the download pipeline.
        var thumbnailCandidates = new[] { item.Post.PreviewUrl }
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var candidateUrl in thumbnailCandidates)
        {
            if (_galleryThumbnailCache.TryGet(candidateUrl, out imageBytes))
                break;

            try
            {
                if (!Uri.TryCreate(candidateUrl, UriKind.Absolute, out var thumbnailUri) ||
                    thumbnailUri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("Invalid thumbnail URL.");

                await using var requestPermit = await _galleryQueueViewModel.AcquireProviderRequestAsync(sourceId, token);
                await using var stream = await _galleryProviders.GetRequired(sourceId)
                    .OpenReadAsync(thumbnailUri, token);
                var candidateBytes = await ReadGalleryImageBytesAsync(stream, 4 * 1024 * 1024, token);
                if (LooksLikeHtmlResponse(candidateBytes))
                    throw new InvalidDataException("The source returned HTML instead of a thumbnail.");

                imageBytes = candidateBytes;
                _galleryQueueViewModel.ReportProviderRequestSuccess(sourceId);

                // Bounded in-memory cache: used for back/forward navigation and by the large preview.
                if (imageBytes.Length <= 512 * 1024)
                    _galleryThumbnailCache.Set(candidateUrl, imageBytes, imageBytes.Length);
                break;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastThumbnailError = ex;
                if (ex is HttpRequestException httpError && IsTransientGalleryHttpFailure(httpError))
                    _galleryQueueViewModel.ReportProviderRequestFailure(sourceId,
                        httpError.StatusCode == System.Net.HttpStatusCode.TooManyRequests);
                else if (ex is InvalidDataException or IOException)
                    _galleryQueueViewModel.ReportProviderRequestFailure(sourceId);
            }
        }

        if (imageBytes is null)
            throw lastThumbnailError ?? new InvalidDataException("No usable thumbnail URL.");

        using var bitmapStream = new MemoryStream(imageBytes, writable: false);
        return new Bitmap(bitmapStream);
    }
}
