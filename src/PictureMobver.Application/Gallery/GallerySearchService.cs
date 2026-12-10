using System.Collections.Concurrent;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>
/// Executes the complete multi-provider gallery aggregation policy: page walking,
/// E-Hentai sequential pagination, Gelbooru ID-window continuation, safety limits,
/// totals, excluded-tag filtering and streaming discovery callbacks.
/// The host supplies only UI progress and lifecycle hooks, never search rules.
/// </summary>
public sealed class GallerySearchService
{
    private const int GelbooruSearchWindowLimit = 8_400; // 42 HTML posts × 200 pages
    private const int MaxGelbooruCursorWindows = 100;
    private const int MaxConcurrentProviderSearches = 3;

    private readonly SearchGalleryPageUseCase _searchPage;

    public GallerySearchService(SearchGalleryPageUseCase searchPage) =>
        _searchPage = searchPage ?? throw new ArgumentNullException(nameof(searchPage));

    public async Task<GallerySearchOutcome> SearchAsync(
        IReadOnlyList<IGallerySourceProvider> providers,
        GallerySearchCriteria criteria,
        GallerySearchOptions options,
        GallerySearchCallbacks? callbacks = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(criteria);
        ArgumentNullException.ThrowIfNull(options);
        callbacks ??= new GallerySearchCallbacks();

        var query = criteria.BuildQuery();
        var results = new GallerySourceSearchResult[providers.Count];
        var livePostKeys = new ConcurrentDictionary<(string SourceId, long Id), byte>();

        // Search independent providers concurrently. A slow or unreachable first source
        // must not prevent the remaining selected galleries from producing visible posts.
        // Keep the fan-out bounded because each provider may also request several pages.
        using var providerConcurrency = new SemaphoreSlim(
            Math.Max(1, Math.Min(MaxConcurrentProviderSearches, providers.Count)));
        var providerTasks = providers
            .Select((provider, index) => SearchOneProviderAsync(provider, index))
            .ToArray();

        await Task.WhenAll(providerTasks);
        return new GallerySearchOutcome(results, options.NormalizedPage, query);

        async Task SearchOneProviderAsync(IGallerySourceProvider provider, int index)
        {
            await providerConcurrency.WaitAsync(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                results[index] = options.NavigateOnly
                    ? await SearchSinglePageAsync(provider, criteria, query, options, cancellationToken)
                    : await SearchProviderAsync(
                        provider, criteria, query, options, callbacks, livePostKeys, cancellationToken);
            }
            finally
            {
                providerConcurrency.Release();
            }
        }
    }

