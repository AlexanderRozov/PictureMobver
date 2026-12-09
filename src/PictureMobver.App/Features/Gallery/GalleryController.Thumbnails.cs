using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Imaging;
using System.Threading.Channels;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private int _galleryThumbnailSettledCount;
    private int _galleryThumbnailLoadedCount;
    private int _galleryThumbnailErrorCount;

    private void RestartGalleryThumbnailPipeline()
    {
        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailsCancellation?.Dispose();
        _galleryThumbnailsCancellation = new CancellationTokenSource();
        _galleryThumbnailGeneration++;
        _galleryThumbnailBatchLoading = false;
        _galleryThumbnailRestoreLoading = false;
        _galleryThumbnailBitmapCache.Clear();
        foreach (var item in _galleryPosts)
        {
            item.ReleaseThumbnail();
            item.ThumbnailLoaded = false;
            item.ThumbnailFailed = false;
        }

        _galleryThumbnailNextIndex = 0;
        Interlocked.Exchange(ref _galleryThumbnailLoadedCount, 0);
        Interlocked.Exchange(ref _galleryThumbnailErrorCount, 0);
        Interlocked.Exchange(ref _galleryThumbnailSettledCount, 0);
        _galleryThumbnailViewportPrioritySeen.Clear();
        if (_view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true)
            _ = LoadNextGalleryThumbnailBatchAsync();
        else
            _ = RestoreVisibleGalleryThumbnailWindowAsync();
    }

    private void AttachGalleryResultsScrollViewer()
    {
        if (_galleryResultsScrollViewer is not null)
            return;
        _galleryResultsScrollViewer = _view.GalleryResultsList.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        if (_galleryResultsScrollViewer is not null)
        {
            _galleryResultsScrollViewer.ScrollChanged += OnGalleryResultsScrollChanged;
            if (_galleryRestoreScrollOffset > 0)
                _galleryResultsScrollViewer.Offset = new Vector(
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
        _view.GalleryStatusLabel.Text =
            $"Large result set (~{estimatedTotal:N0}+) · thumbnail downloads disabled to reduce disk/network I/O";
        _view.GallerySearchProgressBar.IsVisible = false;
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
        if (window.Length == 0)
            return;
        foreach (var item in window)
            _galleryThumbnailBitmapCache.Touch(item);

        var missing = window.Where(item => item.Thumbnail is null && !item.ThumbnailFailed).ToArray();
        if (missing.Length == 0)
            return;

        _galleryThumbnailRestoreLoading = true;
        try
        {
            await LoadGalleryThumbnailsAsync(
                missing, _galleryThumbnailsCancellation?.Token ?? CancellationToken.None);
        }
        finally
        {
            _galleryThumbnailRestoreLoading = false;
        }
    }

    private async Task LoadNextGalleryThumbnailBatchAsync()
    {
        if (_galleryThumbnailsSuppressedForLargeResult ||
            _view.GalleryBackgroundThumbnailsCheckBox.IsChecked != true ||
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
                if (_view.GalleryBackgroundThumbnailsCheckBox.IsChecked != true)
                    break;
                token.ThrowIfCancellationRequested();
                if (generation != _galleryThumbnailGeneration)
                    return;

                // Promote newly visible, not-yet-fetched items ahead of the sequential
                // background cursor. The same bounded worker pool handles both priorities.
                var visiblePriority = GetVisibleGalleryThumbnailWindow()
                    .Where(item => item.Thumbnail is null &&
                                   !item.ThumbnailFailed &&
                                   _galleryThumbnailViewportPrioritySeen.Add(item))
                    .Take(Math.Min(24, GalleryThumbnailBatchSize))
                    .ToArray();
                var prioritized = visiblePriority.ToHashSet();
                var background = new List<GalleryPostPreview>(
                    GalleryThumbnailBatchSize - visiblePriority.Length);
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

                if (generation != _galleryThumbnailGeneration)
                    return;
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
            if (_view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true &&
                !_galleryThumbnailBatchLoading &&
                _galleryThumbnailNextIndex < _galleryThumbnailItems.Count)
                _ = LoadNextGalleryThumbnailBatchAsync();
            SaveGalleryBrowserState();
            if (_galleryThumbnailNextIndex >= items.Count &&
                string.Equals(_view.GalleryStatusLabel.Text?.Split('·')[0].Trim(),
                    "Loading gallery thumbnails", StringComparison.Ordinal))
            {
                if (!_downloadAllRunning)
                    _view.GalleryStatusLabel.Text = $"Gallery thumbnails processed · {items.Count:N0}/{items.Count:N0}";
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
            catch (OperationCanceledException)
            {
            }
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
                                if (token.IsCancellationRequested)
                                {
                                    bitmap.Dispose();
                                }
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
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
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
            catch (OperationCanceledException)
            {
            }
        }

        var producer = ProduceAsync();
        var consumers = Enumerable.Range(0, concurrency)
            .Select(_ => ConsumeAsync())
            .ToArray();

        try
        {
            await Task.WhenAll(consumers.Append(producer));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private int GetGalleryThumbnailConcurrency() =>
        Math.Clamp((int)Math.Round(_view.GalleryThumbnailConcurrencySlider.Value), 1, 8);

    private void UpdateGalleryThumbnailCounters()
    {
        var found = _galleryPosts.Count;
        var loaded = Volatile.Read(ref _galleryThumbnailLoadedCount);
        var errors = Volatile.Read(ref _galleryThumbnailErrorCount);
        var remaining = Math.Max(0, found - loaded - errors);
        _view.GalleryThumbnailStatsLabel.Text =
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
        _view.GallerySearchProgressBar.IsVisible = true;
        _view.GallerySearchProgressBar.IsIndeterminate = false;
        _view.GallerySearchProgressBar.Value =
            total == 0 ? 100 : Math.Clamp(settled * 100d / total, 0d, 100d);
        if (!_downloadAllRunning && !_galleryLoadingPauseGate.IsPaused)
            _view.GalleryStatusLabel.Text = $"Loading gallery thumbnails · {settled:N0}/{total:N0} settled";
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
                        using var tile = SkiaGalleryThumbnailRenderer.DecodeGalleryTileBitmap(localStream, tileSize: 256);
                        return SkiaPreviewBitmapFactory.Create(tile);
                    }, token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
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

                await using var requestPermit =
                    await _galleryQueueViewModel.AcquireProviderRequestAsync(sourceId, token);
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
            catch (OperationCanceledException)
            {
                throw;
            }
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
        return await Task.Run(() =>
            DecodeAndCreateThumbnailBitmap(bitmapStream), token);
    }

    private static Bitmap DecodeAndCreateThumbnailBitmap(Stream stream)
    {
        using var tile = SkiaGalleryThumbnailRenderer.DecodeGalleryTileBitmap(stream, tileSize: 256);
        return SkiaPreviewBitmapFactory.Create(tile);
    }
}
