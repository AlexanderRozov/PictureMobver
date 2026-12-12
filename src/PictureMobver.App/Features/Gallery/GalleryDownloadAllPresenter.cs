using Avalonia.Threading;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Collections.ObjectModel;
using System.Threading.Channels;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Owns the Download all workflow: persisted settings and resume session, lane widgets,
/// discovery-to-download feeding for <see cref="DownloadAllRun"/> and progress mapping.
/// The controller only supplies the current gallery state and starts searches on request.
/// </summary>
internal sealed class GalleryDownloadAllPresenter
{
    private const int MaxDownloadLanes = 4;

    private readonly GalleryView _view;
    private readonly IDownloadAllSettingsStore _settingsStore;
    private readonly DownloadAllCoordinator _coordinator;
    private readonly GalleryLocalTagService _localTags;
    private readonly ILocalGalleryFileIndex _localFileIndex;
    private readonly Func<IReadOnlyList<GalleryPostPreview>> _visiblePosts;
    private readonly Func<IReadOnlyList<GalleryPostPreview>> _discoveredPosts;
    private readonly Func<IReadOnlyCollection<IGallerySourceProvider>> _allProviders;
    private readonly Func<IReadOnlyList<IGallerySourceProvider>> _selectedProviders;
    private readonly Func<string> _buildQuery;
    private readonly Func<GalleryDownloadAllSession> _captureSession;
    private readonly Func<GalleryDownloadAllSession, bool> _isSameSearch;
    private readonly Action<GalleryDownloadAllSession> _restoreSession;
    private readonly Action _resetPage;
    private readonly Func<Task<bool>> _ensureDestination;
    private readonly Func<Task> _refreshLocalIndex;
    private readonly Func<Task> _startSearch;
    private readonly Func<bool> _isSearchInProgress;
    private readonly Func<bool> _isQueueRunning;
    private readonly Action<GalleryPostPreview> _invalidateLocalFile;
    private readonly Action<string> _applyDestination;
    private readonly Action<string?, string?> _configureRule34;

    private readonly ObservableCollection<DownloadLane> _lanes = [];
    private readonly DownloadAllViewModel _progress = new();

    private GalleryDownloadAllSettings _settings = new();
    private CancellationTokenSource? _cancellation;
    private DownloadAllRun? _run;
    private int _pageLimit;
    private int _imageLimit;

