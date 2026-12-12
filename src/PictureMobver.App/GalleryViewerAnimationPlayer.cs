using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PictureMobver.Application.Imaging;

namespace PictureMobver.App;

/// <summary>
/// Owns animated GIF/WebP playback state, timing and frame decoding.
/// The consumer owns and disposes bitmaps delivered through FrameReady.
/// </summary>
internal sealed class GalleryViewerAnimationPlayer : IDisposable
{
    private readonly GalleryViewerImagePresenter _imagePresenter;
    private readonly IAnimatedImageDecoder _decoder;
    private DispatcherTimer? _timer;
    private CancellationTokenSource? _playbackCancellation;
    private byte[]? _encodedBytes;
    private int _encodedLength;
    private int[] _frameDurations = [];
    private int _frameIndex;
    private int _repeatCount;
    private int _completedLoops;
    private bool _frameLoading;
    private bool _finished;
    private int _playbackGeneration;
    private bool _disposed;

    public event Action<Bitmap>? FrameReady;
    public event Action<string, bool>? StateChanged;
    public event Action<Exception>? PlaybackFailed;

    public string Format { get; private set; } = string.Empty;
    public int FrameCount => _frameDurations.Length;
    public bool CanPlay => _encodedBytes is not null && FrameCount > 1;

    public GalleryViewerAnimationPlayer(GalleryViewerImagePresenter imagePresenter, IAnimatedImageDecoder decoder)
    {
        _imagePresenter = imagePresenter ?? throw new ArgumentNullException(nameof(imagePresenter));
        _decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
    }

    public async Task<GalleryViewerAnimationLoadResult?> TryLoadAsync(
        string path,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Stop();
        var generation = _playbackGeneration;
        cancellationToken.ThrowIfCancellationRequested();

        AnimatedImageMetadata? metadata;
        await using (var metadataStream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            metadata = await Task.Run(() => _decoder.TryGetMetadata(metadataStream), cancellationToken);
        }

        EnsureGeneration(generation);
        cancellationToken.ThrowIfCancellationRequested();
        if (metadata is null ||
            !(metadata.Format.Equals("Gif", StringComparison.OrdinalIgnoreCase) ||
              metadata.Format.Equals("Webp", StringComparison.OrdinalIgnoreCase)))
            return null;

        var encodedBytes = await File.ReadAllBytesAsync(path, cancellationToken);
        EnsureGeneration(generation);
        cancellationToken.ThrowIfCancellationRequested();
        var playbackCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Bitmap? firstFrame = null;
        try
        {
            var firstFramePng = await Task.Run(
                () => _decoder.DecodeFrameToPng(encodedBytes, encodedBytes.Length, 0),
                playbackCancellation.Token);
            EnsureGeneration(generation);
            playbackCancellation.Token.ThrowIfCancellationRequested();
            firstFrame = await _imagePresenter.DecodePngAsync(
                firstFramePng, limitWidth: true, playbackCancellation.Token);
            EnsureGeneration(generation);
            playbackCancellation.Token.ThrowIfCancellationRequested();

            _playbackCancellation = playbackCancellation;
            _encodedBytes = encodedBytes;
            _encodedLength = encodedBytes.Length;
            _frameDurations = metadata.Frames.Select(frame => frame.DurationMilliseconds).ToArray();
            _repeatCount = metadata.RepetitionCount;
            _frameIndex = 0;
            _completedLoops = 0;
            _frameLoading = false;
            _finished = false;
            Format = metadata.Format;
            StateChanged?.Invoke("Play animation", CanPlay);
            var result = new GalleryViewerAnimationLoadResult(firstFrame, Format, FrameCount);
            firstFrame = null;
            return result;
        }
        catch
        {
            firstFrame?.Dispose();
            playbackCancellation.Dispose();
            throw;
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanPlay || _finished || _timer?.IsEnabled == true)
            return;

        _timer ??= new DispatcherTimer();
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(_frameDurations[_frameIndex]);
        _timer.Tick -= OnTimerTick;
        _timer.Tick += OnTimerTick;
        _timer.Start();
        StateChanged?.Invoke("Pause animation", true);
    }

