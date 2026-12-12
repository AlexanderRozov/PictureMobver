using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Net;
using System.Threading.Channels;

namespace PictureMobver.Application.Gallery.Download;

public enum DownloadAllItemState
{
    None,
    Active,
    Done,
    ReducedQuality,
    Failed
}

public sealed record DownloadAllOptions(
    string Destination,
    int LaneCount,
    int PageLimit,
    int ImageLimit,
    int ChannelCapacity,
    IReadOnlyCollection<string> SourceIds,
    IReadOnlyCollection<string> ExistingTargetStems,
    DownloadExtensionPolicy ExtensionPolicy);

public sealed record DownloadAllProgress(
    int Page,
    int Total,
    int Completed,
    int Downloaded,
    int Skipped,
    int Reduced,
    int Failed,
    int AllowedLanes,
    int LaneCount,
    string? Message);

public sealed record DownloadAllLaneProgress(
    int Lane,
    string Title,
    double Progress,
    bool IsIndeterminate,
    bool IsIdle);

public sealed record DownloadAllItemProgress(
    GalleryPost Post,
    int Page,
    int Lane,
    DownloadAllItemState State,
    string? FilePath,
    string? Message);

/// <summary>
/// Coordinates a discovery-driven, bounded Download All session. The coordinator owns
/// scheduling, per-source limits, extension/duplicate policy, retries and outcome recording.
/// UI-specific preview and local-index updates are emitted as immutable events.
/// </summary>
public sealed class DownloadAllCoordinator
{
    private readonly GallerySourceProviderRegistry _providers;
    private readonly GalleryPostDownloadService _downloader;
    private readonly IGalleryDownloadOutcomeRecorder _outcomes;
    private readonly IDownloadAllFailureLog _failureLog;

    public DownloadAllCoordinator(
        GallerySourceProviderRegistry providers,
        GalleryPostDownloadService downloader,
        IGalleryDownloadOutcomeRecorder outcomes,
        IDownloadAllFailureLog failureLog)
    {
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _outcomes = outcomes ?? throw new ArgumentNullException(nameof(outcomes));
        _failureLog = failureLog ?? throw new ArgumentNullException(nameof(failureLog));
    }

    /// <summary>
    /// Returns the highest concurrency supported by the selected providers.
    /// Each provider still applies its own lower limit through a per-source gate.
    /// </summary>
    public int GetMaxLaneCount(IEnumerable<string> sourceIds)
    {
        ArgumentNullException.ThrowIfNull(sourceIds);
        return sourceIds.ToArray().Length;
    }

    public DownloadAllRun Start(DownloadAllOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Destination))
            throw new ArgumentException("A download destination is required.", nameof(options));
        if (options.LaneCount is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(options.LaneCount));
        if (options.ChannelCapacity < 1)
            throw new ArgumentOutOfRangeException(nameof(options.ChannelCapacity));

        return new DownloadAllRun(_providers, _downloader, _outcomes, _failureLog, options);
    }
}

/// <summary>One live Download All run. Discovery feeds EnqueueAsync until CompleteDiscovery is called.</summary>
public sealed class DownloadAllRun : IAsyncDisposable
{
    private readonly GallerySourceProviderRegistry _providers;
    private readonly GalleryPostDownloadService _downloader;
    private readonly IGalleryDownloadOutcomeRecorder _outcomes;
    private readonly IDownloadAllFailureLog _failureLog;
    private readonly DownloadAllOptions _options;
    private readonly Channel<WorkItem> _channel;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Dictionary<string, SemaphoreSlim> _sourceGates;
    private readonly HashSet<string> _existingTargets;
    private readonly HashSet<string> _scheduledTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _targetsSync = new();
    private readonly Task[] _workers;
    private int _total;
    private int _downloaded;
    private int _skipped;
    private int _reduced;
    private int _failed;
    private int _allowedLanes;
    private long _lastBackOffTick;
    private int _discoveryFailed;
    private int _disposed;

