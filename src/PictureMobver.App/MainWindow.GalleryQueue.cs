using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.App.Features.Duplicates;
using PictureMobver.App.Features.Retouch.Views;
using PictureMobver.Application.Catalog;
using PictureMobver.Application.Sources;
using PictureMobver.Core;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Core.Duplicates;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.Infrastructure.Duplicates;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Text.Json;

namespace PictureMobver.App;

public sealed partial class MainWindow
{
    private static async Task<GallerySearchPage> SearchGalleryPageWithRetriesAsync(
        IGallerySourceProvider provider,
        GallerySearchRequest request)
    {
        const int maxAttempts = 3;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                return await provider.SearchAsync(request);
            }
            catch (HttpRequestException ex) when (IsTransientGalleryHttpFailure(ex) && attempt < maxAttempts)
            {
                lastError = ex;
            }
            catch (IOException ex) when (attempt < maxAttempts)
            {
                lastError = ex;
            }
            catch (TimeoutException ex) when (attempt < maxAttempts)
            {
                lastError = ex;
            }
            catch (TaskCanceledException ex) when (attempt < maxAttempts)
            {
                // HttpClient timeouts are retryable; user cancellation is not used by this scan.
                lastError = ex;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(750 * attempt));
        }

        throw new IOException(
            $"Could not read page {request.Page} from {provider.DisplayName} after {maxAttempts} attempts.",
            lastError);
    }

    private async Task EnqueueGalleryResultsAsync()
    {
        if (_gallerySearchInProgress) { GalleryStatusLabel.Text = "Wait until the gallery finishes loading before building the download list"; return; }
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);

        var providers = GetSelectedGalleryProviders();
        if (providers.Count == 0)
        {
            GalleryStatusLabel.Text = "Select at least one gallery source";
            return;
        }

        if (!int.TryParse(GalleryDownloadStartPageInput.Text, out var startPage) || startPage < 1 || startPage > 100_000)
        {
            GalleryStatusLabel.Text = "Start page must be between 1 and 100000";
            return;
        }
        if (!int.TryParse(GalleryDownloadImageLimitInput.Text, out var imageLimit) || imageLimit < 0 || imageLimit > 1_000_000)
        {
            GalleryStatusLabel.Text = "Image limit must be between 0 and 1000000 (0 means all)";
            return;
        }
        if (!int.TryParse(GalleryDownloadPageLimitInput.Text, out var requestedPageLimit) ||
            requestedPageLimit < 0 || requestedPageLimit > 100_000)
        {
            GalleryStatusLabel.Text = "Page limit must be between 0 and 100000 (0 = automatic, up to 2500 pages)";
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

        GalleryDownloadAllButton.IsEnabled = false;
        try
        {
            foreach (var provider in providers)
            {
                var stopSource = false;
                var reachedPageLimit = false;
                for (var firstPageNumber = startPage;
                     firstPageNumber < startPage + maxPages && !stopSource;
                     firstPageNumber += GallerySearchPageConcurrency)
                {
                    if (imageLimit > 0 && allPosts.Count >= imageLimit) break;

                    var pageNumbers = Enumerable.Range(firstPageNumber, GallerySearchPageConcurrency)
                        .Where(pageNumber => pageNumber < startPage + maxPages)
                        .ToArray();
                    GalleryStatusLabel.Text =
                        $"Building list · {provider.DisplayName} · pages {pageNumbers[0]}–{pageNumbers[^1]} · " +
                        $"{allPosts.Count:N0}/{(imageLimit == 0 ? "all" : imageLimit.ToString("N0"))} collected…";

                    GallerySearchPage[] pageBatch;
                    try
                    {
                        pageBatch = await Task.WhenAll(pageNumbers.Select(pageNumber =>
                            SearchGalleryPageWithRetriesAsync(
                                provider, new GallerySearchRequest(query, pageNumber, pageSize))));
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
                        foreach (var post in page.Posts)
                        {
                            if (seen.Add((post.SourceId, post.Id)))
                                allPosts.Add(post);
                            if (imageLimit > 0 && allPosts.Count >= imageLimit) break;
                        }

                        if ((imageLimit > 0 && allPosts.Count >= imageLimit) ||
                            !page.HasMore || page.Posts.Count == 0)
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
            var alreadyQueuedKeys = _galleryQueue.Items
                .Select(item => (item.SourceId, item.PostId))
                .ToHashSet();
            var alreadyQueued = allPosts.Count(post => alreadyQueuedKeys.Contains((post.SourceId, post.Id)));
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
                allPosts.Count, alreadyQueued, localCount, newCandidates, sourceBreakdown, startPage, maxPages,
                requestedPageLimit > 0, scanComplete, scanWarnings);
            if (!confirmation)
            {
                GalleryStatusLabel.Text = $"List preview cancelled · {allPosts.Count:N0} collected · queue unchanged";
                return;
            }

            var allowedPosts = allPosts.Where(IsDownloadExtensionAllowed).ToArray();
            var ignoredByExtension = allPosts.Count - allowedPosts.Length;
            var missingPosts = allowedPosts.Where(post =>
                !_localGalleryFileIndex.TryGet(post.SourceId, post.Id, out _)).ToArray();
            var added = missingPosts.Length == 0
                ? 0
                : await _galleryQueue.EnqueueAsync(missingPosts, _galleryDestination!);
            RefreshGalleryQueueView();
            GalleryStatusLabel.Text = scanWarnings.Count > 0
                ? $"Partial list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · stopped at source page errors"
                : scanComplete
                    ? $"List added · {allPosts.Count:N0} unique · {localCount:N0} already local · {ignoredByExtension:N0} ignored by extension · {alreadyQueued:N0} already queued · {added:N0} new · downloads not started"
                    : requestedPageLimit > 0
                        ? $"Limited list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · stopped at {maxPages:N0} pages per source"
                        : $"Partial list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · safety limit reached";
            MainTabs.SelectedIndex = 2;
        }
        catch (Exception ex)
        {
            GalleryStatusLabel.Text = $"List building failed · {allPosts.Count:N0} collected but not queued: {ex.Message}";
        }
        finally
        {
            GalleryDownloadAllButton.IsEnabled = true;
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
            Text = $"Start page: {startPage:N0}\nPage depth per source: {(userSelectedPageLimit ? maxPagesPerSource.ToString("N0") : "until end / safety cap")}\nUnique posts collected: {uniqueCount:N0}\nAlready present in queue: {alreadyQueued:N0}\nAlready available locally: {alreadyLocal:N0}\nNew queue candidates: {newCandidates:N0}",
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
            Text = "SHA-256 content duplicates are checked when the file is downloaded. Posts already in the queue are counted above. No downloads will start automatically.",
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
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task ChangeGalleryQueueOrderAsync()
    {
        if (_isApplyingQueueOrder) return;
        var order = GalleryQueueOrderComboBox.SelectedIndex switch
        {
            1 => GalleryDownloadOrder.NewestFirst,
            2 => GalleryDownloadOrder.PostIdAscending,
            3 => GalleryDownloadOrder.PostIdDescending,
            _ => GalleryDownloadOrder.OldestFirst
        };
        await _galleryQueueInitialization;
        await _galleryQueue.SetOrderAsync(order);
        var label = GalleryQueueOrderComboBox.SelectedIndex switch
        {
            1 => "newest first · from end",
            2 => "post ID ascending",
            3 => "post ID descending",
            _ => "oldest first"
        };
        GalleryQueueFooterLabel.Text = $"Queue order saved · {label}";
    }

    private async Task ResumeGalleryDownloadsAsync()
    {
        if (_downloadAllRunning)
        {
            GalleryStatusLabel.Text = "Pause Download all before starting the persistent queue";
            return;
        }
        if (_gallerySearchInProgress) { GalleryStatusLabel.Text = "Wait until the gallery finishes loading before starting downloads"; return; }
        await _galleryQueueInitialization;
        if (_galleryDownloadRunning) return;
        _galleryDownloadCancellation?.Dispose();
        _galleryDownloadCancellation = new CancellationTokenSource();
        _galleryDownloadRunning = true;
        UpdateGalleryQueueControlState();
        GalleryStatusLabel.Text = "Downloading queued posts…";
        var queueCompletedAnyItem = false;
        try
        {
            var completedSinceQueueRefresh = 0;
            var progress = new Progress<GalleryDownloadProgress>(value =>
            {
                GalleryQueueCurrentLabel.Text = value.SourceId is null
                    ? "Preparing download…"
                    : $"{value.SourceId} · post #{value.PostId}";
                GalleryQueueSpeedLabel.Text = FormatTransferRate(value.BytesPerSecond);
                var total = value.TotalBytes.GetValueOrDefault();
                GalleryQueueProgressBar.IsIndeterminate = total <= 0;
                GalleryQueueProgressBar.Value = total > 0
                    ? Math.Clamp(value.BytesReceived * 100d / total, 0d, 100d)
                    : 0;
                var concurrency = value.SourceId is null
                    ? (Current: 0, Maximum: 0, Active: 0)
                    : _galleryQueue.GetConcurrencyStatus(value.SourceId);
                var concurrencyText = concurrency.Maximum > 0
                    ? $" · {concurrency.Active}/{concurrency.Current} active (max {concurrency.Maximum})"
                    : string.Empty;
                GalleryQueueProgressDetailLabel.Text = (total > 0
                    ? $"{FormatByteCount(value.BytesReceived)} / {FormatByteCount(total)}"
                    : $"{FormatByteCount(value.BytesReceived)} downloaded") + concurrencyText;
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
                _galleryQueue.ProcessPendingAsync(provider, _galleryDownloadCancellation.Token, progress)));
            GalleryStatusLabel.Text = "Download queue completed";
        }
        catch (OperationCanceledException) { GalleryStatusLabel.Text = "Download queue paused"; }
        catch (Exception ex) { GalleryStatusLabel.Text = $"Queue failed: {ex.Message}"; }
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
        GalleryStatusLabel.Text = "Pausing download queue…";
    }

    private async Task RemoveSelectedGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        var selected = GalleryQueueList.SelectedItems?.OfType<GalleryDownloadQueueItem>().ToArray() ?? [];
        if (selected.Length == 0) { GalleryStatusLabel.Text = "Select queue items to remove"; return; }
        var removed = await _galleryQueue.RemoveAsync(selected.Select(x => (x.SourceId, x.PostId)));
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Removed {removed} queue item(s)";
    }

    private async Task ClearCompletedGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        var completed = _galleryQueue.Items
            .Where(x => x.Status == GalleryDownloadStatus.Completed)
            .Select(x => (x.SourceId, x.PostId)).ToArray();
        var removed = await _galleryQueue.RemoveAsync(completed);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Removed {removed} completed item(s)";
    }

    private async Task ClearAllGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        _galleryDownloadCancellation?.Cancel();
        while (_galleryDownloadRunning) await Task.Delay(50);
        var removed = await _galleryQueue.ClearAsync();
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Queue cleared · removed {removed} item(s)";
        GalleryQueueCurrentLabel.Text = "Waiting for downloads";
        GalleryQueueSpeedLabel.Text = "0 B/s";
        GalleryQueueProgressBar.Value = 0;
        GalleryQueueProgressDetailLabel.Text = "No active file";
    }

    private async Task RetryFailedGalleryDownloadsAsync()
    {
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        var failed = _galleryQueue.Items
            .Where(x => x.Status is global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Failed
                or global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Unavailable)
            .Select(x => x.Post)
            .ToArray();
        if (failed.Length == 0) { GalleryStatusLabel.Text = "No failed or unavailable downloads to retry"; return; }
        var added = await _galleryQueue.EnqueueAsync(failed, _galleryDestination!);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Retrying {added} failed / unavailable posts";
        await ResumeGalleryDownloadsAsync();
    }

    private void RefreshGalleryQueueView()
    {
        var items = _galleryQueue.Items;
        GalleryQueueList.ItemsSource = items;
        var pending = items.Count(x => x.Status is global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Pending or global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Downloading);
        var completed = items.Count(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Completed);
        var failed = items.Count(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Failed);
        var unavailable = items.Count(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Unavailable);
        GalleryQueueSummaryLabel.Text = $"{pending} pending · {completed} completed · {failed} failed · {unavailable} unavailable";
        GalleryInlineQueueSummaryLabel.Text = $"{pending} pending · {completed} completed · {failed} failed · {unavailable} unavailable";
        GalleryQueueFooterLabel.Text = $"{items.Count} total · {completed + failed + unavailable} processed · queue is saved automatically";
        UpdateGalleryQueueControlState();
    }

    private IReadOnlyList<IGallerySourceProvider> GetSelectedGalleryProviders() =>
        _galleryProviders.Providers
            .Where(provider => _selectedGallerySourceIds.Contains(provider.SourceId))
            .OrderBy(provider => provider.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private IGallerySourceProvider GetSelectedGalleryProvider() =>
        GetSelectedGalleryProviders().FirstOrDefault()
        ?? throw new InvalidOperationException("Select at least one gallery source.");
}