    private async Task<GallerySourceSearchResult> SearchSinglePageAsync(
        IGallerySourceProvider provider,
        GallerySearchCriteria criteria,
        string query,
        GallerySearchOptions options,
        CancellationToken cancellationToken)
    {
        GallerySearchPage page;
        try
        {
            page = await _searchPage.ExecuteAsync(
                provider.SourceId,
                new GallerySearchRequest(query, options.NormalizedPage, options.NormalizedPageSize),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new GallerySourceSearchResult(
                provider.SourceId,
                provider.DisplayName,
                [],
                null,
                false,
                null,
                false,
                [$"{provider.DisplayName}: search failed: {exception.Message}"]);
        }

        return new GallerySourceSearchResult(
            provider.SourceId,
            provider.DisplayName,
            page.Posts,
            page.TotalCount,
            page.IsTotalCountExact,
            page.TotalPages,
            page.HasMore,
            []);
    }

    private async Task<GallerySourceSearchResult> SearchProviderAsync(
        IGallerySourceProvider provider,
        GallerySearchCriteria criteria,
        string query,
        GallerySearchOptions options,
        GallerySearchCallbacks callbacks,
        ConcurrentDictionary<(string SourceId, long Id), byte> livePostKeys,
        CancellationToken cancellationToken)
    {
        // Gelbooru limits a single search window on some deployments even when the site
        // contains more matching posts. Walk the result set in stable ID ranges instead
        // of silently truncating it.
        var canUseGelbooruCursor = provider.SourceId.Equals("gelbooru", StringComparison.OrdinalIgnoreCase) &&
            !query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(term => term.StartsWith("id:", StringComparison.OrdinalIgnoreCase));
        var activeQuery = canUseGelbooruCursor ? BuildGelbooruCursorQuery(query) : query;

        var allProviderPosts = new List<GalleryPost>();
        var seenPostIds = new HashSet<long>();
        var cursorWindows = 0;
        GallerySearchPage? summaryMetadataPage = null;
        long estimatedCountAcrossWindows = 0;
        var allWindowsHaveEstimatedCount = true;
        var incompleteReasons = new List<string>();
        var reachedGelbooruWindowBoundary = false;
        var earlyTerminationReason = (string?)null;
        GallerySearchPage? finalPage = null;

        while (true)
        {
            var chunkPosts = new List<GalleryPost>();
            GallerySearchPage? lastPage = null;
            GallerySearchPage? windowFirstPage = null;
            var stopLoading = false;
            var reachedSafetyLimit = false;
            earlyTerminationReason = null;

            var providerPageLimit = options.PageLimit is > 0
                ? Math.Min(options.NormalizedSafetyPageLimit, options.PageLimit.Value)
                : options.NormalizedSafetyPageLimit;

            // E-Hentai pagination is cursor-based. Danbooru also serializes searches
            // internally and builds later pages from a shared sequential cache; queuing
            // several page requests only makes their timeout include semaphore wait time.
            var requiresSequentialPages =
                provider.SourceId.Equals("e-hentai", StringComparison.OrdinalIgnoreCase) ||
                provider.SourceId.Equals("danbooru", StringComparison.OrdinalIgnoreCase);
            var requiresCursorPages = provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase);
            var pageConcurrency = requiresSequentialPages || requiresCursorPages
                ? 1
                : options.NormalizedPageConcurrency;
            string? providerCursor = null;

            for (var firstPageNumber = 1;
                 firstPageNumber <= providerPageLimit && !stopLoading;
                 firstPageNumber += pageConcurrency)
            {
                await WaitWhilePausedAsync(callbacks, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                var pageNumbers = Enumerable.Range(firstPageNumber, pageConcurrency)
                    .Where(pageNumber => pageNumber <= providerPageLimit)
                    .ToArray();

                callbacks.OnProgress?.Invoke(new GallerySearchProgress(
                    provider.SourceId,
                    provider.DisplayName,
                    pageNumbers[0],
                    pageNumbers[^1],
                    allProviderPosts.Count));

                var pendingPages = pageNumbers.Select(async pageNumber =>
                {
                    try
                    {
                        var page = await _searchPage.ExecuteAsync(
                            provider.SourceId,
                            new GallerySearchRequest(activeQuery, pageNumber, options.NormalizedPageSize) { Cursor = providerCursor },
                            cancellationToken);
                        return (PageNumber: pageNumber, Page: page, Error: (Exception?)null);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        return (PageNumber: pageNumber, Page: (GallerySearchPage?)null, Error: exception);
                    }
                }).ToList();

                // Surface each response immediately. Keep merging in page order so result
                // order, early-stop rules and cursor pagination remain deterministic even
                // when a later page responds before an earlier one.
                var completedPages = new SortedDictionary<int, (int PageNumber, GallerySearchPage? Page, Exception? Error)>();
                var nextPageToMerge = pageNumbers[0];
                var completedRequests = 0;

                while (pendingPages.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var completedTask = await Task.WhenAny(pendingPages);
                    pendingPages.Remove(completedTask);
                    var batchItem = await completedTask;
                    completedRequests++;

                    callbacks.OnPageCompleted?.Invoke(new GallerySearchPageProgress(
                        provider.SourceId,
                        provider.DisplayName,
                        batchItem.PageNumber,
                        pageNumbers[0],
                        pageNumbers[^1],
                        completedRequests,
                        pageNumbers.Length,
                        batchItem.Page?.Posts.Count ?? 0,
                        batchItem.Page?.TotalCount,
                        batchItem.Page?.IsTotalCountExact ?? false,
                        batchItem.Page?.TotalPages,
                        batchItem.Page?.HasMore ?? false,
                        batchItem.Error?.Message));

                    completedPages.Add(batchItem.PageNumber, batchItem);

                    while (!stopLoading && completedPages.Remove(nextPageToMerge, out var readyPage))
                    {
                        if (readyPage.Error is { } pageError)
                        {
                            earlyTerminationReason =
                                $"page {readyPage.PageNumber} failed: {pageError.Message}";
                            stopLoading = true;
                            break;
                        }

                        var page = readyPage.Page!;
                        if (requiresCursorPages)
                            providerCursor = page.NextCursor;
                        summaryMetadataPage ??= page;
                        windowFirstPage ??= page;
                        lastPage = page;

                        if (callbacks.OnPageMerged is { } onPageMerged)
                            await onPageMerged(page, allProviderPosts.Count, cancellationToken);

                        foreach (var post in page.Posts)
                        {
                            if (!seenPostIds.Add(post.Id))
                                continue;

                            chunkPosts.Add(post);
                            allProviderPosts.Add(post);

                            // Keep the entire discovered set available to the UI. Include/exclude
                            // filters are mutable while a search is running, so applying them here
                            // would permanently discard posts that the user may want to reveal later.
                            if (livePostKeys.TryAdd((post.SourceId, post.Id), 0) &&
                                callbacks.OnPostDiscovered is { } onPostDiscovered)
                            {
                                await onPostDiscovered(post, page.Page, cancellationToken);
                            }
                        }

                        var providerStillHasPages = page.TotalPages.HasValue && page.Page < page.TotalPages.Value;
                        if (page.Posts.Count == 0)
                        {
                            if (requiresCursorPages && page.NextCursor is not null)
                            {
                                // A Pinterest page can contain only unsupported media types
                                // (for example video Pins). Keep following its bookmark.
                                nextPageToMerge++;
                                continue;
                            }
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

                        nextPageToMerge++;
                    }
                }

                await WaitWhilePausedAsync(callbacks, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                if (options.PageLimit is > 0 &&
                    firstPageNumber + pageNumbers.Length > options.PageLimit.Value)
                {
                    stopLoading = true;
                }
                else if (options.ImageLimit is > 0 &&
                         callbacks.HasReachedImageLimit?.Invoke() == true)
                {
                    stopLoading = true;
                }
                else if (!stopLoading &&
                         firstPageNumber + pageNumbers.Length > options.NormalizedSafetyPageLimit)
                {
                    reachedSafetyLimit = true;
                }
            }

            if (!stopLoading && lastPage is not null &&
                (lastPage.HasMore ||
                 (lastPage.TotalPages.HasValue && lastPage.Page < lastPage.TotalPages.Value)))
                reachedSafetyLimit = true;

            finalPage = lastPage;

            if (windowFirstPage?.TotalCount is long windowEstimate)
                estimatedCountAcrossWindows += windowEstimate;
            else
                allWindowsHaveEstimatedCount = false;

            if (reachedSafetyLimit)
            {
                incompleteReasons.Add(
                    $"{provider.DisplayName}: safety limit reached ({options.NormalizedSafetyPageLimit:N0} pages in one ID range)");
                break;
            }

            var minPostId = chunkPosts.Count > 0 ? chunkPosts.Min(post => post.Id) : 0;
            reachedGelbooruWindowBoundary =
                chunkPosts.Count >= GelbooruSearchWindowLimit ||
                (lastPage?.Page >= 200 && chunkPosts.Count > 0);
            var imageLimitReached = options.ImageLimit is > 0 &&
                callbacks.HasReachedImageLimit?.Invoke() == true;
            var shouldContinueById = canUseGelbooruCursor &&
                options.PageLimit is not > 0 &&
                !imageLimitReached &&
                reachedGelbooruWindowBoundary &&
                minPostId > 0 &&
                cursorWindows < MaxGelbooruCursorWindows;

            if (shouldContinueById)
            {
                activeQuery = $"{BuildStableGelbooruQuery(query)} id:<{minPostId} sort:id:desc";
                cursorWindows++;
                continue;
            }

            if (cursorWindows > 0 && chunkPosts.Count == 0 &&
                !(summaryMetadataPage is { IsTotalCountExact: true, TotalCount: long exactTotal } &&
                  exactTotal <= allProviderPosts.Count))
            {
                incompleteReasons.Add(
                    $"{provider.DisplayName}: the ID continuation returned no new posts; results beyond the server search window could not be verified");
            }

            if (earlyTerminationReason is not null)
                incompleteReasons.Add($"{provider.DisplayName}: {earlyTerminationReason}");

            if (canUseGelbooruCursor && reachedGelbooruWindowBoundary &&
                cursorWindows >= MaxGelbooruCursorWindows)
                incompleteReasons.Add(
                    $"{provider.DisplayName}: reached {MaxGelbooruCursorWindows} ID-range windows");

            break;
        }

        var hasExactTotal = summaryMetadataPage?.IsTotalCountExact == true;
        var aggregateTotal = hasExactTotal
            ? summaryMetadataPage?.TotalCount
            : allWindowsHaveEstimatedCount ? estimatedCountAcrossWindows : null;

        return new GallerySourceSearchResult(
            provider.SourceId,
            provider.DisplayName,
            allProviderPosts.ToArray(),
            aggregateTotal,
            hasExactTotal,
            summaryMetadataPage?.TotalPages,
            finalPage?.HasMore == true,
            incompleteReasons);
    }

    private static async ValueTask WaitWhilePausedAsync(
        GallerySearchCallbacks callbacks,
        CancellationToken cancellationToken)
    {
        if (callbacks.WaitWhilePaused is { } wait)
            await wait(cancellationToken);
    }

    private static string BuildGelbooruCursorQuery(string query) =>
        $"{BuildStableGelbooruQuery(query)} sort:id:desc";

    private static string BuildStableGelbooruQuery(string query) =>
        string.Join(' ', query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(term => !term.StartsWith("sort:", StringComparison.OrdinalIgnoreCase) &&
                           !term.StartsWith("order:", StringComparison.OrdinalIgnoreCase)));
}