    internal DownloadAllRun(
        GallerySourceProviderRegistry providers,
        GalleryPostDownloadService downloader,
        IGalleryDownloadOutcomeRecorder outcomes,
        IDownloadAllFailureLog failureLog,
        DownloadAllOptions options)
    {
        _providers = providers;
        _downloader = downloader;
        _outcomes = outcomes;
        _failureLog = failureLog;
        _options = options;
        _existingTargets = new HashSet<string>(options.ExistingTargetStems, StringComparer.OrdinalIgnoreCase);
        _allowedLanes = options.LaneCount;
        _channel = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(options.ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = false,
            SingleReader = false
        });

        var sourceIds = options.SourceIds
            .Concat(options.ExistingTargetStems.Select(GetSourceIdFromStem).Where(x => x.Length > 0))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sourceIds.Length == 0)
            sourceIds = ["danbooru"];
        _sourceGates = sourceIds.ToDictionary(
            id => id,
            id => new SemaphoreSlim(SourceLaneLimit(id)),
            StringComparer.OrdinalIgnoreCase);

        _workers = Enumerable.Range(1, options.LaneCount)
            .Select(lane => RunWorkerAsync(lane, _cancellation.Token))
            .ToArray();
        Completion = Task.WhenAll(_workers);
    }

    public event Action<DownloadAllProgress>? ProgressChanged;
    public event Action<DownloadAllLaneProgress>? LaneChanged;
    public event Action<DownloadAllItemProgress>? ItemChanged;

    public Task Completion { get; }
    public int Total => Volatile.Read(ref _total);
    public DownloadAllProgress CurrentProgress => CreateProgress(0, null);
    public bool IsDiscoveryFailed => Volatile.Read(ref _discoveryFailed) != 0;
    public bool IsCancellationRequested => _cancellation.IsCancellationRequested;

    public async ValueTask<bool> EnqueueAsync(
        GalleryPost post,
        int page,
        string? localFilePath,
        bool localFileExists,
        bool localFileIsSample,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        if (_options.PageLimit > 0 && page > _options.PageLimit)
            return false;
        if (!TryReserveItem())
            return false;

        if (!_options.ExtensionPolicy.IsAllowed(post))
        {
            Interlocked.Increment(ref _skipped);
            ItemChanged?.Invoke(new DownloadAllItemProgress(
                post, page, 0, DownloadAllItemState.Done, localFilePath,
                $"Ignored by extension filter ({post.FileExtension})"));
            Publish(page, "Skipped by extension filter");
            return true;
        }

        var postStem = $"{post.SourceId}_{post.Id}";
        var targetStem = postStem + (post.IsSample ? GalleryFileNaming.SampleSuffix : string.Empty);
        lock (_targetsSync)
        {
            var targetAlreadyListed = _existingTargets.Contains(postStem) ||
                _existingTargets.Contains(postStem + GalleryFileNaming.SampleSuffix);
            if (targetAlreadyListed && localFileExists && !string.IsNullOrWhiteSpace(localFilePath))
            {
                if (localFileIsSample)
                    Interlocked.Increment(ref _reduced);
                else
                    Interlocked.Increment(ref _skipped);

                ItemChanged?.Invoke(new DownloadAllItemProgress(
                    post, page, 0,
                    localFileIsSample ? DownloadAllItemState.ReducedQuality : DownloadAllItemState.Done,
                    localFilePath,
                    localFileIsSample
                        ? "Local sample file · original is not present"
                        : "Already downloaded · using local file"));
                Publish(page, "Already present locally");
                return true;
            }

            if (targetAlreadyListed)
            {
                _existingTargets.Remove(postStem);
                _existingTargets.Remove(postStem + GalleryFileNaming.SampleSuffix);
                ItemChanged?.Invoke(new DownloadAllItemProgress(
                    post, page, 0, DownloadAllItemState.None, null, "Stale local file entry removed"));
            }

            if (!_scheduledTargets.Add(targetStem))
            {
                Interlocked.Increment(ref _skipped);
                ItemChanged?.Invoke(new DownloadAllItemProgress(
                    post, page, 0, DownloadAllItemState.Done, localFilePath, "Duplicate post"));
                Publish(page, "Duplicate post skipped");
                return true;
            }
        }

        try
        {
            await _channel.Writer.WriteAsync(new WorkItem(post, page), cancellationToken);
            Publish(page, "Queued for download");
            return true;
        }
        catch
        {
            Interlocked.Decrement(ref _total);
            throw;
        }
    }

    public void CompleteDiscovery(bool failed = false)
    {
        if (failed)
            Interlocked.Exchange(ref _discoveryFailed, 1);
        _channel.Writer.TryComplete();
    }

    public void Cancel()
    {
        _cancellation.Cancel();
        _channel.Writer.TryComplete();
    }

    public bool RemoveExistingTarget(string stem)
    {
        lock (_targetsSync)
            return _existingTargets.Remove(stem);
    }



    private bool TryReserveItem()
    {
        while (true)
        {
            var current = Volatile.Read(ref _total);
            if (_options.ImageLimit > 0 && current >= _options.ImageLimit)
                return false;
            if (Interlocked.CompareExchange(ref _total, current + 1, current) == current)
                return true;
        }
    }

    private async Task RunWorkerAsync(int lane, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var work in _channel.Reader.ReadAllAsync(cancellationToken))
            {
                if (lane > Volatile.Read(ref _allowedLanes))
                {
                    // Retire this worker without losing the item it just dequeued.
                    await _channel.Writer.WriteAsync(work, cancellationToken);
                    PublishLane(lane, "slowed down: the site asked to back off", 0, false, true);
                    return;
                }

                if (!_sourceGates.TryGetValue(work.Post.SourceId, out var gate))
                    throw new InvalidOperationException(
                        $"No download gate was configured for source '{work.Post.SourceId}'.");

                await gate.WaitAsync(cancellationToken);
                try
                {
                    await DownloadItemAsync(lane, work, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    Interlocked.Increment(ref _failed);
                    ItemChanged?.Invoke(new DownloadAllItemProgress(
                        work.Post, work.Page, lane, DownloadAllItemState.Failed, null, exception.Message));
                    await RecordOutcomeSafelyAsync(
                        work.Post, null, GalleryOutcomeStatus.Failed, exception.Message);
                    Publish(work.Page, $"Worker {lane} failed: {exception.Message}");
                }
                finally
                {
                    gate.Release();
                }
            }
            PublishLane(lane, "done", 0, false, true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            PublishLane(lane, "paused", 0, false, true);
        }
    }

    private async Task DownloadItemAsync(int lane, WorkItem work, CancellationToken cancellationToken)
    {
        var post = work.Post;
        var label = $"{lane} · {post.SourceId} #{post.Id}";
        ItemChanged?.Invoke(new DownloadAllItemProgress(post, work.Page, lane,
            DownloadAllItemState.Active, null, null));
        PublishLane(lane, label, 0, true, false);

        var attempts = new InlineProgress<PostDownloadAttempt>(attempt =>
            PublishLane(lane,
                attempt.Attempt == 1 ? label :
                    $"{label} · attempt {attempt.Attempt}/{attempt.MaxAttempts} · {attempt.PreviousError}",
                0, true, false));
        var transfer = new InlineProgress<GalleryDownloadProgress>(value =>
        {
            var total = value.TotalBytes.GetValueOrDefault();
            var progress = total > 0 ? Math.Clamp(value.BytesReceived * 100d / total, 0d, 100d) : 0d;
            var title = total > 0
                ? $"{label} · {FormatBytes(value.BytesReceived)} / {FormatBytes(total)} · {FormatRate(value.BytesPerSecond)}"
                : $"{label} · {FormatBytes(value.BytesReceived)} · {FormatRate(value.BytesPerSecond)}";
            PublishLane(lane, title, progress, total <= 0, false);
        });

        PostDownloadResult result;
        try
        {
            var provider = _providers.GetRequired(post.SourceId);
            result = await Task.Run(
                () => _downloader.DownloadAsync(provider, post, _options.Destination,
                    attempts, cancellationToken, transfer), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ItemChanged?.Invoke(new DownloadAllItemProgress(
                post, work.Page, lane, DownloadAllItemState.None, null, "Paused"));
            throw;
        }
        catch (Exception exception)
        {
            result = new PostDownloadResult(false, null, 0, exception.Message);
        }

        if (!result.Succeeded)
        {
            Interlocked.Increment(ref _failed);
            ItemChanged?.Invoke(new DownloadAllItemProgress(
                post, work.Page, lane, DownloadAllItemState.Failed, null, result.Error));
            await RecordOutcomeSafelyAsync(post, null, GalleryOutcomeStatus.Failed, result.Error);
            await _failureLog.AppendAsync(_options.Destination, work.Page, post, result.Error, CancellationToken.None);
            if (IsThrottlingError(result.Error))
                BackOffLanes();
        }
        else if (result.IsReducedQuality)
        {
            Interlocked.Increment(ref _reduced);
            const string note = "the original is unavailable (404); a smaller sample was saved instead";
            ItemChanged?.Invoke(new DownloadAllItemProgress(
                post, work.Page, lane, DownloadAllItemState.ReducedQuality, result.FilePath,
                "Reduced-size sample saved locally"));
            await RecordOutcomeSafelyAsync(post, result.FilePath, GalleryOutcomeStatus.Reduced, note);
            await _failureLog.AppendAsync(_options.Destination, work.Page, post, note, CancellationToken.None);
        }
        else
        {
            Interlocked.Increment(ref _downloaded);
            ItemChanged?.Invoke(new DownloadAllItemProgress(
                post, work.Page, lane, DownloadAllItemState.Done, result.FilePath,
                "Downloaded · local file ready"));
            await RecordOutcomeSafelyAsync(post, result.FilePath, GalleryOutcomeStatus.Success, null);
        }

        PublishLane(lane, label, 100, false, false);
        Publish(work.Page, "Download item completed");
    }

    private async Task RecordOutcomeSafelyAsync(
        GalleryPost post,
        string? path,
        GalleryOutcomeStatus status,
        string? error)
    {
        try
        {
            await _outcomes.RecordAsync(
                post.SourceId, post.Id, 0, status, path, error, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Publish(0, $"Outcome journal warning: {exception.Message}");
        }
    }

    private void BackOffLanes()
    {
        var now = Environment.TickCount64;
        var previous = Interlocked.Read(ref _lastBackOffTick);
        if (now - previous < 5000 ||
            Interlocked.CompareExchange(ref _lastBackOffTick, now, previous) != previous)
            return;
        var current = Volatile.Read(ref _allowedLanes);
        if (current > 1)
            Interlocked.CompareExchange(ref _allowedLanes, current - 1, current);
    }

    private void Publish(int page, string? message) =>
        ProgressChanged?.Invoke(CreateProgress(page, message));

    private DownloadAllProgress CreateProgress(int page, string? message)
    {
        var total = Volatile.Read(ref _total);
        var downloaded = Volatile.Read(ref _downloaded);
        var skipped = Volatile.Read(ref _skipped);
        var reduced = Volatile.Read(ref _reduced);
        var failed = Volatile.Read(ref _failed);
        return new DownloadAllProgress(
            page, total, downloaded + skipped + reduced + failed,
            downloaded, skipped, reduced, failed,
            Volatile.Read(ref _allowedLanes), _options.LaneCount, message);
    }

    private void PublishLane(int lane, string title, double progress, bool indeterminate, bool idle) =>
        LaneChanged?.Invoke(new DownloadAllLaneProgress(lane, title, progress, indeterminate, idle));

    private static int SourceLaneLimit(string sourceId) => sourceId.ToLowerInvariant() switch
    {
        "danbooru" => 4,
        "gelbooru" => 3,
        "yandere" => 3,
        "rule34" => 2,
        "e621" => 2,
        "e-hentai" => 1,
        _ => 2
    };

    private static bool IsThrottlingError(string? error) =>
        error is not null &&
        (error.Contains("429", StringComparison.Ordinal) ||
         error.Contains("503", StringComparison.Ordinal) ||
         error.Contains("Too Many Requests", StringComparison.OrdinalIgnoreCase));

    private static string GetSourceIdFromStem(string stem)
    {
        var separator = stem.IndexOf('_');
        return separator > 0 ? stem[..separator] : string.Empty;
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{bytes / 1024d / 1024d:N1} MB"
            : bytes >= 1024 ? $"{bytes / 1024d:N1} KB" : $"{bytes:N0} B";

    private static string FormatRate(double bytesPerSecond) =>
        $"{FormatBytes((long)Math.Max(0, bytesPerSecond))}/s";

    private readonly record struct WorkItem(GalleryPost Post, int Page);

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Cancel();
        try { await Completion; }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        _cancellation.Dispose();
        foreach (var gate in _sourceGates.Values)
            gate.Dispose();
    }
}
