using System.ComponentModel;
using System.Runtime.CompilerServices;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.App.ViewModels;

/// <summary>
/// Presentation-independent queue state and command surface for the desktop gallery queue.
/// The persistent queue remains the source of truth; this ViewModel exposes stable snapshots
/// and centralizes mutations so code-behind no longer owns queue state calculations.
/// </summary>
public sealed class GalleryQueueViewModel : INotifyPropertyChanged
{
    private readonly IGalleryDownloadQueue _queue;
    private IReadOnlyList<GalleryDownloadQueueItem> _selectedItems = [];
    private string? _destinationDirectory;
    private GalleryDownloadOrder _queueOrder;
    private bool _isBusy;
    private bool _isProcessing;
    private string _status = string.Empty;

    public GalleryQueueViewModel(IGalleryDownloadQueue queue)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _queueOrder = queue.QueueOrder;

        RemoveSelectedCommand = new AsyncCommand(async token =>
        {
            await RemoveSelectedAsync(token);
        }, () => SelectedItems.Count > 0 && !IsBusy);
        ClearCompletedCommand = new AsyncCommand(async token =>
        {
            await ClearCompletedAsync(token);
        }, () => CompletedCount > 0 && !IsBusy);
        ClearAllCommand = new AsyncCommand(async token =>
        {
            await ClearAllAsync(token);
        }, () => Items.Count > 0 && !IsBusy);
        RetryFailedCommand = new AsyncCommand(async token =>
        {
            if (!string.IsNullOrWhiteSpace(DestinationDirectory))
                await RetryFailedAsync(DestinationDirectory, token);
        }, () => FailedCount + UnavailableCount > 0 &&
                 !string.IsNullOrWhiteSpace(DestinationDirectory) && !IsBusy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AsyncCommand RemoveSelectedCommand { get; }
    public AsyncCommand ClearCompletedCommand { get; }
    public AsyncCommand ClearAllCommand { get; }
    public AsyncCommand RetryFailedCommand { get; }

    public IReadOnlyList<GalleryDownloadQueueItem> Items => _queue.Items;
    public int PendingCount => Items.Count(item =>
        item.Status is GalleryDownloadStatus.Pending or GalleryDownloadStatus.Downloading);
    public int CompletedCount => Items.Count(item => item.Status == GalleryDownloadStatus.Completed);
    public int FailedCount => Items.Count(item => item.Status == GalleryDownloadStatus.Failed);
    public int UnavailableCount => Items.Count(item => item.Status == GalleryDownloadStatus.Unavailable);
    public int TotalCount => Items.Count;

    public IReadOnlyList<GalleryDownloadQueueItem> SelectedItems
    {
        get => _selectedItems;
        set
        {
            _selectedItems = value ?? [];
            OnPropertyChanged();
            RemoveSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    public string? DestinationDirectory
    {
        get => _destinationDirectory;
        set
        {
            if (_destinationDirectory == value) return;
            _destinationDirectory = value;
            OnPropertyChanged();
            RetryFailedCommand.NotifyCanExecuteChanged();
        }
    }

    public GalleryDownloadOrder QueueOrder
    {
        get => _queueOrder;
        private set
        {
            if (_queueOrder == value) return;
            _queueOrder = value;
            OnPropertyChanged();
        }
    }

    public bool IsProcessing => _isProcessing;

    public void SetProcessing(bool value)
    {
        if (_isProcessing == value) return;
        _isProcessing = value;
        OnPropertyChanged(nameof(IsProcessing));
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy == value) return;
            _isBusy = value;
            OnPropertyChanged();
            RefreshCommands();
        }
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (_status == value) return;
            _status = value;
            OnPropertyChanged();
        }
    }

