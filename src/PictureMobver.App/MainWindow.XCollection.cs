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
    private void ConfigureXBrowser()
    {
        XBrowserWebView.EnvironmentRequested += (_, args) =>
        {
            args.EnableDevTools = true;
            if (args is WindowsWebView2EnvironmentRequestedEventArgs webView2)
            {
                webView2.ProfileName = "PictureMobverX";
                webView2.UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PictureMobver",
                    "XWebView2");
                webView2.Language = "en-US";
            }
        };

        XBrowserWebView.NavigationCompleted += (_, args) =>
        {
            XBrowserStatusLabel.Text = args.IsSuccess
                ? "X page loaded. Sign in if needed, scroll the feed, then capture visible posts."
                : "X page navigation failed. Check the WebView2 Runtime and network connection.";
        };

        XBrowserWebView.WebMessageReceived += async (_, args) =>
        {
            try
            {
                XCollectionDiagnostics.Log($"IPC_RECEIVED chars={args.Body.Length}");
                using var payload = JsonDocument.Parse(args.Body);
                if (payload.RootElement.ValueKind == JsonValueKind.Object &&
                    payload.RootElement.TryGetProperty("type", out var messageType) &&
                    messageType.GetString() == "collector-finished")
                {
                    XCollectionDiagnostics.Log("COLLECTOR_FINISHED");
                    _xCollectionRunning = false;
                    Dispatcher.UIThread.Post(() =>
                    {
                        XBrowserStartButton.IsEnabled = true;
                        XBrowserStopButton.IsEnabled = false;
                        XBrowserStatusLabel.Text = "Reached the end of the currently available X timeline.";
                    });
                    return;
                }

                var added = _xProvider.PublishCapturedPosts(args.Body, XIncludeQuotedCheckBox.IsChecked == true);
                XCollectionDiagnostics.Log($"POSTS_PUBLISHED newImages={added} posts={_xProvider.CapturedPostCount} images={_xProvider.CapturedImageCount} includeQuoted={XIncludeQuotedCheckBox.IsChecked == true}");
                await _galleryQueueInitialization;
                var pendingPosts = _xProvider.DrainPendingDownloadPosts();
                XCollectionDiagnostics.Log($"PENDING_DRAINED images={pendingPosts.Count} destinationSelected={!string.IsNullOrWhiteSpace(_galleryDestination)}");
                var queued = 0;
                if (pendingPosts.Count > 0 && !string.IsNullOrWhiteSpace(_galleryDestination))
                {
                    XCollectionDiagnostics.Log($"QUEUE_ENQUEUE_START images={pendingPosts.Count} destination={_galleryDestination}");
                    queued = await _galleryQueue.EnqueueAsync(pendingPosts, _galleryDestination);
                    XCollectionDiagnostics.Log($"QUEUE_ENQUEUE_DONE queued={queued}");
                    XBrowserStatusLabel.Text = $"Batch found {pendingPosts.Count:N0} image(s) · {queued:N0} newly queued · downloading before next batch.";
                    await ProcessXBatchDownloadsAsync();
                }

                Dispatcher.UIThread.Post(() =>
                {
                    RefreshXCaptureStats();
                    XBrowserStatusLabel.Text = string.IsNullOrWhiteSpace(_galleryDestination)
                        ? $"Found {added:N0} new image(s). Choose a download folder to start downloads."
                        : _xCollectionRunning
                            ? $"Batch processed · {added:N0} new image(s) · {queued:N0} newly queued · waiting for next batch."
                            : $"Batch finished · {added:N0} new image(s) processed · collection stopped.";
                });

                if (_xCollectionRunning)
                {
                    XCollectionDiagnostics.Log("WEBVIEW_CONTINUE_REQUESTED");
                    await XBrowserWebView.InvokeScript("window.__pictureMobverContinue?.();");
                }
            }
            catch (Exception ex)
            {
                XCollectionDiagnostics.Log("CAPTURE_BATCH_EXCEPTION", ex);
                _xCollectionRunning = false;
                Dispatcher.UIThread.Post(() =>
                {
                    XBrowserStartButton.IsEnabled = true;
                    XBrowserStopButton.IsEnabled = false;
                    XBrowserStatusLabel.Text = $"X capture/download batch failed: {ex.Message}";
                });
            }
        };

        XBrowserOpenButton.Click += (_, _) => NavigateXBrowser();
        XBrowserAddressBox.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                NavigateXBrowser();
            }
        };
        XBrowserCaptureButton.Click += async (_, _) => await CaptureXVisiblePostsAsync();
        XBrowserDestinationButton.Click += async (_, _) => { await ChooseGalleryDestinationAsync(); await QueuePendingXMediaAsync(); };
        XBrowserStartButton.Click += async (_, _) => await StartXAutomaticCollectionAsync();
        XBrowserStopButton.Click += async (_, _) => await StopXAutomaticCollectionAsync();
        XScrollSpeedSlider.ValueChanged += (_, args) => XScrollSpeedLabel.Text = $"{args.NewValue:0.0} s";
    }

    private async Task QueuePendingXMediaAsync()
    {
        if (string.IsNullOrWhiteSpace(_galleryDestination)) return;
        try
        {
            await _galleryQueueInitialization;
            var pending = _xProvider.DrainPendingDownloadPosts();
            XCollectionDiagnostics.Log($"DESTINATION_PENDING_DRAINED images={pending.Count} destination={_galleryDestination}");
            var queued = await _galleryQueue.EnqueueAsync(pending, _galleryDestination);
            XCollectionDiagnostics.Log($"DESTINATION_QUEUE_ENQUEUE_DONE queued={queued}");
            if (pending.Count > 0)
                await ProcessXBatchDownloadsAsync();
            if (_xCollectionRunning)
                await XBrowserWebView.InvokeScript("window.__pictureMobverContinue?.();");
            RefreshXCaptureStats();
            if (queued > 0) XBrowserStatusLabel.Text = $"Added {queued:N0} previously discovered image(s) to the queue.";
        }
        catch (Exception ex)
        {
            XCollectionDiagnostics.Log("DESTINATION_ENQUEUE_EXCEPTION", ex);
            XBrowserStatusLabel.Text = $"Could not enqueue previously discovered X media: {ex.Message}";
        }
    }

    private void RefreshXCaptureStats()
    {
        var counts = _galleryQueue.GetStatusCounts("x");
        var total = counts.Pending + counts.Downloading + counts.Completed + counts.Failed + counts.Unavailable;
        XCaptureStatsLabel.Text = $"Posts: {_xProvider.CapturedPostCount:N0} · Posts with images: {_xProvider.PostsWithImagesCount:N0} · Images: {_xProvider.CapturedImageCount:N0} · Queue: {total:N0} · Pending: {counts.Pending:N0} · Downloading: {counts.Downloading:N0} · Downloaded: {counts.Completed:N0} · Failed: {counts.Failed:N0} · Unavailable: {counts.Unavailable:N0}";
    }

    private async Task ProcessXBatchDownloadsAsync()
    {
        _xBatchProcessing = true;
        XCollectionDiagnostics.Log("DOWNLOAD_PROCESS_START");
        try
        {
            var downloadTask = _galleryQueue.ProcessPendingAsync(_xProvider);
            while (!downloadTask.IsCompleted)
            {
                RefreshXCaptureStats();
                await Task.Delay(250);
            }
            await downloadTask;
            var finalCounts = _galleryQueue.GetStatusCounts("x");
            XCollectionDiagnostics.Log($"DOWNLOAD_PROCESS_FINISHED pending={finalCounts.Pending} downloading={finalCounts.Downloading} completed={finalCounts.Completed} failed={finalCounts.Failed} unavailable={finalCounts.Unavailable}");
            RefreshXCaptureStats();
        }
        catch (Exception ex)
        {
            XCollectionDiagnostics.Log("DOWNLOAD_PROCESS_EXCEPTION", ex);
            throw;
        }
        finally
        {
            _xBatchProcessing = false;
            if (!_xCollectionRunning)
            {
                XBrowserStartButton.IsEnabled = true;
                XBrowserStopButton.IsEnabled = false;
            }
        }
    }

    private void NavigateXBrowser()
    {
        var value = XBrowserAddressBox.Text?.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("x.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".x.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("twitter.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".twitter.com", StringComparison.OrdinalIgnoreCase)))
        {
            XBrowserStatusLabel.Text = "Only HTTPS pages on x.com or twitter.com are allowed.";
            return;
        }

        XBrowserWebView.Source = uri;
        XBrowserStatusLabel.Text = $"Opening {uri.Host}…";
    }

    private async Task CaptureXVisiblePostsAsync()
    {
        try
        {
            if (XBrowserWebView.Source is null) { XBrowserStatusLabel.Text = "Open X first."; return; }
            await XBrowserWebView.InvokeScript(XBrowserCaptureScript);
            XBrowserStatusLabel.Text = "Collecting newly visible posts…";
        }
        catch (Exception ex) { XBrowserStatusLabel.Text = $"X capture failed: {ex.Message}"; }
    }

    private async Task StartXAutomaticCollectionAsync()
    {
        try
        {
            if (XBrowserWebView.Source is null) { XBrowserStatusLabel.Text = "Open X first."; return; }
            if (_xBatchProcessing) { XBrowserStatusLabel.Text = "The current download batch is still finishing."; return; }
            if (string.IsNullOrWhiteSpace(_galleryDestination) || !Directory.Exists(_galleryDestination))
            {
                XBrowserStatusLabel.Text = "Choose a valid download folder before starting collection.";
                await ChooseGalleryDestinationAsync();
                if (string.IsNullOrWhiteSpace(_galleryDestination) || !Directory.Exists(_galleryDestination))
                    return;
            }

            await XBrowserWebView.InvokeScript("window.__pictureMobverStop?.();");
            await XBrowserWebView.InvokeScript(XBrowserBatchCollectorScript);
            var interval = Math.Clamp((int)(XScrollSpeedSlider.Value * 1000), 500, 5000);
            _xCollectionRunning = true;
            await XBrowserWebView.InvokeScript($"window.__pictureMobverStart?.({interval}, 10);");
            XBrowserStartButton.IsEnabled = false;
            XBrowserStopButton.IsEnabled = true;
            XBrowserStatusLabel.Text = $"Automatic collection running · batches of 10 posts · downloads finish before the next batch · {interval / 1000d:0.0}s scroll interval.";
        }
        catch (Exception ex)
        {
            _xCollectionRunning = false;
            XBrowserStatusLabel.Text = $"Could not start automatic collection: {ex.Message}";
        }
    }

    private async Task StopXAutomaticCollectionAsync()
    {
        _xCollectionRunning = false;
        try { await XBrowserWebView.InvokeScript("window.__pictureMobverStop?.();"); }
        catch (Exception ex) { XBrowserStatusLabel.Text = $"Could not stop collection: {ex.Message}"; }
        XBrowserStartButton.IsEnabled = !_xBatchProcessing;
        XBrowserStopButton.IsEnabled = false;
        XBrowserStatusLabel.Text = _xBatchProcessing
            ? "Scrolling stopped. The current download batch will finish before another session can start."
            : "Collection stopped. Captured images remain in the queue.";
    }
}
