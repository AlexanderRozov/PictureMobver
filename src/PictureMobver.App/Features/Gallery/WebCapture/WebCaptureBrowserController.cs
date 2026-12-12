using PictureMobver.App.Resources;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using PictureMobver.App.ViewModels;
using System.Text.Json;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Shared presenter for gallery sources that are captured from a user-authenticated WebView.
/// The capture → deduplicate → enqueue → download loop, navigation guard, automatic scrolling
/// and statistics live here once; site differences are supplied by a
/// <see cref="WebCaptureBrowserProfile"/> and a <see cref="WebCaptureProviderBridge"/>.
/// </summary>
internal sealed class WebCaptureBrowserController : IDisposable
{
    private readonly WebCaptureBrowserProfile _profile;
    private readonly WebCaptureBrowserControls _controls;
    private readonly WebCaptureProviderBridge _provider;
    private readonly GalleryQueueViewModel _queue;
    private readonly Func<string?> _getDestination;
    private readonly Func<Task> _chooseDestination;
    private readonly Action _updateDestinationLabels;
    private readonly Func<Task> _ensureQueueInitialized;
    private readonly Func<bool> _getIncludeQuoted;
    private readonly SemaphoreSlim _batchGate = new(1, 1);
    private bool _collectionRunning;
    private bool _batchProcessing;
    private bool _attached;

