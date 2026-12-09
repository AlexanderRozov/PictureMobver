using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;

namespace PictureMobver.App;

/// <summary>Owns sequential gallery traversal, pause/stop state and durable per-media outcomes.</summary>
internal sealed class GalleryViewerSequentialSession : IAsyncDisposable
{
    private readonly IReadOnlyList<GalleryPost> _posts;
    private readonly GallerySourceProviderRegistry _providers;
    private readonly GalleryDownloadOutcomeJournal? _outcomeJournal;
    private readonly Func<GalleryPost, int, int, CancellationToken, Task<GalleryViewerSequentialMediaResult>> _processMediaAsync;
    private readonly Action<int, int, int> _positionChanged;
    private readonly Action<string> _statusChanged;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _pauseSync = new();
    private TaskCompletionSource _resumeSignal = CompletedSignal();
    private Task _runTask = Task.CompletedTask;
    private bool _isPaused;
    private bool _isStopped;
    private bool _isCompleted;
    private int _postIndex;
    private int _mediaIndex;
    private int _savedCount;
    private int _failedCount;

    public GalleryViewerSequentialSession(
        IReadOnlyList<GalleryPost> posts,
        GallerySourceProviderRegistry providers,
        GalleryDownloadOutcomeJournal? outcomeJournal,
        Func<GalleryPost, int, int, CancellationToken, Task<GalleryViewerSequentialMediaResult>> processMediaAsync,
        Action<int, int, int> positionChanged,
        Action<string> statusChanged)
    {
        _posts = posts ?? throw new ArgumentNullException(nameof(posts));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _outcomeJournal = outcomeJournal;
        _processMediaAsync = processMediaAsync ?? throw new ArgumentNullException(nameof(processMediaAsync));
        _positionChanged = positionChanged ?? throw new ArgumentNullException(nameof(positionChanged));
        _statusChanged = statusChanged ?? throw new ArgumentNullException(nameof(statusChanged));
    }

    public bool IsPaused => _isPaused;
    public bool IsStopped => _isStopped;
    public bool IsCompleted => _isCompleted;
    public int SavedCount => _savedCount;
    public int FailedCount => _failedCount;
    public Task Completion => _runTask;

    public Task StartAsync(int startPostIndex)
    {
        if (_runTask != Task.CompletedTask)
            throw new InvalidOperationException("The sequential session has already been started.");
        if (startPostIndex < 0 || startPostIndex > _posts.Count)
            throw new ArgumentOutOfRangeException(nameof(startPostIndex));

        _postIndex = startPostIndex;
        _mediaIndex = 0;
        _runTask = RunAsync(_cancellation.Token);
        return _runTask;
    }

    public void Pause()
    {
        lock (_pauseSync)
        {
            if (_isPaused || _isStopped || _isCompleted) return;
            _isPaused = true;
            _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        lock (_pauseSync)
        {
            if (!_isPaused || _isStopped || _isCompleted) return;
            _isPaused = false;
            _resumeSignal.TrySetResult();
        }
    }

    public void Stop()
    {
        if (_isStopped || _isCompleted) return;
        _isStopped = true;
        _cancellation.Cancel();
        lock (_pauseSync)
        {
            _isPaused = false;
            _resumeSignal.TrySetResult();
        }
    }

    public async Task StopAsync()
    {
        Stop();
        try
        {
            await _runTask;
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
        {
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (_postIndex < _posts.Count)
            {
                await WaitUntilResumedAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                var post = _posts[_postIndex];
                _positionChanged(_postIndex, _mediaIndex, 0);

                int mediaCount;
                try
                {
                    var provider = _providers.GetRequired(post.SourceId);
                    mediaCount = Math.Max(1,
                        await provider.GetViewerMediaCountOrSingleAsync(post, cancellationToken) ?? 1);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _failedCount++;
                    _statusChanged($"Could not enumerate {post.SourceId} #{post.Id}: {ex.Message}");
                    await RecordOutcomeAsync(post, 0, null, GalleryDownloadOutcomeStatus.Failed, ex.Message);
                    AdvanceToNextPost();
                    continue;
                }

                _positionChanged(_postIndex, _mediaIndex, mediaCount);
                for (var mediaIndex = _mediaIndex; mediaIndex < mediaCount; mediaIndex++)
                {
                    await WaitUntilResumedAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();

                    _mediaIndex = mediaIndex;
                    _positionChanged(_postIndex, mediaIndex, mediaCount);

                    GalleryViewerSequentialMediaResult result;
                    try
                    {
                        result = await _processMediaAsync(post, _postIndex, mediaIndex, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        result = GalleryViewerSequentialMediaResult.Failed(ex.Message);
                    }

                    if (result.Succeeded)
                    {
                        _savedCount++;
                        var status = result.IsSample
                            ? GalleryDownloadOutcomeStatus.Reduced
                            : GalleryDownloadOutcomeStatus.Success;
                        await RecordOutcomeAsync(post, mediaIndex, result.SavedPath, status, null);
                    }
                    else
                    {
                        _failedCount++;
                        var error = result.Error ?? "Media could not be loaded or verified.";
                        await RecordOutcomeAsync(post, mediaIndex, null, GalleryDownloadOutcomeStatus.Failed, error);
                    }

                    _mediaIndex = mediaIndex + 1;
                }

                AdvanceToNextPost();
            }

            _isCompleted = !_isStopped && _postIndex >= _posts.Count;
            if (_isCompleted)
                _statusChanged($"Sequential loading finished · {_savedCount} saved · {_failedCount} failed");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stop is a normal terminal state for this workflow.
        }
    }

    private async Task WaitUntilResumedAsync(CancellationToken cancellationToken)
    {
        Task waitTask;
        lock (_pauseSync)
            waitTask = _isPaused ? _resumeSignal.Task : Task.CompletedTask;
        await waitTask.WaitAsync(cancellationToken);
    }

    private void AdvanceToNextPost()
    {
        _postIndex++;
        _mediaIndex = 0;
        if (_postIndex < _posts.Count)
            _positionChanged(_postIndex, 0, 0);
    }

    private async Task RecordOutcomeAsync(
        GalleryPost post, int mediaIndex, string? path,
        GalleryDownloadOutcomeStatus status, string? error)
    {
        if (_outcomeJournal is null) return;
        try
        {
            // Preserve completed-item outcomes even if Stop is requested immediately afterwards.
            await _outcomeJournal.RecordAsync(post.SourceId, post.Id, mediaIndex,
                status, path, error, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _statusChanged($"Outcome journal warning: {ex.Message}");
        }
    }

    private static TaskCompletionSource CompletedSignal()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.SetResult();
        return signal;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cancellation.Dispose();
    }
}

internal readonly record struct GalleryViewerSequentialMediaResult(
    bool Succeeded, string? SavedPath, bool IsSample, string? Error)
{
    public static GalleryViewerSequentialMediaResult Success(string? savedPath, bool isSample) =>
        new(true, savedPath, isSample, null);

    public static GalleryViewerSequentialMediaResult Failed(string error) =>
        new(false, null, false, error);
}
