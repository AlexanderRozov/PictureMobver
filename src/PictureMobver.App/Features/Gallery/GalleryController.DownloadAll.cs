using Avalonia.Controls;
using Avalonia.Threading;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Shell;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Collections.ObjectModel;
using System.Threading.Channels;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Avalonia presenter for the Application-owned Download All workflow.
/// It feeds live discovery into DownloadAllRun and maps immutable progress events to controls.

/// </summary>
internal sealed partial class GalleryController
{
    private const int MaxDownloadLanes = 4;

    private readonly ObservableCollection<DownloadLane> _downloadLanes = [];
    private readonly DownloadAllViewModel _downloadAllViewModel;

    private GalleryDownloadAllSettings _downloadAllSettings = new();
    private CancellationTokenSource? _downloadAllCancellation;
    private DownloadAllRun? _downloadAllRun;
    private int _downloadAllPageLimit;
    private int _downloadAllImageLimit;

    private bool _downloadAllRunning
    {
        get => _downloadAllViewModel.IsRunning;
        set => _downloadAllViewModel.IsRunning = value;
    }

    private bool _downloadAllNavigating
    {
        get => _downloadAllViewModel.IsNavigating;
        set => _downloadAllViewModel.IsNavigating = value;
    }

    private bool _downloadAllStopRequested
    {
        get => _downloadAllViewModel.StopRequested;
        set => _downloadAllViewModel.StopRequested = value;
    }

    private bool _downloadAllStartingDiscovery
    {
        get => _downloadAllViewModel.StartingDiscovery;
        set => _downloadAllViewModel.StartingDiscovery = value;
    }

    private bool _downloadAllDiscoveryFailed
    {
        get => _downloadAllViewModel.DiscoveryFailed;
        set => _downloadAllViewModel.DiscoveryFailed = value;
    }

    private bool _downloadAllSearchCancellationRequested
    {
        get => _downloadAllViewModel.SearchCancellationRequested;
        set => _downloadAllViewModel.SearchCancellationRequested = value;
    }

    private bool _downloadAllSeedingExistingPosts
    {
        get => _downloadAllViewModel.SeedingExistingPosts;
        set => _downloadAllViewModel.SeedingExistingPosts = value;
    }

    // ---- persistence -------------------------------------------------------------------------------

