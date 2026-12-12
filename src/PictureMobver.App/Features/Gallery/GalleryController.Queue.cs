using PictureMobver.Application.Gallery;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private Task<GallerySearchPage> SearchGalleryPageWithRetriesAsync(
        IGallerySourceProvider provider,
        GallerySearchRequest request,
        CancellationToken cancellationToken = default) =>
        _services.SearchGalleryPage.ExecuteAsync(provider.SourceId, request, cancellationToken);

    private async Task EnqueueGalleryResultsAsync()
    {
        if (_gallerySearchInProgress)
        {
            _view.GalleryStatusLabel.Text = "Wait until the gallery finishes loading before building the download list";
            return;
        }
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync())
            return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);

        var providers = GetSelectedGalleryProviders();
        if (providers.Count == 0)
        {
            _view.GalleryStatusLabel.Text = "Select at least one gallery source";
            return;
        }
        var pinterestSelected = providers.Any(provider =>
            provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase));
        if (pinterestSelected && providers.Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Pinterest Board queue discovery must run by itself.";
            return;
        }
        if (pinterestSelected && !BuildGalleryQuery().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(term => term.StartsWith("board_id:", StringComparison.OrdinalIgnoreCase)))
        {
            _view.GalleryStatusLabel.Text = "Pinterest text search is not enabled yet. Enter board_id:<numeric-board-id> in the query.";
            return;
        }

        if (!int.TryParse(_view.GalleryDownloadStartPageInput.Text, out var startPage) ||
            startPage < 1 || startPage > 100_000)
        {
            _view.GalleryStatusLabel.Text = "Start page must be between 1 and 100000";
            return;
        }
        if (!int.TryParse(_view.GalleryDownloadImageLimitInput.Text, out var imageLimit) ||
            imageLimit < 0 || imageLimit > 1_000_000)
        {
            _view.GalleryStatusLabel.Text = "Image limit must be between 0 and 1000000 (0 means all)";
            return;
        }
        if (!int.TryParse(_view.GalleryDownloadPageLimitInput.Text, out var requestedPageLimit) ||
            requestedPageLimit < 0 || requestedPageLimit > 100_000)
        {
            _view.GalleryStatusLabel.Text = "Page limit must be between 0 and 100000 (0 = automatic, up to 2500 pages)";
            return;
        }

        const int pageSize = 100;
        const int safetyMaxPages = GallerySearchSafetyPageLimit;
        var maxPages = requestedPageLimit == 0 ? safetyMaxPages : requestedPageLimit;
        var allPosts = new List<GalleryPost>(imageLimit > 0 ? Math.Min(imageLimit, 10_000) : 4096);
        var seen = new HashSet<(string SourceId, long Id)>();
        var query = BuildGalleryQuery();
        var scanComplete = true;
        var scanWarnings = new List<string>();

        _view.GalleryDownloadAllButton.IsEnabled = false;
        try
        {
            foreach (var provider in providers)
            {
                var stopSource = false;
                var reachedPageLimit = false;
                var pageConcurrency = provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase)
                    ? 1
                    : GallerySearchPageConcurrency;
                string? providerCursor = null;
                for (var firstPageNumber = startPage;
                     firstPageNumber < startPage + maxPages && !stopSource;
                     firstPageNumber += pageConcurrency)
                {
                    if (imageLimit > 0 && allPosts.Count >= imageLimit)
                        break;

                    var pageNumbers = Enumerable.Range(firstPageNumber, pageConcurrency)
                        .Where(pageNumber => pageNumber < startPage + maxPages)
                        .ToArray();
                    _view.GalleryStatusLabel.Text =
                        $"Building list · {provider.DisplayName} · pages {pageNumbers[0]}–{pageNumbers[^1]} · " +
                        $"{allPosts.Count:N0}/{(imageLimit == 0 ? "all" : imageLimit.ToString("N0"))} collected…";

                    GallerySearchPage[] pageBatch;
                    try
                    {
                        pageBatch = await Task.WhenAll(pageNumbers.Select(pageNumber =>
                            SearchGalleryPageWithRetriesAsync(
                                provider, new GallerySearchRequest(query, pageNumber, pageSize) { Cursor = providerCursor })));
                    }
                    catch (Exception ex)
                    {
                        // Do not jump over a failed page. Keep complete earlier batches for review.
                        scanComplete = false;
                        scanWarnings.Add($"{provider.DisplayName}, pages {pageNumbers[0]}–{pageNumbers[^1]}: {ex.Message}");
                        break;
                    }

                    for (var pageIndex = 0; pageIndex < pageBatch.Length; pageIndex++)
                    {
                        var page = pageBatch[pageIndex];
                        if (provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase))
                            providerCursor = page.NextCursor;
                        foreach (var post in page.Posts)
                        {
                            if (seen.Add((post.SourceId, post.Id)))
                                allPosts.Add(post);
                            if (imageLimit > 0 && allPosts.Count >= imageLimit)
                                break;
                        }

                        if ((imageLimit > 0 && allPosts.Count >= imageLimit) ||
                            !page.HasMore ||
                            (page.Posts.Count == 0 && !provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase)))
                        {
                            stopSource = true;
                            break;
                        }
                    }

                    if (!stopSource && firstPageNumber + pageNumbers.Length >= startPage + maxPages &&
                        pageBatch[^1].HasMore)
                        reachedPageLimit = true;
                }

                if (reachedPageLimit)
                {
                    scanComplete = false;
                    scanWarnings.Add(requestedPageLimit == 0
                        ? $"{provider.DisplayName}: safety limit reached ({maxPages:N0} pages from start page)"
                        : $"{provider.DisplayName}: requested page limit reached ({maxPages:N0} pages)");
                }
            }

            // Present the complete manifest before changing the persistent queue.
            var alreadyQueuedKeys = _galleryQueueViewModel.Items
                .Select(item => (item.SourceId, item.PostId))
                .ToHashSet();
            var alreadyQueued = allPosts.Count(post =>
                alreadyQueuedKeys.Contains((post.SourceId, post.Id)));
            var localCount = allPosts.Count(post =>
                !alreadyQueuedKeys.Contains((post.SourceId, post.Id)) &&
                _localGalleryFileIndex.TryGet(post.SourceId, post.Id, out _));
            var newCandidates = Math.Max(0, allPosts.Count - alreadyQueued - localCount);
            var sourceBreakdown = allPosts
                .GroupBy(post => post.SourceId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => $"{group.Key}: {group.Count():N0} unique")
                .ToArray();
            var confirmation = await ShowGalleryQueueConfirmationAsync(
                allPosts.Count, alreadyQueued, localCount, newCandidates, sourceBreakdown,
                startPage, maxPages, requestedPageLimit > 0, scanComplete, scanWarnings);
            if (!confirmation)
            {
                _view.GalleryStatusLabel.Text =
                    $"List preview cancelled · {allPosts.Count:N0} collected · queue unchanged";
                return;
            }

            var allowedPosts = allPosts.Where(IsDownloadExtensionAllowed).ToArray();
            var ignoredByExtension = allPosts.Count - allowedPosts.Length;
            var missingPosts = allowedPosts.Where(post =>
                !_localGalleryFileIndex.TryGet(post.SourceId, post.Id, out _)).ToArray();
            var added = 0;
            if (missingPosts.Length > 0)
            {
                var enqueueResult = await _galleryQueueViewModel.EnqueueResultAsync(
                    missingPosts, _galleryDestination!);
                if (enqueueResult.IsFailure)
                {
                    _view.GalleryStatusLabel.Text =
                        $"Queue storage failed · {enqueueResult.Error!.Message}";
                    return;
                }
                added = enqueueResult.Value;
            }
            RefreshGalleryQueueView();
            _view.GalleryStatusLabel.Text = scanWarnings.Count > 0
                ? $"Partial list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · stopped at source page errors"
                : scanComplete
                    ? $"List added · {allPosts.Count:N0} unique · {localCount:N0} already local · {ignoredByExtension:N0} ignored by extension · {alreadyQueued:N0} already queued · {added:N0} new · downloads not started"
                    : requestedPageLimit > 0
                        ? $"Limited list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · stopped at {maxPages:N0} pages per source"
                        : $"Partial list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · safety limit reached";
            _view.MainTabs.SelectedIndex = 2;
        }
        catch (Exception ex)
        {
            _view.GalleryStatusLabel.Text =
                $"List building failed · {allPosts.Count:N0} collected but not queued: {ex.Message}";
        }
        finally
        {
            _view.GalleryDownloadAllButton.IsEnabled = true;
        }
    }

    private async Task<bool> ShowGalleryQueueConfirmationAsync(
        int uniqueCount,
        int alreadyQueued,
        int alreadyLocal,
        int newCandidates,
        IReadOnlyList<string> sourceBreakdown,
        int startPage,
        int maxPagesPerSource,
        bool userSelectedPageLimit,
        bool scanComplete,
        IReadOnlyList<string> scanWarnings)
    {
        var dialog = new Window
        {
            Title = "Review download list",
            Width = 560,
            Height = 470,
            MinWidth = 480,
            MinHeight = 400,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#1C1F25")),
            Foreground = new SolidColorBrush(Color.Parse("#E8EAF0"))
        };

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = scanComplete
                ? "Download list is ready"
                : userSelectedPageLimit ? "Limited download list is ready" : "Partial download list is ready",
            FontSize = 18,
            FontWeight = FontWeight.Bold
        });
        content.Children.Add(new TextBlock
        {
            Text =
                $"Start page: {startPage:N0}\nPage depth per source: {(userSelectedPageLimit ? maxPagesPerSource.ToString("N0") : "until end / safety cap")}\nUnique posts collected: {uniqueCount:N0}\nAlready present in queue: {alreadyQueued:N0}\nAlready available locally: {alreadyLocal:N0}\nNew queue candidates: {newCandidates:N0}",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = "By source",
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#AAB0BC"))
        });
        var sourceList = new StackPanel { Spacing = 5 };
        foreach (var source in sourceBreakdown)
            sourceList.Children.Add(new TextBlock { Text = source, FontSize = 12 });
        content.Children.Add(sourceList);
        content.Children.Add(new TextBlock
        {
            Text =
                "SHA-256 content duplicates are checked when the file is downloaded. Posts already in the queue are counted above. No downloads will start automatically.",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9299A6")),
            TextWrapping = TextWrapping.Wrap
        });
        if (!scanComplete)
        {
            content.Children.Add(new TextBlock
            {
                Text = scanWarnings.Count > 0
                    ? "One or more source pages could not be read after retries. Complete pages collected before the error are preserved; later pages for the affected source were not skipped."
                    : userSelectedPageLimit
                        ? "The requested page limit was reached for at least one source. Results beyond this depth were not scanned."
                        : "Warning: at least one source reached the safety limit. This list may be incomplete.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#F0C080")),
                TextWrapping = TextWrapping.Wrap
            });

            foreach (var warning in scanWarnings.Take(5))
                content.Children.Add(new TextBlock
                {
                    Text = warning,
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Color.Parse("#D0A8A8")),
                    TextWrapping = TextWrapping.Wrap
                });
        }

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 100 };
        cancel.Click += (_, _) => dialog.Close(false);
        var confirm = new Button { Content = "Add to queue", MinWidth = 120, IsDefault = true };
        confirm.Click += (_, _) => dialog.Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        content.Children.Add(buttons);
        dialog.Content = new ScrollViewer { Content = content };
        return await dialog.ShowDialog<bool>(_owner);
    }

    private async Task ChangeGalleryQueueOrderAsync()
    {
        if (_isApplyingQueueOrder)
            return;
        var order = _view.GalleryQueueOrderComboBox.SelectedIndex switch
        {
            1 => GalleryDownloadOrder.NewestFirst,
            2 => GalleryDownloadOrder.PostIdAscending,
            3 => GalleryDownloadOrder.PostIdDescending,
            _ => GalleryDownloadOrder.OldestFirst
        };
        await _galleryQueueInitialization;
        var orderResult = await _galleryQueueViewModel.SetOrderAsync(order);
        if (orderResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text =
                $"Queue order could not be saved · {orderResult.Error!.Message}";
            return;
        }

        var label = _view.GalleryQueueOrderComboBox.SelectedIndex switch
        {
            1 => "newest first · from end",
            2 => "post ID ascending",
            3 => "post ID descending",
            _ => "oldest first"
        };
        _view.GalleryQueueFooterLabel.Text = $"Queue order saved · {label}";
    }

    private async Task ResumeGalleryDownloadsAsync()
    {
        if (_downloadAllRunning)
        {
            _view.GalleryStatusLabel.Text = "Pause Download all before starting the persistent queue";
            return;
        }
        if (_gallerySearchInProgress)
        {
            _view.GalleryStatusLabel.Text = "Wait until the gallery finishes loading before starting downloads";
            return;
        }
        await _galleryQueueInitialization;
        if (_galleryDownloadRunning)
            return;
        _galleryDownloadCancellation?.Dispose();
        _galleryDownloadCancellation = new CancellationTokenSource();
        _galleryDownloadRunning = true;
        UpdateGalleryQueueControlState();
        _view.GalleryStatusLabel.Text = "Downloading queued posts…";
        var queueCompletedAnyItem = false;
        try
        {
            var completedSinceQueueRefresh = 0;
            var progress = new Progress<GalleryDownloadProgress>(value =>
            {
                _view.GalleryQueueCurrentLabel.Text = value.SourceId is null
                    ? "Preparing download…"
                    : $"{value.SourceId} · post #{value.PostId}";
                _view.GalleryQueueSpeedLabel.Text = DisplayFormat.Rate(value.BytesPerSecond);
                var total = value.TotalBytes.GetValueOrDefault();
                _view.GalleryQueueProgressBar.IsIndeterminate = total <= 0;
                _view.GalleryQueueProgressBar.Value = total > 0
                    ? Math.Clamp(value.BytesReceived * 100d / total, 0d, 100d)
                    : 0;
                var concurrency = value.SourceId is null
                    ? (Current: 0, Maximum: 0, Active: 0)
                    : _galleryQueueViewModel.GetConcurrencyStatus(value.SourceId);
                var concurrencyText = concurrency.Maximum > 0
                    ? $" · {concurrency.Active}/{concurrency.Current} active (max {concurrency.Maximum})"
                    : string.Empty;
                _view.GalleryQueueProgressDetailLabel.Text = (total > 0
                    ? $"{DisplayFormat.Bytes(value.BytesReceived)} / {DisplayFormat.Bytes(total)}"
                    : $"{DisplayFormat.Bytes(value.BytesReceived)} downloaded") + concurrencyText;
                if (value.IsCompleted)
                {
                    queueCompletedAnyItem = true;
                    if (++completedSinceQueueRefresh >= 50)
                    {
                        completedSinceQueueRefresh = 0;
                        RefreshGalleryQueueView();
                    }
                }
            });

            // Every provider has its own adaptive request budget, so independent queues can run together.
            await Task.WhenAll(_galleryProviders.Providers.Select(provider =>
                _galleryQueueViewModel.ProcessPendingAsync(
                    provider, _galleryDownloadCancellation.Token, progress)));
            _view.GalleryStatusLabel.Text = "Download queue completed";
        }
        catch (OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text = "Download queue paused";
        }
        catch (Exception ex)
        {
            _view.GalleryStatusLabel.Text = $"Queue failed: {ex.Message}";
        }
        finally
        {
            _galleryDownloadRunning = false;
            _galleryDownloadCancellation?.Dispose();
            _galleryDownloadCancellation = null;
            RefreshGalleryQueueView();
            if (queueCompletedAnyItem)
                await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        }
    }

    private void PauseGalleryDownloads()
    {
        _galleryDownloadCancellation?.Cancel();
        _view.GalleryStatusLabel.Text = "Pausing download queue…";
    }

    private async Task RemoveSelectedGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        var selected = _view.GalleryQueueList.SelectedItems?
            .OfType<GalleryDownloadQueueItem>().ToArray() ?? [];
        if (selected.Length == 0)
        {
            _view.GalleryStatusLabel.Text = "Select queue items to remove";
            return;
        }
        var removeResult = await _galleryQueueViewModel.RemoveAsync(
            selected.Select(x => (x.SourceId, x.PostId)));
        if (removeResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text =
                $"Queue items could not be removed · {removeResult.Error!.Message}";
            return;
        }

        RefreshGalleryQueueView();
        _view.GalleryStatusLabel.Text = $"Removed {removeResult.Value} queue item(s)";
    }

    private async Task ClearCompletedGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        var completed = _galleryQueueViewModel.Items
            .Where(x => x.Status == GalleryDownloadStatus.Completed)
            .Select(x => (x.SourceId, x.PostId)).ToArray();
        var removeResult = await _galleryQueueViewModel.RemoveAsync(completed);
        if (removeResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text =
                $"Completed queue items could not be removed · {removeResult.Error!.Message}";
            return;
        }

        RefreshGalleryQueueView();
        _view.GalleryStatusLabel.Text = $"Removed {removeResult.Value} completed item(s)";
    }

    private async Task ClearAllGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        _galleryDownloadCancellation?.Cancel();
        while (_galleryDownloadRunning)
            await Task.Delay(50);
        var clearResult = await _galleryQueueViewModel.ClearAllAsync();
        if (clearResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text = $"Queue could not be cleared · {clearResult.Error!.Message}";
            return;
        }

        RefreshGalleryQueueView();
        _view.GalleryStatusLabel.Text = $"Queue cleared · removed {clearResult.Value} item(s)";
        _view.GalleryQueueCurrentLabel.Text = "Waiting for downloads";
        _view.GalleryQueueSpeedLabel.Text = "0 B/s";
        _view.GalleryQueueProgressBar.Value = 0;
        _view.GalleryQueueProgressDetailLabel.Text = "No active file";
    }

    private async Task RetryFailedGalleryDownloadsAsync()
    {
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync())
            return;
        var failed = _galleryQueueViewModel.Items
            .Where(x => x.Status is GalleryDownloadStatus.Failed or GalleryDownloadStatus.Unavailable)
            .Select(x => x.Post)
            .ToArray();
        if (failed.Length == 0)
        {
            _view.GalleryStatusLabel.Text = "No failed or unavailable downloads to retry";
            return;
        }
        var enqueueResult = await _galleryQueueViewModel.EnqueueResultAsync(failed, _galleryDestination!);
        if (enqueueResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text =
                $"Failed items could not be requeued · {enqueueResult.Error!.Message}";
            return;
        }

        RefreshGalleryQueueView();
        _view.GalleryStatusLabel.Text = $"Retrying {enqueueResult.Value} failed / unavailable posts";
        await ResumeGalleryDownloadsAsync();
    }

    private void RefreshGalleryQueueView()
    {
        _galleryQueueViewModel.Refresh();
        var items = _galleryQueueViewModel.Items;
        _view.GalleryQueueList.ItemsSource = items;
        var pending = _galleryQueueViewModel.PendingCount;
        var completed = _galleryQueueViewModel.CompletedCount;
        var failed = _galleryQueueViewModel.FailedCount;
        var unavailable = _galleryQueueViewModel.UnavailableCount;
        var summary = $"{pending} pending · {completed} completed · {failed} failed · {unavailable} unavailable";
        _view.GalleryQueueSummaryLabel.Text = summary;
        _view.GalleryInlineQueueSummaryLabel.Text = summary;
        _view.GalleryQueueFooterLabel.Text =
            $"{items.Count} total · {completed + failed + unavailable} processed · queue is saved automatically";
        UpdateGalleryQueueControlState();
    }
}
