using PictureMobver.App.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Imaging;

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
        _thumbnailScheduler.Reset();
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

    private int[] GetVisibleGalleryThumbnailIndexes()
    {
        if (_galleryResultsScrollViewer is null || _galleryThumbnailItems.Count == 0)
            return [];

        return _thumbnailScheduler.GetVisibleIndexes(
            _galleryThumbnailItems.Count,
            _galleryResultsScrollViewer.Viewport.Width,
            _galleryResultsScrollViewer.Viewport.Height,
            _galleryResultsScrollViewer.Offset.Y);
    }

    private GalleryPostPreview[] GetVisibleGalleryThumbnailWindow() =>
        GetVisibleGalleryThumbnailIndexes()
            .Select(index => _galleryThumbnailItems[index])
            .ToArray();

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

                var itemStates = items
                    .Select(item => new GalleryThumbnailItemState(item.ThumbnailLoaded, item.ThumbnailFailed))
                    .ToArray();
                var batchIndexes = _thumbnailScheduler.CreateNextBatch(
                    itemStates,
                    GetVisibleGalleryThumbnailIndexes(),
                    GalleryThumbnailBatchSize,
                    maximumVisiblePriority: Math.Min(24, GalleryThumbnailBatchSize));
                if (batchIndexes.Length == 0)
                    break;

                var batch = batchIndexes.Select(index => items[index]).ToArray();

                await LoadGalleryThumbnailsAsync(batch, token);

                if (generation != _galleryThumbnailGeneration)
                    return;
                var batchSettled = batch.All(item => item.ThumbnailLoaded || item.ThumbnailFailed);
                if (!batchSettled)
                    break;

                itemStates = items
                    .Select(item => new GalleryThumbnailItemState(item.ThumbnailLoaded, item.ThumbnailFailed))
                    .ToArray();
                _thumbnailScheduler.AdvanceCursorPastSettled(itemStates);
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
                    _view.GalleryStatusLabel.Text = string.Format(Strings.Status_GalleryThumbnailsProcessed, items.Count, items.Count);
            }
        }
    }

    private async Task LoadGalleryThumbnailsAsync(
        IReadOnlyList<GalleryPostPreview> posts,
        CancellationToken token)
    {
        if (_galleryThumbnailsSuppressedForLargeResult || posts.Count == 0)
            return;

        var pending = posts.Where(item => item.Thumbnail is null).ToArray();
        if (pending.Length == 0)
            return;

        var previewByKey = pending
            .GroupBy(item => (item.Post.SourceId, item.Post.Id))
            .ToDictionary(group => group.Key, group => group.First());
        var galleryPosts = previewByKey.Values.Select(item => item.Post).ToArray();

        await _thumbnailCoordinator.LoadAsync(
            galleryPosts,
            GetGalleryThumbnailConcurrency(),
            async (post, cancellationToken) =>
            {
                var item = previewByKey[(post.SourceId, post.Id)];
                await _galleryLoadingPauseGate.WaitAsync(cancellationToken);
                return await TryLoadThumbnailAsync(item, cancellationToken);
            },
            async (post, bitmap, cancellationToken) =>
            {
                var item = previewByKey[(post.SourceId, post.Id)];
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        bitmap.Dispose();
                        return;
                    }

                    var wasSettled = item.ThumbnailLoaded || item.ThumbnailFailed;
                    item.Thumbnail = bitmap;
                    item.ThumbnailLoaded = true;
                    _galleryThumbnailBitmapCache.Touch(item);
                    if (!wasSettled)
                        ReportGalleryThumbnailProgress(_galleryThumbnailItems.Count, failed: false);
                });
            },
            async (post, exception, cancellationToken) =>
            {
                var item = previewByKey[(post.SourceId, post.Id)];
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (cancellationToken.IsCancellationRequested)
                        return;

                    var wasSettled = item.ThumbnailLoaded || item.ThumbnailFailed;
                    item.ThumbnailFailed = true;
                    if (!wasSettled)
                        ReportGalleryThumbnailProgress(_galleryThumbnailItems.Count, failed: true);
                });
            },
            token);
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
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_GalleryLoadingThumbnails, settled, total);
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

        var candidateUrl = item.Post.PreviewUrl;
        if (!_galleryThumbnailCache.TryGet(candidateUrl, out var imageBytes))
        {
            // Provider HTTP, bounded response validation and adaptive-gate feedback live in Application.
            imageBytes = await _thumbnailAcquisition.LoadPreviewBytesAsync(item.Post, token);
            if (imageBytes.Length <= 512 * 1024)
                _galleryThumbnailCache.Set(candidateUrl, imageBytes, imageBytes.Length);
        }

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