    public async Task<OperationResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var result = await _queue.LoadResultAsync(cancellationToken);
            if (result.IsSuccess) QueueOrder = _queue.QueueOrder;
            Status = result.IsSuccess ? "Queue restored." : result.Error!.Message;
            Refresh();
            return result;
        }
        finally { IsBusy = false; }
    }

    public async Task<int> EnqueueAsync(
        IReadOnlyList<GalleryPost> posts, string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        var result = await EnqueueResultAsync(posts, destinationDirectory, cancellationToken);
        if (result.IsFailure)
            throw new GalleryDownloadQueueException(result.Error!);
        return result.Value;
    }

    public async Task<Result<int>> EnqueueResultAsync(
        IReadOnlyList<GalleryPost> posts, string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(posts);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
            throw new ArgumentException("A destination directory is required.", nameof(destinationDirectory));
        IsBusy = true;
        try
        {
            DestinationDirectory = destinationDirectory;
            var result = await _queue.EnqueueResultAsync(posts, destinationDirectory, cancellationToken);
            Status = result.IsSuccess ? $"Queued {result.Value} post(s)." : result.Error!.Message;
            Refresh();
            return result;
        }
        finally { IsBusy = false; }
    }

    public async Task<OperationResult> SetOrderAsync(
        GalleryDownloadOrder order, CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var result = await _queue.SetOrderResultAsync(order, cancellationToken);
            if (result.IsSuccess) QueueOrder = order;
            Status = result.IsSuccess ? "Queue order saved." : result.Error!.Message;
            Refresh();
            return result;
        }
        finally { IsBusy = false; }
    }

    public async Task<Result<int>> RemoveAsync(
        IEnumerable<(string SourceId, long PostId)> keys,
        CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var result = await _queue.RemoveResultAsync(keys, cancellationToken);
            Status = result.IsSuccess ? $"Removed {result.Value} queue item(s)." : result.Error!.Message;
            Refresh();
            return result;
        }
        finally { IsBusy = false; }
    }

    public async Task<Result<int>> RemoveSelectedAsync(CancellationToken cancellationToken = default)
    {
        var selectedKeys = SelectedItems
            .Select(item => (item.SourceId, item.PostId))
            .ToArray();
        var result = await RemoveAsync(selectedKeys, cancellationToken);
        if (result.IsSuccess)
            SelectedItems = [];
        return result;
    }

    public Task<Result<int>> ClearCompletedAsync(CancellationToken cancellationToken = default) =>
        RemoveAsync(Items.Where(item => item.Status == GalleryDownloadStatus.Completed)
            .Select(item => (item.SourceId, item.PostId)), cancellationToken);

    public async Task<Result<int>> ClearAllAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var result = await _queue.ClearResultAsync(cancellationToken);
            Status = result.IsSuccess ? $"Cleared {result.Value} queue item(s)." : result.Error!.Message;
            Refresh();
            return result;
        }
        finally { IsBusy = false; }
    }

    public Task<Result<int>> RetryFailedAsync(
        string destinationDirectory, CancellationToken cancellationToken = default)
    {
        var failed = Items.Where(item =>
                item.Status is GalleryDownloadStatus.Failed or GalleryDownloadStatus.Unavailable)
            .Select(item => item.Post).ToArray();
        return EnqueueResultAsync(failed, destinationDirectory, cancellationToken);
    }

    public Task ProcessPendingAsync(
        IGallerySourceProvider provider, CancellationToken cancellationToken = default,
        IProgress<GalleryDownloadProgress>? progress = null) =>
        _queue.ProcessPendingAsync(provider, cancellationToken, progress);

    public (int Pending, int Downloading, int Completed, int Failed, int Unavailable) GetStatusCounts(string sourceId) =>
        _queue.GetStatusCounts(sourceId);

    public (int Current, int Maximum, int Active) GetConcurrencyStatus(string sourceId) =>
        _queue.GetConcurrencyStatus(sourceId);

    public ValueTask<IAsyncDisposable> AcquireProviderRequestAsync(
        string sourceId, CancellationToken cancellationToken = default) =>
        _queue.AcquireProviderRequestAsync(sourceId, cancellationToken);

    public void ReportProviderRequestSuccess(string sourceId) =>
        _queue.ReportProviderRequestSuccess(sourceId);

    public void ReportProviderRequestFailure(string sourceId, bool rateLimited = false) =>
        _queue.ReportProviderRequestFailure(sourceId, rateLimited);

    public void Refresh()
    {
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(UnavailableCount));
        OnPropertyChanged(nameof(TotalCount));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        ClearCompletedCommand.NotifyCanExecuteChanged();
        ClearAllCommand.NotifyCanExecuteChanged();
        RetryFailedCommand.NotifyCanExecuteChanged();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
