using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PictureMobver.Application.Gallery;

/// <summary>Application state and commands for the live Download All pipeline.</summary>
public sealed class DownloadAllViewModel : INotifyPropertyChanged
{
    private readonly Func<Task> _toggle;
    private readonly Action _pause;
    private readonly Action _stop;
    private bool _isRunning;
    private bool _isNavigating;
    private bool _stopRequested;
    private bool _startingDiscovery;
    private bool _discoveryFailed;
    private bool _searchCancellationRequested;
    private bool _seedingExistingPosts;
    private int _currentPage;
    private int _totalPages;
    private int _discoveredCount;
    private int _queuedCount;
    private int _completedCount;
    private int _skippedCount;
    private int _reducedCount;
    private int _failedCount;
    private string _status = string.Empty;

    public DownloadAllViewModel(Func<Task> toggle, Action pause, Action stop)
    {
        _toggle = toggle ?? throw new ArgumentNullException(nameof(toggle));
        _pause = pause ?? throw new ArgumentNullException(nameof(pause));
        _stop = stop ?? throw new ArgumentNullException(nameof(stop));
        ToggleCommand = new AsyncCommand(_ => _toggle());
        PauseCommand = new AsyncCommand(_ =>
        {
            _pause();
            return Task.CompletedTask;
        }, () => IsRunning);
        StopCommand = new AsyncCommand(_ =>
        {
            _stop();
            return Task.CompletedTask;
        });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AsyncCommand ToggleCommand { get; }
    public AsyncCommand PauseCommand { get; }
    public AsyncCommand StopCommand { get; }

    public bool IsRunning { get => _isRunning; set => SetField(ref _isRunning, value); }
    public bool IsNavigating { get => _isNavigating; set => SetField(ref _isNavigating, value); }
    public bool StopRequested { get => _stopRequested; set => SetField(ref _stopRequested, value); }
    public bool StartingDiscovery { get => _startingDiscovery; set => SetField(ref _startingDiscovery, value); }
    public bool DiscoveryFailed { get => _discoveryFailed; set => SetField(ref _discoveryFailed, value); }
    public bool SearchCancellationRequested { get => _searchCancellationRequested; set => SetField(ref _searchCancellationRequested, value); }
    public bool SeedingExistingPosts { get => _seedingExistingPosts; set => SetField(ref _seedingExistingPosts, value); }
    public int CurrentPage { get => _currentPage; private set => SetField(ref _currentPage, value); }
    public int TotalPages { get => _totalPages; private set => SetField(ref _totalPages, value); }
    public int DiscoveredCount { get => _discoveredCount; private set => SetField(ref _discoveredCount, value); }
    public int QueuedCount { get => _queuedCount; private set => SetField(ref _queuedCount, value); }
    public int CompletedCount { get => _completedCount; private set => SetField(ref _completedCount, value); }
    public int SkippedCount { get => _skippedCount; private set => SetField(ref _skippedCount, value); }
    public int ReducedCount { get => _reducedCount; private set => SetField(ref _reducedCount, value); }
    public int FailedCount { get => _failedCount; private set => SetField(ref _failedCount, value); }
    public string Status { get => _status; private set => SetField(ref _status, value); }

    public void ResetProgress()
    {
        CurrentPage = 0;
        TotalPages = 0;
        DiscoveredCount = 0;
        QueuedCount = 0;
        CompletedCount = 0;
        SkippedCount = 0;
        ReducedCount = 0;
        FailedCount = 0;
        Status = string.Empty;
    }

    public void UpdateDiscovery(int page, int totalPages, int discovered, int queued)
    {
        CurrentPage = Math.Max(0, page);
        TotalPages = Math.Max(0, totalPages);
        DiscoveredCount = Math.Max(0, discovered);
        QueuedCount = Math.Max(0, queued);
    }

    public void UpdatePageProgress(
        int page, int totalPages, int discovered, int completed, int skipped, int reduced, int failed)
    {
        CurrentPage = Math.Max(0, page);
        TotalPages = Math.Max(0, totalPages);
        DiscoveredCount = Math.Max(0, discovered);
        CompletedCount = Math.Max(0, completed);
        SkippedCount = Math.Max(0, skipped);
        ReducedCount = Math.Max(0, reduced);
        FailedCount = Math.Max(0, failed);
        QueuedCount = Math.Max(0, DiscoveredCount - CompletedCount - SkippedCount - ReducedCount - FailedCount);
    }

    public void SetStatus(string status) => Status = status ?? string.Empty;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName == nameof(IsRunning))
            PauseCommand.NotifyCanExecuteChanged();
        return true;
    }
}
