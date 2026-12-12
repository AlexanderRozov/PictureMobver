using PictureMobver.App.Resources;
using PictureMobver.App.ViewModels;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Owns the persistent download queue UI: restore, ordering, pause/resume, retry, removal and
/// the summary counters. Discovery and Download all only enqueue work and read the queue state;
/// they no longer drive the queue controls directly.
/// </summary>
internal sealed class GalleryDownloadQueuePresenter
{
    private readonly GalleryView _view;
    private readonly GalleryQueueViewModel _queue;
    private readonly Func<IReadOnlyCollection<IGallerySourceProvider>> _providers;
    private readonly Func<bool> _isSearchInProgress;
    private readonly Func<bool> _isDownloadAllRunning;
    private readonly Func<Task<bool>> _ensureDestination;
    private readonly Func<string?> _destination;
    private readonly Func<Task> _refreshLocalFilesAsync;

    private CancellationTokenSource? _downloadCancellation;
    private bool _applyingOrder;

    public GalleryDownloadQueuePresenter(
        GalleryView view,
        GalleryQueueViewModel queue,
        Func<IReadOnlyCollection<IGallerySourceProvider>> providers,
        Func<bool> isSearchInProgress,
        Func<bool> isDownloadAllRunning,
        Func<Task<bool>> ensureDestination,
        Func<string?> destination,
        Func<Task> refreshLocalFilesAsync)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _isSearchInProgress = isSearchInProgress ?? throw new ArgumentNullException(nameof(isSearchInProgress));
        _isDownloadAllRunning = isDownloadAllRunning ?? throw new ArgumentNullException(nameof(isDownloadAllRunning));
        _ensureDestination = ensureDestination ?? throw new ArgumentNullException(nameof(ensureDestination));
        _destination = destination ?? throw new ArgumentNullException(nameof(destination));
        _refreshLocalFilesAsync = refreshLocalFilesAsync ?? throw new ArgumentNullException(nameof(refreshLocalFilesAsync));
    }

    /// <summary>Shared queue state; discovery and capture bridges enqueue through it.</summary>
    public GalleryQueueViewModel Queue => _queue;

    /// <summary>Queue restore task; background workflows await it before touching the queue.</summary>
    public Task Initialization { get; private set; } = Task.CompletedTask;

    public bool IsRunning => _queue.IsProcessing;

    /// <summary>Restores the persisted queue. Called once when the window attaches.</summary>
    public void Initialize() => Initialization = InitializeCoreAsync();

    public void Refresh()
    {
        _queue.Refresh();
        var items = _queue.Items;
        _view.GalleryQueueList.ItemsSource = items;
        var summary =
            $"{_queue.PendingCount} pending · {_queue.CompletedCount} completed · " +
            $"{_queue.FailedCount} failed · {_queue.UnavailableCount} unavailable";
        _view.GalleryQueueSummaryLabel.Text = summary;
        _view.GalleryInlineQueueSummaryLabel.Text = summary;
        _view.GalleryQueueFooterLabel.Text =
            $"{items.Count} total · {_queue.CompletedCount + _queue.FailedCount + _queue.UnavailableCount} processed · " +
            "queue is saved automatically";
        UpdateControlState();
    }

    public void UpdateControlState()
    {
        var hasPendingItems = _queue.Items.Any(item =>
            item.Status is GalleryDownloadStatus.Pending
                or GalleryDownloadStatus.Downloading);

        _view.GalleryQueuePauseButton.IsEnabled = IsRunning;
        _view.GalleryQueueResumeButton.IsEnabled =
            hasPendingItems && !IsRunning && !_isSearchInProgress() && !_isDownloadAllRunning();
    }

    public void Pause()
    {
        _downloadCancellation?.Cancel();
        _view.GalleryStatusLabel.Text = Strings.Status_QueuePausing;
    }

    /// <summary>Cancels in-flight queue work during application shutdown.</summary>
    public void Cancel()
    {
        _downloadCancellation?.Cancel();
        _downloadCancellation?.Dispose();
        _downloadCancellation = null;
    }

    public async Task ChangeOrderAsync()
    {
        if (_applyingOrder)
            return;
        var order = _view.GalleryQueueOrderComboBox.SelectedIndex switch
        {
            1 => GalleryDownloadOrder.NewestFirst,
            2 => GalleryDownloadOrder.PostIdAscending,
            3 => GalleryDownloadOrder.PostIdDescending,
            _ => GalleryDownloadOrder.OldestFirst
        };
        await Initialization;
        var orderResult = await _queue.SetOrderAsync(order);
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
        _view.GalleryQueueFooterLabel.Text = string.Format(Strings.Status_QueueOrderSaved, label);
    }

    public async Task ResumeAsync()
    {
        if (_isDownloadAllRunning())
        {
            _view.GalleryStatusLabel.Text = Strings.Status_QueuePauseDownloadAllFirst;
            return;
        }
        if (_isSearchInProgress())
        {
            _view.GalleryStatusLabel.Text = Strings.Status_GalleryWaitForSearch;
            return;
        }
        await Initialization;
        if (_queue.IsProcessing)
            return;
        _downloadCancellation?.Dispose();
        _downloadCancellation = new CancellationTokenSource();
        var token = _downloadCancellation.Token;
        _queue.SetProcessing(true);
        UpdateControlState();
        _view.GalleryStatusLabel.Text = Strings.Status_QueueDownloading;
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
                    : _queue.GetConcurrencyStatus(value.SourceId);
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
                        Refresh();
                    }
                }
            });

            // Every provider has its own adaptive request budget, so independent queues can run together.
            await Task.WhenAll(_providers().Select(provider =>
                _queue.ProcessPendingAsync(provider, token, progress)));
            _view.GalleryStatusLabel.Text = Strings.Status_QueueCompleted;
        }
        catch (OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_QueuePaused;
        }
        catch (Exception ex)
        {
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_QueueFailed, ex.Message);
        }
        finally
        {
            _queue.SetProcessing(false);
            _downloadCancellation?.Dispose();
            _downloadCancellation = null;
            Refresh();
            if (queueCompletedAnyItem)
                await _refreshLocalFilesAsync();
        }
    }

    public async Task RemoveSelectedAsync()
    {
        await Initialization;
        var selected = _view.GalleryQueueList.SelectedItems?
            .OfType<GalleryDownloadQueueItem>().ToArray() ?? [];
        if (selected.Length == 0)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_QueueSelectItemsToRemove;
            return;
        }
        var removeResult = await _queue.RemoveAsync(
            selected.Select(x => (x.SourceId, x.PostId)));
        if (removeResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text =
                $"Queue items could not be removed · {removeResult.Error!.Message}";
            return;
        }

        Refresh();
        _view.GalleryStatusLabel.Text = string.Format(Strings.Status_QueueRemovedItems, removeResult.Value);
    }

    public async Task ClearCompletedAsync()
    {
        await Initialization;
        var completed = _queue.Items
            .Where(x => x.Status == GalleryDownloadStatus.Completed)
            .Select(x => (x.SourceId, x.PostId)).ToArray();
        var removeResult = await _queue.RemoveAsync(completed);
        if (removeResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text =
                $"Completed queue items could not be removed · {removeResult.Error!.Message}";
            return;
        }

        Refresh();
        _view.GalleryStatusLabel.Text = string.Format(Strings.Status_QueueRemovedCompleted, removeResult.Value);
    }

    public async Task ClearAllAsync()
    {
        await Initialization;
        _downloadCancellation?.Cancel();
        while (_queue.IsProcessing)
            await Task.Delay(50);
        var clearResult = await _queue.ClearAllAsync();
        if (clearResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_QueueClearFailed, clearResult.Error!.Message);
            return;
        }

        Refresh();
        _view.GalleryStatusLabel.Text = string.Format(Strings.Status_QueueCleared, clearResult.Value);
        _view.GalleryQueueCurrentLabel.Text = Strings.Status_QueueWaitingDownloads;
        _view.GalleryQueueSpeedLabel.Text = "0 B/s";
        _view.GalleryQueueProgressBar.Value = 0;
        _view.GalleryQueueProgressDetailLabel.Text = Strings.Status_QueueNoActiveFile;
    }

    public async Task RetryFailedAsync()
    {
        await Initialization;
        if (!await _ensureDestination())
            return;
        var failed = _queue.Items
            .Where(x => x.Status is GalleryDownloadStatus.Failed or GalleryDownloadStatus.Unavailable)
            .Select(x => x.Post)
            .ToArray();
        if (failed.Length == 0)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_QueueNoFailedToRetry;
            return;
        }
        var enqueueResult = await _queue.EnqueueResultAsync(failed, _destination()!);
        if (enqueueResult.IsFailure)
        {
            _view.GalleryStatusLabel.Text =
                $"Failed items could not be requeued · {enqueueResult.Error!.Message}";
            return;
        }

        Refresh();
        _view.GalleryStatusLabel.Text = string.Format(Strings.Status_QueueRetrying, enqueueResult.Value);
        await ResumeAsync();
    }

    private async Task InitializeCoreAsync()
    {
        try
        {
            var loadResult = await _queue.LoadAsync();
            if (loadResult.IsFailure)
            {
                _view.GalleryStatusLabel.Text = string.Format(Strings.Status_QueueRestoreFailed, loadResult.Error!.Message);
                return;
            }

            _applyingOrder = true;
            _view.GalleryQueueOrderComboBox.SelectedIndex = _queue.QueueOrder switch
            {
                GalleryDownloadOrder.NewestFirst => 1,
                GalleryDownloadOrder.PostIdAscending => 2,
                GalleryDownloadOrder.PostIdDescending => 3,
                _ => 0
            };
            _applyingOrder = false;
            Refresh();
        }
        catch (Exception ex)
        {
            _applyingOrder = false;
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_QueueRestoreFailed, ex.Message);
        }
    }
}