    public GalleryDownloadAllPresenter(
        GalleryView view,
        IDownloadAllSettingsStore settingsStore,
        DownloadAllCoordinator coordinator,
        GalleryLocalTagService localTags,
        ILocalGalleryFileIndex localFileIndex,
        Func<IReadOnlyList<GalleryPostPreview>> visiblePosts,
        Func<IReadOnlyList<GalleryPostPreview>> discoveredPosts,
        Func<IReadOnlyCollection<IGallerySourceProvider>> allProviders,
        Func<IReadOnlyList<IGallerySourceProvider>> selectedProviders,
        Func<string> buildQuery,
        Func<GalleryDownloadAllSession> captureSession,
        Func<GalleryDownloadAllSession, bool> isSameSearch,
        Action<GalleryDownloadAllSession> restoreSession,
        Action resetPage,
        Func<Task<bool>> ensureDestination,
        Func<Task> refreshLocalIndex,
        Func<Task> startSearch,
        Func<bool> isSearchInProgress,
        Func<bool> isQueueRunning,
        Action<GalleryPostPreview> invalidateLocalFile,
        Action<string> applyDestination,
        Action<string?, string?> configureRule34)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _localTags = localTags ?? throw new ArgumentNullException(nameof(localTags));
        _localFileIndex = localFileIndex ?? throw new ArgumentNullException(nameof(localFileIndex));
        _visiblePosts = visiblePosts ?? throw new ArgumentNullException(nameof(visiblePosts));
        _discoveredPosts = discoveredPosts ?? throw new ArgumentNullException(nameof(discoveredPosts));
        _allProviders = allProviders ?? throw new ArgumentNullException(nameof(allProviders));
        _selectedProviders = selectedProviders ?? throw new ArgumentNullException(nameof(selectedProviders));
        _buildQuery = buildQuery ?? throw new ArgumentNullException(nameof(buildQuery));
        _captureSession = captureSession ?? throw new ArgumentNullException(nameof(captureSession));
        _isSameSearch = isSameSearch ?? throw new ArgumentNullException(nameof(isSameSearch));
        _restoreSession = restoreSession ?? throw new ArgumentNullException(nameof(restoreSession));
        _resetPage = resetPage ?? throw new ArgumentNullException(nameof(resetPage));
        _ensureDestination = ensureDestination ?? throw new ArgumentNullException(nameof(ensureDestination));
        _refreshLocalIndex = refreshLocalIndex ?? throw new ArgumentNullException(nameof(refreshLocalIndex));
        _startSearch = startSearch ?? throw new ArgumentNullException(nameof(startSearch));
        _isSearchInProgress = isSearchInProgress ?? throw new ArgumentNullException(nameof(isSearchInProgress));
        _isQueueRunning = isQueueRunning ?? throw new ArgumentNullException(nameof(isQueueRunning));
        _invalidateLocalFile = invalidateLocalFile ?? throw new ArgumentNullException(nameof(invalidateLocalFile));
        _applyDestination = applyDestination ?? throw new ArgumentNullException(nameof(applyDestination));
        _configureRule34 = configureRule34 ?? throw new ArgumentNullException(nameof(configureRule34));
    }

    /// <summary>Settings object shared with the settings dialog and extension policy.</summary>
    public GalleryDownloadAllSettings Settings => _settings;

    public bool IsRunning => _progress.IsRunning;

    public bool IsNavigating
    {
        get => _progress.IsNavigating;
        set => _progress.IsNavigating = value;
    }

    public bool SearchCancellationRequested
    {
        get => _progress.SearchCancellationRequested;
        set => _progress.SearchCancellationRequested = value;
    }

    public bool IsStartingDiscovery => _progress.StartingDiscovery;

    public bool IsSeedingExistingPosts
    {
        get => _progress.SeedingExistingPosts;
        set => _progress.SeedingExistingPosts = value;
    }

    /// <summary>Cancellation token shared with the discovery search started by this workflow.</summary>
    public CancellationToken? CancellationToken => _cancellation?.Token;

    public int PageLimit => _pageLimit;

    public int ImageLimit => _imageLimit;

    public DownloadExtensionPolicy ExtensionPolicy => new(
        _settings.DownloadExtensions,
        _settings.IgnoredExtensions);

    public bool IsExtensionAllowed(GalleryPost post) => ExtensionPolicy.IsAllowed(post);

    public bool HasReachedImageLimit =>
        _imageLimit > 0 && _run is { } run && run.Total >= _imageLimit;

    public void Load()
    {
        _settings = _settingsStore.Load();
        _settings.DownloadExtensions ??= DownloadExtensionPolicy.Default.AllowedExtensions.ToList();
        _settings.IgnoredExtensions ??= [];

        if (!string.IsNullOrWhiteSpace(_settings.Destination))
            _applyDestination(_settings.Destination);

        _configureRule34(_settings.Rule34ApiKey, _settings.Rule34UserId);
        _view.GalleryDownloadLanesList.ItemsSource = _lanes;
        _view.GalleryDownloadLanesSlider.Value = Math.Clamp(_settings.Lanes, 1, MaxDownloadLanes);
        UpdateLanesLabel();
        _view.GalleryDownloadLanesSlider.ValueChanged += (_, _) =>
        {
            UpdateLanesLabel();
            _settings.Lanes = (int)_view.GalleryDownloadLanesSlider.Value;
            Save();
        };
        UpdateButton();
        if (_settings.Session is { Active: true } session)
        {
            _view.GalleryStatusLabel.Text =
                $"An unfinished Download all was found (page {session.Page}). Press Resume download all to continue.";
        }
    }

    public void Save() => _settingsStore.Save(_settings);

    public void SetDestination(string? path)
    {
        _settings.Destination = path;
        Save();
    }

    public void UpdateButton()
    {
        _view.GalleryDownloadAllPagesButton.Content = IsRunning
            ? "Pause download all"
            : _settings.Session is { Active: true } session
                ? $"Resume download all · page {session.Page}"
                : "Download all";
        _view.GalleryDownloadAllStopButton.IsEnabled = IsRunning ||
            _settings.Session is { Active: true };
    }

    public async Task ToggleAsync()
    {
        if (IsRunning)
        {
            Pause();
            return;
        }

        await RunAsync();
    }

    public void Pause()
    {
        if (!IsRunning)
            return;
        SearchCancellationRequested = true;
        _run?.Cancel();
        _cancellation?.Cancel();
        _view.GalleryStatusLabel.Text = "Pausing Download all… current file will be retried or skipped on resume.";
    }

    public void Stop()
    {
        if (IsRunning)
        {
            _progress.StopRequested = true;
            SearchCancellationRequested = true;
            _run?.Cancel();
            _cancellation?.Cancel();
            _view.GalleryStatusLabel.Text = "Stopping Download all…";
            return;
        }

        _settings.Session = null;
        Save();
        UpdateButton();
        _view.GalleryDownloadAllProgressLabel.Text = "Download all session stopped";
        _view.GalleryDownloadAllProgressBar.Value = 0;
        _view.GalleryStatusLabel.Text = "Download all session cleared";
    }

    /// <summary>Cancels in-flight work during application shutdown.</summary>
    public void Cancel()
    {
        _run?.Cancel();
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
    }

    public void RemoveExistingTarget(string stem) => _run?.RemoveExistingTarget(stem);

    /// <summary>Marks the active discovery as failed without tearing the run down.</summary>
    public void MarkDiscoveryFailed()
    {
        if (_run is not null)
            _progress.DiscoveryFailed = true;
    }

    /// <summary>
    /// Finishes discovery once the search settles. Skipped while existing posts are still
    /// being seeded, because the run must accept the rest of that seed batch first.
    /// </summary>
    public void CompleteDiscoveryAfterSearch()
    {
        if (!IsSeedingExistingPosts)
            _run?.CompleteDiscovery(failed: _progress.DiscoveryFailed);
    }

    /// <summary>Feeds one discovered result into the active run; no-op when it is not running.</summary>
    public async Task QueueDiscoveredAsync(GalleryPostPreview preview, int page)
    {
        var run = _run;
        if (run is null)
            return;

        try
        {
            await run.EnqueueAsync(
                preview.Post,
                page,
                preview.LocalFilePath,
                preview.LocalFilePath is { } localPath && File.Exists(localPath),
                preview.LocalFileIsSample);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
        catch (ChannelClosedException)
        {
            // Discovery can finish while the final provider callback is still unwinding.
        }
    }

    private void UpdateLanesLabel() =>
        _view.GalleryDownloadLanesLabel.Text =
            $"Parallel downloads: {(int)_view.GalleryDownloadLanesSlider.Value} (each lane has its own selector and progress bar)";

    private async Task RunAsync()
    {
        if (_isQueueRunning())
        {
            _view.GalleryStatusLabel.Text = "Pause the persistent queue before starting Download all";
            return;
        }
        if (_isSearchInProgress() && _settings.Session is { Active: true })
        {
            _view.GalleryStatusLabel.Text = "The previous discovery request is still finishing after pause. Resume when the search settles.";
            return;
        }

        var selectedProviders = _selectedProviders();
        var pinterestSelected = selectedProviders.Any(provider =>
            provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase));
        if (pinterestSelected && selectedProviders.Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Select Pinterest by itself; Board IDs are provider-specific.";
            return;
        }
        if (pinterestSelected && !_buildQuery().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(term => term.StartsWith("board_id:", StringComparison.OrdinalIgnoreCase)))
        {
            _view.GalleryStatusLabel.Text = "Pinterest text search is not enabled yet. Enter board_id:<numeric-board-id> in the query.";
            return;
        }

        var xSelected = selectedProviders.Any(provider =>
            provider.SourceId.Equals("x", StringComparison.OrdinalIgnoreCase));
        if (xSelected && selectedProviders.Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Select X by itself; X profile URLs cannot be combined with booru tag searches.";
            return;
        }
        if (xSelected && string.IsNullOrWhiteSpace(_view.GallerySearchBox.Text))
        {
            _view.GalleryStatusLabel.Text = "For X, paste a profile URL or @handle into the Advanced query field.";
            return;
        }

        if (!await _ensureDestination())
            return;
        await _refreshLocalIndex();

        var visiblePosts = _visiblePosts();
        var restartDiscovery = false;
        if (_settings.Session is { Active: true } saved &&
            (visiblePosts.Count == 0 || _isSameSearch(saved)))
        {
            _restoreSession(saved);
            restartDiscovery = !_isSearchInProgress();
        }

        if (visiblePosts.Count == 0 && !_isSearchInProgress() && !restartDiscovery)
        {
            _view.GalleryStatusLabel.Text = "Run a search first, then press Download all";
            return;
        }

        _ = int.TryParse(_view.GalleryDownloadPageLimitInput.Text, out _pageLimit);
        _ = int.TryParse(_view.GalleryDownloadImageLimitInput.Text, out _imageLimit);
        _pageLimit = Math.Max(0, _pageLimit);
        _imageLimit = Math.Max(0, _imageLimit);

        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        _progress.ResetProgress();
        _progress.IsRunning = true;
        _progress.StopRequested = false;
        _progress.DiscoveryFailed = false;
        SearchCancellationRequested = false;
        _resetPage();

        var activeSession = _captureSession();
        activeSession.Page = 1;
        _settings.Session = activeSession;
        Save();

        _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
        _view.GalleryDownloadAllProgressBar.Value = 0;
        _view.GalleryDownloadAllProgressLabel.Text = "Starting downloads while discovery continues…";
        UpdateButton();

        var sourceIds = _allProviders().Select(provider => provider.SourceId)
            .Concat(visiblePosts.Select(item => item.Post.SourceId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sourceIds.Length == 0)
            sourceIds = ["danbooru"];

        var configuredLanes = Math.Clamp((int)_view.GalleryDownloadLanesSlider.Value, 1, MaxDownloadLanes);
        var laneCount = Math.Max(1, Math.Min(configuredLanes,
            _coordinator.GetMaxLaneCount(sourceIds)));
        _lanes.Clear();
        for (var number = 1; number <= laneCount; number++)
            _lanes.Add(new DownloadLane(number));

        var run = _coordinator.Start(new DownloadAllOptions(
            _settings.Destination!,
            laneCount,
            _pageLimit,
            _imageLimit,
            500,
            sourceIds,
            _localFileIndex.Stems,
            ExtensionPolicy));
        _run = run;
        run.ProgressChanged += progress => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_run, run))
                ShowProgress(progress);
        });
        run.LaneChanged += progress => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_run, run) ||
                progress.Lane < 1 || progress.Lane > _lanes.Count)
                return;
            var lane = _lanes[progress.Lane - 1];
            if (progress.IsIdle)
                lane.SetIdle(progress.Title);
            else
            {
                lane.Title = progress.Title;
                lane.Progress = progress.Progress;
                lane.IsIndeterminate = progress.IsIndeterminate;
            }
        });
        run.ItemChanged += progress => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_run, run))
                ApplyItemProgress(progress);
        });

        var completed = false;
        try
        {
            // If discovery was already in progress, its first results are already in the
            // collection. The same Application-owned target set prevents duplicate enqueue.
            if (!restartDiscovery)
            {
                IsSeedingExistingPosts = true;
                try
                {
                    foreach (var preview in _visiblePosts().ToArray())
                    {
                        await QueueDiscoveredAsync(preview, preview.DiscoveryPage);
                        if (run.IsCancellationRequested)
                            break;
                    }
                }
                finally
                {
                    IsSeedingExistingPosts = false;
                }
            }

            if (restartDiscovery)
            {
                _progress.StartingDiscovery = true;
                try
                {
                    _ = _startSearch();
                }
                finally
                {
                    _progress.StartingDiscovery = false;
                }
            }
            else if (!_isSearchInProgress())
                run.CompleteDiscovery();

            await run.Completion;
            completed = !run.IsCancellationRequested && !_progress.DiscoveryFailed && !run.IsDiscoveryFailed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || run.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _view.GalleryStatusLabel.Text = $"Download all failed: {ex.Message}";
            run.CompleteDiscovery(failed: true);
        }
        finally
        {
            run.CompleteDiscovery(failed: _progress.DiscoveryFailed);
            try { await run.Completion; }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                _view.GalleryStatusLabel.Text = $"Download All shutdown warning: {exception.Message}";
            }

            var totals = run.CurrentProgress;
            var downloadedTotal = totals.Downloaded;
            var failedTotal = totals.Failed;
            var skippedTotal = totals.Skipped;
            var reducedTotal = totals.Reduced;
            var attemptedTotal = totals.Total;

            _progress.IsRunning = false;
            _cancellation?.Dispose();
            _cancellation = null;
            if (ReferenceEquals(_run, run))
                _run = null;
            await run.DisposeAsync();
            foreach (var lane in _lanes)
                lane.SetIdle();

            _pageLimit = 0;
            _imageLimit = 0;
            _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
            if (completed || _progress.StopRequested)
                _settings.Session = null;
            else
            {
                var session = _captureSession();
                session.Page = 1;
                _settings.Session = session;
            }
            Save();
            UpdateButton();

            var summary = $"{downloadedTotal:N0} downloaded" +
                (skippedTotal > 0 ? $" · {skippedTotal:N0} already on disk / skipped" : string.Empty) +
                (reducedTotal > 0 ? $" · {reducedTotal:N0} sample only" : string.Empty) +
                $" · {failedTotal:N0} failed";
            if (completed)
            {
                _view.GalleryDownloadAllProgressLabel.Text =
                    $"Finished · {summary} · {attemptedTotal:N0} discovered";
                _view.GalleryDownloadAllProgressBar.Value = 100;
                _view.GalleryStatusLabel.Text = $"Download all finished · {downloadedTotal:N0} downloaded" +
                    (failedTotal > 0 ? $" · {failedTotal:N0} not downloaded (see download-all-failed.log)" : string.Empty);
            }
            else if (_progress.StopRequested)
            {
                _view.GalleryDownloadAllProgressLabel.Text =
                    $"Stopped · {downloadedTotal:N0} downloaded · session cleared";
                _view.GalleryDownloadAllProgressBar.Value = 0;
                _view.GalleryStatusLabel.Text = "Download all stopped · saved files are kept";
            }
            else if (token.IsCancellationRequested || run.IsCancellationRequested)
            {
                _view.GalleryDownloadAllProgressLabel.Text = $"Paused · {summary}";
                _view.GalleryStatusLabel.Text =
                    $"Download all paused · {downloadedTotal:N0} downloaded. Resume will rediscover from the beginning and skip completed files.";
            }
            else if (_progress.DiscoveryFailed || run.IsDiscoveryFailed)
            {
                _view.GalleryDownloadAllProgressLabel.Text = $"Paused after discovery error · {summary}";
                _view.GalleryStatusLabel.Text =
                    "Gallery discovery failed during Download all. Progress is saved; resume will retry discovery from the beginning.";
            }
        }
    }

    private void ApplyItemProgress(DownloadAllItemProgress progress)
    {
        if ((progress.State is DownloadAllItemState.Done or DownloadAllItemState.ReducedQuality) &&
            !string.IsNullOrWhiteSpace(progress.FilePath) &&
            File.Exists(progress.FilePath))
        {
            // Import independently of whether the post is still present in the visible
            // gallery collection. Download All can outlive search-result UI changes.
            _ = ImportProviderTagsAsync(progress.Post, progress.FilePath);
        }

        var preview = _discoveredPosts().FirstOrDefault(item =>
            item.Post.SourceId.Equals(progress.Post.SourceId, StringComparison.OrdinalIgnoreCase) &&
            item.Post.Id == progress.Post.Id);
        if (preview is null)
            return;

        switch (progress.State)
        {
            case DownloadAllItemState.Active:
                preview.SetDownloadState(GalleryDownloadState.Active, progress.Lane);
                break;
            case DownloadAllItemState.None:
                if (progress.Message == "Stale local file entry removed")
                    _invalidateLocalFile(preview);
                else
                    preview.SetDownloadState(GalleryDownloadState.None, message: progress.Message);
                break;
            case DownloadAllItemState.Failed:
                preview.SetDownloadState(GalleryDownloadState.Failed, message: progress.Message);
                break;
            case DownloadAllItemState.ReducedQuality:
                if (!string.IsNullOrWhiteSpace(progress.FilePath) && File.Exists(progress.FilePath))
                {
                    _localFileIndex.Add(progress.Post.SourceId, progress.Post.Id, progress.FilePath);
                    if (_localFileIndex.TryGet(progress.Post.SourceId, progress.Post.Id, out var sampleFile))
                        preview.SetLocalFile(sampleFile);
                }
                preview.SetDownloadState(GalleryDownloadState.ReducedQuality, message: progress.Message);
                break;
            case DownloadAllItemState.Done:
                if (!string.IsNullOrWhiteSpace(progress.FilePath) && File.Exists(progress.FilePath))
                {
                    _localFileIndex.Add(progress.Post.SourceId, progress.Post.Id, progress.FilePath);
                    if (_localFileIndex.TryGet(progress.Post.SourceId, progress.Post.Id, out var localFile))
                        preview.SetLocalFile(localFile);
                }
                preview.SetDownloadState(GalleryDownloadState.Done, message: progress.Message);
                break;
        }
    }

    private async Task ImportProviderTagsAsync(GalleryPost post, string localPath)
    {
        try
        {
            await _localTags.ImportProviderTagsForDownloadedFileAsync(localPath, post);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text =
                $"Downloaded {post.SourceId} #{post.Id}, but provider tags could not be saved: {exception.Message}";
        }
    }

    private void ShowProgress(DownloadAllProgress progress)
    {
        _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
        _view.GalleryDownloadAllProgressBar.Value =
            progress.Total == 0 ? 0 : progress.Completed * 100d / progress.Total;
        var text = $"Discovered {progress.Total:N0} · {progress.Completed:N0} completed · {progress.Downloaded:N0} new" +
            (progress.Skipped > 0 ? $" · {progress.Skipped:N0} already on disk / skipped" : string.Empty) +
            (progress.Reduced > 0 ? $" · {progress.Reduced:N0} sample only" : string.Empty) +
            (progress.Failed > 0 ? $" · {progress.Failed:N0} failed" : string.Empty) +
            $" · {progress.AllowedLanes}/{progress.LaneCount} lane(s)";
        _progress.UpdatePageProgress(
            progress.Page, 0, progress.Total, progress.Completed,
            progress.Skipped, progress.Reduced, progress.Failed);
        _view.GalleryDownloadAllProgressLabel.Text = text;
        _view.GalleryStatusLabel.Text = string.IsNullOrWhiteSpace(progress.Message)
            ? "Download all · " + text
            : $"Download all · {progress.Message} · {text}";
    }
}