    public void Pause()
    {
        _timer?.Stop();
        if (CanPlay)
            StateChanged?.Invoke("Play animation", true);
    }

    public async Task ToggleAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_timer?.IsEnabled == true)
        {
            Pause();
            return;
        }

        if (!CanPlay)
            return;

        if (_finished)
        {
            _finished = false;
            _completedLoops = 0;
            var generation = _playbackGeneration;
            await DisplayFrameAsync(0, generation);
            if (generation != _playbackGeneration)
                return;
        }

        Start();
    }

    public void Stop()
    {
        _playbackGeneration++;
        _timer?.Stop();
        if (_timer is not null)
        {
            _timer.Tick -= OnTimerTick;
            _timer = null;
        }

        _playbackCancellation?.Cancel();
        _playbackCancellation?.Dispose();
        _playbackCancellation = null;
        _encodedBytes = null;
        _encodedLength = 0;
        _frameDurations = [];
        _frameIndex = 0;
        _frameLoading = false;
        _repeatCount = 0;
        _completedLoops = 0;
        _finished = false;
        Format = string.Empty;
        StateChanged?.Invoke("Play animation", false);
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        if (_frameLoading || _encodedBytes is null)
            return;

        var nextFrame = _frameIndex + 1;
        if (nextFrame >= _frameDurations.Length)
        {
            if (_repeatCount >= 0 && _completedLoops >= _repeatCount)
            {
                _timer?.Stop();
                _finished = true;
                StateChanged?.Invoke("Replay animation", true);
                return;
            }

            _completedLoops++;
            nextFrame = 0;
        }

        _frameLoading = true;
        var generation = _playbackGeneration;
        try
        {
            await DisplayFrameAsync(nextFrame, generation);
        }
        catch (OperationCanceledException)
        {
            // Playback was stopped or replaced while a frame was decoding.
        }
        catch (Exception ex)
        {
            if (generation != _playbackGeneration)
                return;

            _timer?.Stop();
            StateChanged?.Invoke("Play animation", CanPlay);
            PlaybackFailed?.Invoke(ex);
        }
        finally
        {
            if (generation == _playbackGeneration)
                _frameLoading = false;
        }
    }

    private async Task DisplayFrameAsync(int frameIndex, int generation)
    {
        var encodedBytes = _encodedBytes;
        var cancellation = _playbackCancellation;
        if (encodedBytes is null || cancellation is null)
            return;

        var token = cancellation.Token;
        var pngBytes = await Task.Run(
            () => _decoder.DecodeFrameToPng(encodedBytes, _encodedLength, frameIndex), token);
        EnsureGeneration(generation);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(encodedBytes, _encodedBytes))
            return;

        var frameBitmap = await _imagePresenter.DecodePngAsync(pngBytes, limitWidth: false, token);
        if (generation != _playbackGeneration ||
            token.IsCancellationRequested ||
            !ReferenceEquals(encodedBytes, _encodedBytes))
        {
            frameBitmap.Dispose();
            token.ThrowIfCancellationRequested();
            return;
        }

        _frameIndex = frameIndex;
        var frameReady = FrameReady;
        if (frameReady is null)
            frameBitmap.Dispose();
        else
            frameReady.Invoke(frameBitmap);

        if (generation == _playbackGeneration && _timer is not null &&
            frameIndex < _frameDurations.Length)
            _timer.Interval = TimeSpan.FromMilliseconds(_frameDurations[frameIndex]);
    }

    private void EnsureGeneration(int generation)
    {
        if (generation != _playbackGeneration)
            throw new OperationCanceledException("Animation playback was replaced or stopped.");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Stop();
        _disposed = true;
    }
}

internal sealed record GalleryViewerAnimationLoadResult(Bitmap FirstFrame, string Format, int FrameCount);
