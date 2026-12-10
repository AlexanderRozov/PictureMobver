using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>
/// Owns sequential gallery traversal, pause/stop state and per-media outcome recording.
/// The host supplies only the media-processing operation; this class has no UI dependency.
/// </summary>
public sealed class GallerySequentialSession : IAsyncDisposable
{
    private readonly IReadOnlyList<GalleryPost> _posts;
    private readonly GallerySourceProviderRegistry _providers;
    private readonly IGalleryDownloadOutcomeRecorder? _outcomeRecorder;
    private readonly Func<GalleryPost, int, int, CancellationToken, Task<GallerySequentialMediaResult>> _processMediaAsync;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _pauseSync = new();
    private TaskCompletionSource _resumeSignal = CompletedSignal();
    private Task _runTask = Task.CompletedTask;
    private bool _hasStarted;
    private bool _isPaused;
    private bool _isStopped;
    private bool _isCompleted;
    private int _postIndex;
    private int _mediaIndex;
    private int _savedCount;
    private int _failedCount;

    public GallerySequentialSession(
        IReadOnlyList<GalleryPost> posts,
        GallerySourceProviderRegistry providers,
        IGalleryDownloadOutcomeRecorder? outcomeRecorder,
        Func<GalleryPost, int, int, CancellationToken, Task<GallerySequentialMediaResult>> processMediaAsync)
    {
        _posts = posts ?? throw new ArgumentNullException(nameof(posts));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _outcomeRecorder = outcomeRecorder;
        _processMediaAsync = processMediaAsync ?? throw new ArgumentNullException(nameof(processMediaAsync));
    }

    public event Action<GallerySequentialProgress>? ProgressChanged;

    public bool IsPaused => _isPaused;
    public bool IsStopped => _isStopped;
    public bool IsCompleted => _isCompleted;
    public int SavedCount => _savedCount;
    public int FailedCount => _failedCount;
    public Task Completion => _runTask;

    public Task StartAsync(int startPostIndex)
    {
        if (_hasStarted || _isStopped)
            throw new InvalidOperationException("The sequential session cannot be started more than once.");
        if (startPostIndex < 0 || startPostIndex > _posts.Count)
            throw new ArgumentOutOfRangeException(nameof(startPostIndex));

        _hasStarted = true;
        _postIndex = startPostIndex;
        _mediaIndex = 0;
        Publish("Sequential loading started");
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
        Publish("Sequential loading paused");
    }

    public void Resume()
    {
        lock (_pauseSync)
        {
            if (!_isPaused || _isStopped || _isCompleted) return;
            _isPaused = false;
            _resumeSignal.TrySetResult();
        }
        Publish("Sequential loading resumed");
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
        Publish($"Sequential loading stopped · {_savedCount} saved · {_failedCount} failed");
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
                int mediaCount;
                try
                {
                    var provider = _providers.GetRequired(post.SourceId);
                    mediaCount = Math.Max(1,
                        await provider.GetViewerMediaCountAsync(post, cancellationToken) ?? 1);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _failedCount++;
                    Publish($"Could not enumerate {post.SourceId} #{post.Id}: {exception.Message}");
                    await RecordOutcomeAsync(post, 0, null, GalleryOutcomeStatus.Failed, exception.Message);
                    AdvanceToNextPost();
                    continue;
                }

                for (var mediaIndex = _mediaIndex; mediaIndex < mediaCount; mediaIndex++)
                {
                    await WaitUntilResumedAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    _mediaIndex = mediaIndex;

                    GallerySequentialMediaResult result;
                    try
                    {
                        result = await _processMediaAsync(post, _postIndex, mediaIndex, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        result = GallerySequentialMediaResult.Failed(exception.Message);
                    }

                    if (result.Succeeded)
                    {
                        _savedCount++;
                        var status = result.IsSample
                            ? GalleryOutcomeStatus.Reduced
                            : GalleryOutcomeStatus.Success;
                        await RecordOutcomeAsync(post, mediaIndex, result.SavedPath, status, null);
                    }
                    else
                    {
                        _failedCount++;
                        var error = result.Error ?? "Media could not be loaded or verified.";
                        await RecordOutcomeAsync(post, mediaIndex, null, GalleryOutcomeStatus.Failed, error);
                    }

                    _mediaIndex = mediaIndex + 1;
                    Publish($"Sequential loading · {_savedCount} saved · {_failedCount} failed");
                }

                await WaitUntilResumedAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                AdvanceToNextPost();
            }

            _isCompleted = !_isStopped && _postIndex >= _posts.Count;
            if (_isCompleted)
                Publish($"Sequential loading finished · {_savedCount} saved · {_failedCount} failed");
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
    }

    private async Task RecordOutcomeAsync(
        GalleryPost post,
        int mediaIndex,
        string? path,
        GalleryOutcomeStatus status,
        string? error)
    {
        if (_outcomeRecorder is null) return;
        try
        {
            // Preserve completed-item outcomes even if Stop is requested immediately afterwards.
            await _outcomeRecorder.RecordAsync(
                post.SourceId, post.Id, mediaIndex, status, path, error, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Publish($"Outcome journal warning: {exception.Message}");
        }
    }

    private void Publish(string? message) =>
        ProgressChanged?.Invoke(new GallerySequentialProgress(
            _isPaused, _isStopped, _isCompleted, _savedCount, _failedCount, message));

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
