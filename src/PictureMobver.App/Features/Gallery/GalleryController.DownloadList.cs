using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Builds the download list (all result pages of the selected sources), shows the manifest
/// confirmation dialog and enqueues the missing posts. The persistent queue itself is owned by
/// <see cref="GalleryDownloadQueuePresenter"/>.
/// </summary>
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
        await _queuePresenter.Initialization;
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
            var confirmation = await GalleryQueueConfirmationDialog.ShowAsync(
                _owner,
                new GalleryQueueManifest(
                    allPosts.Count, alreadyQueued, localCount, newCandidates, sourceBreakdown,
                    startPage, maxPages, requestedPageLimit > 0, scanComplete, scanWarnings));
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
            _queuePresenter.Refresh();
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
}