    public WebCaptureBrowserController(
        WebCaptureBrowserProfile profile,
        WebCaptureBrowserControls controls,
        WebCaptureProviderBridge provider,
        GalleryQueueViewModel queue,
        Func<string?> getDestination,
        Func<Task> chooseDestination,
        Action updateDestinationLabels,
        Func<Task> ensureQueueInitialized,
        Func<bool>? getIncludeQuoted = null)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _controls = controls ?? throw new ArgumentNullException(nameof(controls));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _getDestination = getDestination ?? throw new ArgumentNullException(nameof(getDestination));
        _chooseDestination = chooseDestination ?? throw new ArgumentNullException(nameof(chooseDestination));
        _updateDestinationLabels = updateDestinationLabels ?? throw new ArgumentNullException(nameof(updateDestinationLabels));
        _ensureQueueInitialized = ensureQueueInitialized ?? throw new ArgumentNullException(nameof(ensureQueueInitialized));
        _getIncludeQuoted = getIncludeQuoted ?? (() => false);
    }

    public string SourceId => _profile.SourceId;

    public void Attach()
    {
        if (_attached)
            return;
        _attached = true;

        if (!string.IsNullOrWhiteSpace(_profile.InitialAddress))
            _controls.AddressBox.Text = _profile.InitialAddress;

        _controls.WebView.EnvironmentRequested += (_, args) =>
        {
            args.EnableDevTools = _profile.EnableDevTools;
            if (args is WindowsWebView2EnvironmentRequestedEventArgs webView2)
            {
                webView2.ProfileName = _profile.WebViewProfileName;
                webView2.UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PictureMobver",
                    _profile.UserDataFolderName);
                webView2.Language = "en-US";
            }
        };

        _controls.WebView.NavigationCompleted += (_, args) =>
            _controls.StatusLabel.Text = args.IsSuccess
                ? _profile.NavigatedMessage
                : _profile.FailedMessage;

        _controls.WebView.WebMessageReceived += async (_, args) =>
            await HandleWebMessageAsync(args.Body);

        _controls.OpenButton.Click += (_, _) => Navigate();
        _controls.AddressBox.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter)
                return;
            args.Handled = true;
            Navigate();
        };
        _controls.CaptureButton.Click += async (_, _) => await CaptureVisibleAsync();
        _controls.DestinationButton.Click += async (_, _) =>
        {
            await _chooseDestination();
            _updateDestinationLabels();
            await QueuePendingAsync();
        };
        _controls.StartButton.Click += async (_, _) => await StartAsync();
        _controls.StopButton.Click += async (_, _) => await StopAsync();
        _controls.ScrollSpeedSlider.ValueChanged += (_, args) =>
            _controls.ScrollSpeedLabel.Text = $"{args.NewValue:0.0} s";

        UpdateDestinationLabel();
        RefreshStats();
    }

    /// <summary>Queues media captured so far, then drains the provider download queue.</summary>
    public async Task QueuePendingAsync()
    {
        var destination = _getDestination();
        if (string.IsNullOrWhiteSpace(destination))
        {
            RefreshStats();
            return;
        }

        await _batchGate.WaitAsync();
        try
        {
            await _ensureQueueInitialized();
            var pending = _provider.DrainPending();
            if (pending.Count > 0)
            {
                var queued = await _queue.EnqueueAsync(pending, destination);
                if (queued > 0)
                    _controls.StatusLabel.Text =
                        $"Added {queued:N0} previously discovered image(s) to the queue.";
                await ProcessBatchAsync();
            }
            RefreshStats();
        }
        catch (Exception ex)
        {
            _controls.StatusLabel.Text =
                $"Could not enqueue {_profile.DisplayName} media: {ex.Message}";
        }
        finally
        {
            _batchGate.Release();
        }
    }

    public void UpdateDestinationLabel()
    {
        var destination = _getDestination();
        _controls.DestinationLabel.Text = string.IsNullOrWhiteSpace(destination)
            ? "No download folder selected"
            : destination;
    }

    public void Dispose() => _batchGate.Dispose();

    private async Task HandleWebMessageAsync(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return;

        try
        {
            using var payload = JsonDocument.Parse(body);
            if (payload.RootElement.ValueKind == JsonValueKind.Object &&
                payload.RootElement.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String &&
                type.GetString() == "collector-finished")
            {
                _collectionRunning = false;
                Dispatcher.UIThread.Post(() =>
                {
                    _controls.StartButton.IsEnabled = true;
                    _controls.StopButton.IsEnabled = false;
                    _controls.StatusLabel.Text = _profile.FinishedMessage;
                });
                return;
            }

            var added = _provider.Publish(body, _getIncludeQuoted());
            await QueuePendingAsync();
            if (_collectionRunning)
                await _controls.WebView.InvokeScript(_profile.ContinueScript);

            Dispatcher.UIThread.Post(() =>
            {
                RefreshStats();
                _controls.StatusLabel.Text = string.IsNullOrWhiteSpace(_getDestination())
                    ? $"Found {added:N0} new image(s). Choose a download folder to start downloads."
                    : _collectionRunning
                        ? $"Processed {added:N0} new image(s). Waiting for the next batch."
                        : $"Processed {added:N0} new image(s). Collection stopped.";
            });
        }
        catch (Exception ex)
        {
            _collectionRunning = false;
            Dispatcher.UIThread.Post(() =>
            {
                _controls.StartButton.IsEnabled = true;
                _controls.StopButton.IsEnabled = false;
                _controls.StatusLabel.Text = string.Format(Strings.Status_WebCaptureFailed, _profile.DisplayName, ex.Message);
            });
        }
    }

    private async Task ProcessBatchAsync()
    {
        _batchProcessing = true;
        try
        {
            var downloadTask = _queue.ProcessPendingAsync(_provider.Provider);
            while (!downloadTask.IsCompleted)
            {
                RefreshStats();
                await Task.Delay(250);
            }
            await downloadTask;
        }
        catch (Exception ex)
        {
            _controls.StatusLabel.Text =
                $"{_profile.DisplayName} download batch failed: {ex.Message}";
        }
        finally
        {
            _batchProcessing = false;
            if (!_collectionRunning)
            {
                _controls.StartButton.IsEnabled = true;
                _controls.StopButton.IsEnabled = false;
            }
        }
    }

    private void Navigate()
    {
        var value = _controls.AddressBox.Text?.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !_profile.IsAllowedHost(uri.Host))
        {
            _controls.StatusLabel.Text =
                $"Only HTTPS pages on {_profile.HostDescription} are allowed.";
            return;
        }

        _controls.WebView.Source = uri;
        _controls.StatusLabel.Text = string.Format(Strings.Status_WebCaptureOpening, uri.Host);
    }

    private async Task CaptureVisibleAsync()
    {
        try
        {
            if (_controls.WebView.Source is null)
            {
                _controls.StatusLabel.Text = string.Format(Strings.Status_WebCaptureOpenProfileFirst, _profile.DisplayName);
                return;
            }
            await _controls.WebView.InvokeScript(_profile.CaptureScript);
            _controls.StatusLabel.Text = _profile.CaptureStatusMessage;
        }
        catch (Exception ex)
        {
            _controls.StatusLabel.Text = string.Format(Strings.Status_WebCaptureFailed, _profile.DisplayName, ex.Message);
        }
    }

    private async Task StartAsync()
    {
        if (_controls.WebView.Source is null)
        {
            _controls.StatusLabel.Text = string.Format(Strings.Status_WebCaptureOpenProfileFirst, _profile.DisplayName);
            return;
        }
        if (_batchProcessing)
        {
            _controls.StatusLabel.Text = Strings.Status_WebCaptureBatchFinishing;
            return;
        }
        if (string.IsNullOrWhiteSpace(_getDestination()) ||
            !Directory.Exists(_getDestination()))
        {
            _controls.StatusLabel.Text =
                "Choose a valid download folder before starting collection.";
            await _chooseDestination();
            _updateDestinationLabels();
            var chosen = _getDestination();
            if (string.IsNullOrWhiteSpace(chosen) || !Directory.Exists(chosen))
                return;
        }

        _collectionRunning = true;
        _controls.StartButton.IsEnabled = false;
        _controls.StopButton.IsEnabled = true;
        var interval = Math.Clamp((int)(_controls.ScrollSpeedSlider.Value * 1000), 500, 5000);
        try
        {
            await _controls.WebView.InvokeScript(_profile.BuildStartScript(interval));
            _controls.StatusLabel.Text = _profile.BuildRunningMessage(interval);
        }
        catch (Exception ex)
        {
            _collectionRunning = false;
            _controls.StartButton.IsEnabled = true;
            _controls.StopButton.IsEnabled = false;
            _controls.StatusLabel.Text =
                $"Could not start {_profile.DisplayName} collection: {ex.Message}";
        }
    }

    private async Task StopAsync()
    {
        _collectionRunning = false;
        try
        {
            await _controls.WebView.InvokeScript(_profile.StopScript);
        }
        catch (Exception ex)
        {
            _controls.StatusLabel.Text = string.Format(Strings.Status_WebCaptureStopFailed, ex.Message);
        }

        _controls.StartButton.IsEnabled = !_batchProcessing;
        _controls.StopButton.IsEnabled = false;
        _controls.StatusLabel.Text = _batchProcessing
            ? "Scrolling stopped. The current download batch will finish before another session can start."
            : "Collection stopped. Captured images remain in the queue.";
    }

    private void RefreshStats()
    {
        var captured = _provider.ReadCounts();
        var queueCounts = _queue.GetStatusCounts(_profile.SourceId);
        var queued = queueCounts.Pending + queueCounts.Downloading + queueCounts.Completed +
                     queueCounts.Failed + queueCounts.Unavailable;

        var summary = $"{_profile.ItemLabel}: {captured.Items:N0}";
        if (_profile.SecondaryCountLabel is { } secondaryLabel)
            summary += $" · {secondaryLabel}: {captured.Secondary:N0}";
        summary +=
            $" · Images: {captured.Images:N0} · Queue: {queued:N0} · Pending: {queueCounts.Pending:N0}" +
            $" · Downloading: {queueCounts.Downloading:N0} · Downloaded: {queueCounts.Completed:N0}" +
            $" · Failed: {queueCounts.Failed:N0} · Unavailable: {queueCounts.Unavailable:N0}";
        _controls.StatsLabel.Text = summary;
    }
}