    private void LoadDownloadAllSettings()
    {
        _downloadAllSettings = _services.DownloadAllSettingsStore.Load();
        _downloadAllSettings.DownloadExtensions ??= DownloadExtensionPolicy.Default.AllowedExtensions.ToList();
        _downloadAllSettings.IgnoredExtensions ??= [];

        if (!string.IsNullOrWhiteSpace(_downloadAllSettings.Destination))
        {
            _galleryDestination = _downloadAllSettings.Destination;
            _view.GalleryDestinationButton.Content = Path.GetFileName(
                _galleryDestination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        _services.ConfigureRule34Credentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
        _view.GalleryDownloadLanesList.ItemsSource = _downloadLanes;
        _view.GalleryDownloadLanesSlider.Value = Math.Clamp(_downloadAllSettings.Lanes, 1, MaxDownloadLanes);
        UpdateDownloadLanesLabel();
        _view.GalleryDownloadLanesSlider.ValueChanged += (_, _) =>
        {
            UpdateDownloadLanesLabel();
            _downloadAllSettings.Lanes = (int)_view.GalleryDownloadLanesSlider.Value;
            SaveDownloadAllSettings();
        };
        UpdateDownloadAllButton();
        if (_downloadAllSettings.Session is { Active: true } session)
            _view.GalleryStatusLabel.Text =
                $"An unfinished Download all was found (page {session.Page}). Press Resume download all to continue.";
    }

    private void UpdateDownloadLanesLabel() =>
        _view.GalleryDownloadLanesLabel.Text =
            $"Parallel downloads: {(int)_view.GalleryDownloadLanesSlider.Value} (each lane has its own selector and progress bar)";

    private void SaveDownloadAllSettings() =>
        _services.DownloadAllSettingsStore.Save(_downloadAllSettings);

    private DownloadExtensionPolicy ExtensionPolicy => new(
        _downloadAllSettings.DownloadExtensions,
        _downloadAllSettings.IgnoredExtensions);

    private bool IsDownloadExtensionAllowed(GalleryPost post) =>
        ExtensionPolicy.IsAllowed(post);

    private Task ShowGallerySettingsAsync() =>
        new GallerySettingsDialog(
            _owner, _view, _services, _providerSettingsStore,
            _downloadAllSettings, SaveDownloadAllSettings, SaveGalleryBrowserState).ShowAsync();

    private GalleryDownloadAllSession CaptureDownloadAllSession(bool active) => new()
    {
        Active = active,
        Tags = [.. _criteria.IncludedTags],
        AdvancedQuery = _view.GallerySearchBox.Text?.Trim(),
        SourceIds = [.. _browserNavigation.SelectedSourceIds],
        Page = _galleryPage,
        PageSize = (int)_view.GalleryPageSizeSlider.Value
    };

    private void UpdateDownloadAllButton()
    {
        _view.GalleryDownloadAllPagesButton.Content = _downloadAllRunning
            ? "Pause download all"
            : _downloadAllSettings.Session is { Active: true } session
                ? $"Resume download all · page {session.Page}"
                : "Download all";
        _view.GalleryDownloadAllStopButton.IsEnabled = _downloadAllRunning ||
            _downloadAllSettings.Session is { Active: true };
    }

    private bool IsSameSearch(GalleryDownloadAllSession session) =>
        session.Tags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(_criteria.IncludedTags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase) &&
        string.Equals(session.AdvancedQuery ?? string.Empty, _view.GallerySearchBox.Text?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
        session.SourceIds.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(_browserNavigation.SelectedSourceIds);

    private Task RestoreDownloadAllSessionAsync(GalleryDownloadAllSession session)
    {
        _criteria = new GallerySearchCriteria(session.Tags, _criteria.ExcludedTags, session.AdvancedQuery);
        RenderGallerySelectedTags();
        _view.GallerySearchBox.Text = session.AdvancedQuery;
        _view.GalleryPageSizeSlider.Value = Math.Clamp(
            session.PageSize, _view.GalleryPageSizeSlider.Minimum, _view.GalleryPageSizeSlider.Maximum);

        _browserNavigation.RestoreSelectedSources(session.SourceIds);
        foreach (var box in _view.GallerySourceSelectors.Children.OfType<CheckBox>())
            box.IsChecked = box.Tag is string id && _browserNavigation.IsSourceSelected(id);

        // Discovery is restarted after the pipeline is ready so newly found posts can
        // flow directly into its bounded channel instead of being accumulated first.
        _browserNavigation.ResetPage();
        return Task.CompletedTask;
    }

    // ---- main flow ---------------------------------------------------------------------------------

    private async Task ToggleDownloadAllAsync()
    {
        if (_downloadAllRunning)
        {
            PauseDownloadAll();
            return;
        }

        await RunDownloadAllAsync();
    }

    private void PauseDownloadAll()
    {
        if (!_downloadAllRunning)
            return;
        _downloadAllSearchCancellationRequested = true;
        _downloadAllRun?.Cancel();
        _downloadAllCancellation?.Cancel();
        _view.GalleryStatusLabel.Text = "Pausing Download all… current file will be retried or skipped on resume.";
    }

    private void StopDownloadAll()
    {
        if (_downloadAllRunning)
        {
            _downloadAllStopRequested = true;
            _downloadAllSearchCancellationRequested = true;
            _downloadAllRun?.Cancel();
            _downloadAllCancellation?.Cancel();
            _view.GalleryStatusLabel.Text = "Stopping Download all…";
            return;
        }

        _downloadAllSettings.Session = null;
        SaveDownloadAllSettings();
        UpdateDownloadAllButton();
        _view.GalleryDownloadAllProgressLabel.Text = "Download all session stopped";
        _view.GalleryDownloadAllProgressBar.Value = 0;
        _view.GalleryStatusLabel.Text = "Download all session cleared";
    }

    private async Task RunDownloadAllAsync()
    {
        if (_galleryDownloadRunning)
        {
            _view.GalleryStatusLabel.Text = "Pause the persistent queue before starting Download all";
            return;
        }
        if (_gallerySearchInProgress && _downloadAllSettings.Session is { Active: true })
        {
            _view.GalleryStatusLabel.Text = "The previous discovery request is still finishing after pause. Resume when the search settles.";
            return;
        }

        var selectedProviders = GetSelectedGalleryProviders();
        var pinterestSelected = selectedProviders.Any(provider =>
            provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase));
        if (pinterestSelected && selectedProviders.Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Select Pinterest by itself; Board IDs are provider-specific.";
            return;
        }
        if (pinterestSelected && !BuildGalleryQuery().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(term => term.StartsWith("board_id:", StringComparison.OrdinalIgnoreCase)))
        {
            _view.GalleryStatusLabel.Text = "Pinterest text search is not enabled yet. Enter board_id:<numeric-board-id> in the query.";
            return;
        }

        if (_browserNavigation.IsSourceSelected("x") && GetSelectedGalleryProviders().Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Select X by itself; X profile URLs cannot be combined with booru tag searches.";
            return;
        }
        if (_browserNavigation.IsSourceSelected("x") && string.IsNullOrWhiteSpace(_view.GallerySearchBox.Text))
        {
            _view.GalleryStatusLabel.Text = "For X, paste a profile URL or @handle into the Advanced query field.";
            return;
        }

        if (!await EnsureGalleryDestinationAsync())
            return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);

        var restartDiscovery = false;
        if (_downloadAllSettings.Session is { Active: true } saved &&
            (_galleryPosts.Count == 0 || IsSameSearch(saved)))
        {
            await RestoreDownloadAllSessionAsync(saved);
            restartDiscovery = !_gallerySearchInProgress;
        }

        if (_galleryPosts.Count == 0 && !_gallerySearchInProgress && !restartDiscovery)
        {
            _view.GalleryStatusLabel.Text = "Run a search first, then press Download all";
            return;
        }

        _ = int.TryParse(_view.GalleryDownloadPageLimitInput.Text, out _downloadAllPageLimit);
        _ = int.TryParse(_view.GalleryDownloadImageLimitInput.Text, out _downloadAllImageLimit);
        _downloadAllPageLimit = Math.Max(0, _downloadAllPageLimit);
        _downloadAllImageLimit = Math.Max(0, _downloadAllImageLimit);

        _downloadAllCancellation = new CancellationTokenSource();
        var token = _downloadAllCancellation.Token;
        _downloadAllViewModel.ResetProgress();
        _downloadAllRunning = true;
        _downloadAllStopRequested = false;
        _downloadAllDiscoveryFailed = false;
        _downloadAllSearchCancellationRequested = false;
        _browserNavigation.ResetPage();

        var activeSession = CaptureDownloadAllSession(active: true);
        activeSession.Page = 1;
        _downloadAllSettings.Session = activeSession;
        SaveDownloadAllSettings();

        _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
        _view.GalleryDownloadAllProgressBar.Value = 0;
        _view.GalleryDownloadAllProgressLabel.Text = "Starting downloads while discovery continues…";
        UpdateDownloadAllButton();

        var sourceIds = _galleryProviders.Providers.Select(provider => provider.SourceId)
            .Concat(_galleryPosts.Select(item => item.Post.SourceId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sourceIds.Length == 0)
            sourceIds = ["danbooru"];

        var configuredLanes = Math.Clamp((int)_view.GalleryDownloadLanesSlider.Value, 1, MaxDownloadLanes);
        var laneCount = Math.Max(1, Math.Min(configuredLanes,
            _services.DownloadAllCoordinator.GetMaxLaneCount(sourceIds)));
        _downloadLanes.Clear();
        for (var number = 1; number <= laneCount; number++)
            _downloadLanes.Add(new DownloadLane(number));

        var run = _services.DownloadAllCoordinator.Start(new DownloadAllOptions(
            _galleryDestination!,
            laneCount,
            _downloadAllPageLimit,
            _downloadAllImageLimit,
            500,
            sourceIds,
            _localGalleryFileIndex.Stems,
            ExtensionPolicy));
        _downloadAllRun = run;
        run.ProgressChanged += progress => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_downloadAllRun, run))
                ShowDownloadAllProgress(progress);
        });
        run.LaneChanged += progress => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_downloadAllRun, run) ||
                progress.Lane < 1 || progress.Lane > _downloadLanes.Count)
                return;
            var lane = _downloadLanes[progress.Lane - 1];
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
            if (ReferenceEquals(_downloadAllRun, run))
                ApplyDownloadAllItemProgress(progress);
        });

        var completed = false;
        try
        {
            // If discovery was already in progress, its first results are already in the
            // collection. The same Application-owned target set prevents duplicate enqueue.
            if (!restartDiscovery)
            {
                _downloadAllSeedingExistingPosts = true;
                try
                {
                    foreach (var preview in _galleryPosts.ToArray())
                    {
                        await QueueDiscoveredDownloadAsync(preview, preview.DiscoveryPage);
                        if (run.IsCancellationRequested)
                            break;
                    }
                }
                finally
                {
                    _downloadAllSeedingExistingPosts = false;
                }
            }

            if (restartDiscovery)
            {
                _downloadAllStartingDiscovery = true;
                try
                {
                    _ = SearchGalleryAsync(true);
                }
                finally
                {
                    _downloadAllStartingDiscovery = false;
                }
            }
            else if (!_gallerySearchInProgress)
                run.CompleteDiscovery();

            await run.Completion;
            completed = !run.IsCancellationRequested && !_downloadAllDiscoveryFailed && !run.IsDiscoveryFailed;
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
            run.CompleteDiscovery(failed: _downloadAllDiscoveryFailed);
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

            _downloadAllRunning = false;
            _downloadAllCancellation?.Dispose();
            _downloadAllCancellation = null;
            if (ReferenceEquals(_downloadAllRun, run))
                _downloadAllRun = null;
            await run.DisposeAsync();
            foreach (var lane in _downloadLanes)
                lane.SetIdle();

            _downloadAllPageLimit = 0;
            _downloadAllImageLimit = 0;
            _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
            if (completed || _downloadAllStopRequested)
                _downloadAllSettings.Session = null;
            else
            {
                var session = CaptureDownloadAllSession(active: true);
                session.Page = 1;
                _downloadAllSettings.Session = session;
            }
            SaveDownloadAllSettings();
            UpdateDownloadAllButton();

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
            else if (_downloadAllStopRequested)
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
            else if (_downloadAllDiscoveryFailed || run.IsDiscoveryFailed)
            {
                _view.GalleryDownloadAllProgressLabel.Text = $"Paused after discovery error · {summary}";
                _view.GalleryStatusLabel.Text =
                    "Gallery discovery failed during Download all. Progress is saved; resume will retry discovery from the beginning.";
            }
        }
    }

    private async Task QueueDiscoveredDownloadAsync(GalleryPostPreview preview, int page)
    {
        var run = _downloadAllRun;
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

    private void ApplyDownloadAllItemProgress(DownloadAllItemProgress progress)
    {
        if ((progress.State is DownloadAllItemState.Done or DownloadAllItemState.ReducedQuality) &&
            !string.IsNullOrWhiteSpace(progress.FilePath) &&
            File.Exists(progress.FilePath))
        {
            // Import independently of whether the post is still present in the visible
            // gallery collection. Download All can outlive search-result UI changes.
            _ = ImportDownloadedProviderTagsAsync(progress.Post, progress.FilePath);
        }

        var preview = _galleryDiscoveredPosts.FirstOrDefault(item =>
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
                    InvalidateLocalGalleryFile(preview);
                else
                    preview.SetDownloadState(GalleryDownloadState.None, message: progress.Message);
                break;
            case DownloadAllItemState.Failed:
                preview.SetDownloadState(GalleryDownloadState.Failed, message: progress.Message);
                break;
            case DownloadAllItemState.ReducedQuality:
                if (!string.IsNullOrWhiteSpace(progress.FilePath) && File.Exists(progress.FilePath))
                {
                    _localGalleryFileIndex.Add(progress.Post.SourceId, progress.Post.Id, progress.FilePath);
                    if (_localGalleryFileIndex.TryGet(progress.Post.SourceId, progress.Post.Id, out var sampleFile))
                        preview.SetLocalFile(sampleFile);
                }
                preview.SetDownloadState(GalleryDownloadState.ReducedQuality, message: progress.Message);
                break;
            case DownloadAllItemState.Done:
                if (!string.IsNullOrWhiteSpace(progress.FilePath) && File.Exists(progress.FilePath))
                {
                    _localGalleryFileIndex.Add(progress.Post.SourceId, progress.Post.Id, progress.FilePath);
                    if (_localGalleryFileIndex.TryGet(progress.Post.SourceId, progress.Post.Id, out var localFile))
                        preview.SetLocalFile(localFile);
                }
                preview.SetDownloadState(GalleryDownloadState.Done, message: progress.Message);
                break;
        }
    }

    private async Task ImportDownloadedProviderTagsAsync(GalleryPost post, string localPath)
    {
        try
        {
            await _galleryTags.ImportProviderTagsForDownloadedFileAsync(localPath, post);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text =
                $"Downloaded {post.SourceId} #{post.Id}, but provider tags could not be saved: {exception.Message}";
        }
    }

    private void ShowDownloadAllProgress(DownloadAllProgress progress)
    {
        _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
        _view.GalleryDownloadAllProgressBar.Value =
            progress.Total == 0 ? 0 : progress.Completed * 100d / progress.Total;
        var text = $"Discovered {progress.Total:N0} · {progress.Completed:N0} completed · {progress.Downloaded:N0} new" +
            (progress.Skipped > 0 ? $" · {progress.Skipped:N0} already on disk / skipped" : string.Empty) +
            (progress.Reduced > 0 ? $" · {progress.Reduced:N0} sample only" : string.Empty) +
            (progress.Failed > 0 ? $" · {progress.Failed:N0} failed" : string.Empty) +
            $" · {progress.AllowedLanes}/{progress.LaneCount} lane(s)";
        _downloadAllViewModel.UpdatePageProgress(
            progress.Page, 0, progress.Total, progress.Completed,
            progress.Skipped, progress.Reduced, progress.Failed);
        _view.GalleryDownloadAllProgressLabel.Text = text;
        _view.GalleryStatusLabel.Text = string.IsNullOrWhiteSpace(progress.Message)
            ? "Download all · " + text
            : $"Download all · {progress.Message} · {text}";
    }
}