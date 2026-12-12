using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.Logging;
using PictureMobver.App.Features.Gallery;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Imaging;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Gallery;

/// <summary>Full-size gallery viewer opened by double-clicking a result tile.</summary>
public sealed class GalleryImageViewerWindow : Window
{
    private readonly GallerySourceProviderRegistry _providers;
    private readonly IReadOnlyList<GalleryPost> _posts;
    private readonly IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> _localFiles;
    private readonly Image _image;
    private readonly TextBlock _title;
    private readonly TextBlock _status;
    private readonly TextBlock _zoomLabel;
    private readonly Slider _zoomSlider;
    private readonly Button _previousButton;
    private readonly Button _nextButton;
    private readonly Button _animationButton;
    private Bitmap? _bitmap;
    private CancellationTokenSource? _loadCancellation;
    private Task<GalleryViewerLoadResult> _activeLoadTask = Task.FromResult(GalleryViewerLoadResult.Failed);
    private Task _activeSaveTask = Task.CompletedTask;
    private bool _isSaving;
    private bool _isClosing;
    private readonly GalleryViewerState _viewerState;
    private readonly GalleryViewerController _viewerController;
    private double _fitScale = 1;
    private readonly string? _destinationDirectory;
    private LoadedMedia? _loadedMedia;
    private bool _loadedMediaIsCached;
    private readonly IMediaFileStore _mediaFileStore;
    private readonly GalleryViewerMediaSession _mediaSession;
    private readonly GallerySequentialMediaProcessor _sequentialMediaProcessor = new();
    private readonly GalleryViewerImagePresenter _imagePresenter;
    private readonly GalleryViewerAnimationPlayer _animationPlayer;
    private readonly IImageConverter _imageConverter;
    private readonly ILogger<GalleryImageViewerWindow> _logger;
    private string? _lastSavedPath;
    private bool _preserveOriginalOnly;
    private readonly GallerySequentialSession? _sequentialSession;
    private readonly ComboBox _saveFormatSelector;
    private readonly Button _saveToFolderButton;
    private readonly Button _saveAsButton;
    private readonly Button _sequentialPauseButton;
    private bool _sequentialMode;
    private bool _isSequentialStopping;
    private bool _lastSaveSucceeded;

    public GalleryImageViewerWindow(
        GallerySourceProviderRegistry providers,
        IReadOnlyList<GalleryPost> posts,
        int selectedIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile>? localFiles = null,
        string? destinationDirectory = null,
        bool sequentialMode = false,
        string sequentialFormat = "Original",
        IMediaFileStore? mediaFileStore = null,
        IViewerMediaCache? viewerMediaCache = null,
        ILogger<GalleryImageViewerWindow>? logger = null,
        IGalleryDownloadOutcomeRecorder? outcomeRecorder = null,
        IImageConverter? imageConverter = null,
        IAnimatedImageDecoder? animationDecoder = null,
        IImageFilePreviewDecoder? imageFilePreviewDecoder = null)
    {
        _providers = providers;
        _mediaFileStore = mediaFileStore ?? throw new ArgumentNullException(nameof(mediaFileStore));
        var mediaCache = viewerMediaCache ?? throw new ArgumentNullException(nameof(viewerMediaCache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _mediaSession = new GalleryViewerMediaSession(_providers, _mediaFileStore, mediaCache, _logger);
        _imagePresenter = new GalleryViewerImagePresenter(
            imageFilePreviewDecoder ?? throw new ArgumentNullException(nameof(imageFilePreviewDecoder)));
        _animationPlayer = new GalleryViewerAnimationPlayer(_imagePresenter,
            animationDecoder ?? throw new ArgumentNullException(nameof(animationDecoder)));
        _animationPlayer.FrameReady += OnAnimationFrameReady;
        _animationPlayer.StateChanged += OnAnimationStateChanged;
        _animationPlayer.PlaybackFailed += ex => SetStatus($"Animation playback stopped: {ex.Message}");
        _imageConverter = imageConverter ?? throw new ArgumentNullException(nameof(imageConverter));
        _posts = posts;
        _viewerState = new GalleryViewerState();
        _viewerController = new GalleryViewerController(posts, selectedIndex, _viewerState, LoadMediaForControllerAsync, PrefetchNextMedia);
        _localFiles = localFiles ?? new Dictionary<(string SourceId, long Id), LocalGalleryFile>();
        _destinationDirectory = destinationDirectory;
        _sequentialMode = sequentialMode;
        if (sequentialMode)
        {
            _sequentialSession = new GallerySequentialSession(
                posts, providers, outcomeRecorder, ProcessSequentialMediaAsync);
            _sequentialSession.ProgressChanged += progress =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_isClosing) return;
                    if (!string.IsNullOrWhiteSpace(progress.Message))
                        SetStatus(progress.Message);
                    _sequentialPauseButton.Content = progress.IsPaused
                        ? "Resume sequential"
                        : "Pause sequential";
                });
        }

        Title = "PictureMobver · Full-size viewer";
        Width = 1200;
        Height = 850;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#15171B"));
        Foreground = new SolidColorBrush(Color.Parse("#E8EAF0"));

        _image = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _title = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        _status = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AAB0BC")), VerticalAlignment = VerticalAlignment.Center };
        _viewerState.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(GalleryViewerState.Status)) _status.Text = _viewerState.Status;
            if (args.PropertyName is nameof(GalleryViewerState.IsLoading) or nameof(GalleryViewerState.CanGoNext) or nameof(GalleryViewerState.CanGoPrevious))
                UpdateNavigationButtons();
        };
        _zoomLabel = new TextBlock { Text = "100%", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AAB0BC")), VerticalAlignment = VerticalAlignment.Center };
        _zoomSlider = new Slider { Minimum = 10, Maximum = 300, Value = 100, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        _zoomSlider.ValueChanged += (_, _) => ApplyZoom();

        _previousButton = new Button { Content = "← Previous", MinWidth = 100, MinHeight = 36 };
        _nextButton = new Button { Content = "Next →", MinWidth = 100, MinHeight = 36 };
        _saveToFolderButton = new Button { Content = "Save to folder", MinWidth = 120, MinHeight = 36 };
        _saveAsButton = new Button { Content = "Save as…", MinWidth = 100, MinHeight = 36 };

        _saveFormatSelector = new ComboBox
        {
            Width = 105,
            MinHeight = 36,
            ItemsSource = new[] { "Original", "PNG", "JPEG", "WebP" },
            SelectedIndex = 0,
            SelectedItem = sequentialFormat
        };

        _sequentialPauseButton = new Button { Content = "Pause sequential", MinWidth = 120, MinHeight = 36, IsVisible = sequentialMode };
        _saveToFolderButton.IsEnabled = false;
        _saveAsButton.IsEnabled = false;
        _saveFormatSelector.IsEnabled = false;
        _sequentialPauseButton.Click += (_, _) =>
        {
            if (_sequentialSession is null) return;
            if (_sequentialSession.IsPaused)
            {
                _sequentialSession.Resume();
                _sequentialPauseButton.Content = "Pause sequential";
            }
            else
            {
                _sequentialSession.Pause();
                _sequentialPauseButton.Content = "Resume sequential";
            }
        };
        Closed += (_, _) =>
        {
            if (_sequentialMode) _sequentialModeStop();
        };
        _animationButton = new Button { Content = "Play animation", MinWidth = 120, MinHeight = 36, IsEnabled = false };
        var closeButton = new Button { Content = "Close", MinWidth = 90, MinHeight = 36 };
        _previousButton.Click += async (_, _) => await _viewerController.NavigatePreviousAsync();
        _nextButton.Click += async (_, _) => await _viewerController.NavigateNextAsync();
        _saveToFolderButton.Click += async (_, _) => await SaveCurrentAsync(useDestination: true);
        _saveAsButton.Click += async (_, _) => await SaveCurrentAsync(useDestination: false);
        _animationButton.Click += async (_, _) => await ToggleAnimationAsync();
        closeButton.Click += (_, _) => Close();

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(14, 10) };
        header.Children.Add(_title);
        Grid.SetColumn(_status, 1);
        header.Children.Add(_status);

        var imageHost = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#0D0F12")),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(14, 0),
            Padding = new Thickness(8),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = _image
            }
        };

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 10, Margin = new Thickness(14, 10) };
        footer.Children.Add(_previousButton);
        footer.Children.Add(_nextButton);
        footer.Children.Add(_saveToFolderButton);
        footer.Children.Add(_saveAsButton);
        footer.Children.Add(_saveFormatSelector);
        footer.Children.Add(_sequentialPauseButton);
        footer.Children.Add(_animationButton);
        footer.Children.Add(new TextBlock { Text = "Zoom", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.Parse("#AAB0BC")) });
        footer.Children.Add(_zoomSlider);
        footer.Children.Add(_zoomLabel);
        footer.Children.Add(closeButton);

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        layout.Children.Add(header);
        Grid.SetRow(imageHost, 1);
        layout.Children.Add(imageHost);
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
        Content = layout;

        Opened += async (_, _) =>
        {
            if (_sequentialSession is not null)
            {
                await _sequentialSession.StartAsync(_viewerController.PostIndex);
                if (_sequentialSession.IsCompleted)
                {
                    _sequentialMode = false;
                    SynchronizeManualPositionFromLoadedMedia();
                    _sequentialPauseButton.IsEnabled = false;
                    _saveToFolderButton.IsEnabled = _loadedMedia is not null;
                    _saveAsButton.IsEnabled = _loadedMedia is not null;
                    UpdateNavigationButtons();
                }
            }
            else
            {
                await _viewerController.LoadCurrentAsync();
            }
        };
        KeyDown += async (_, e) =>
        {
            if (!_sequentialMode && !_isSaving && e.Key == Key.Left)
            {
                e.Handled = true;
                await _viewerController.NavigatePreviousAsync();
            }
            else if (!_sequentialMode && !_isSaving && e.Key == Key.Right)
            {
                e.Handled = true;
                await _viewerController.NavigateNextAsync();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (!_sequentialMode && !_isSaving && e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                await SaveCurrentAsync(useDestination: false);
            }
        };
        Closed += async (_, _) =>
        {
            _isClosing = true;

            await TryShutdownStepAsync(() =>
            {
                _animationPlayer.FrameReady -= OnAnimationFrameReady;
                _animationPlayer.StateChanged -= OnAnimationStateChanged;
                return Task.CompletedTask;
            }, "detach animation handlers");

            await TryShutdownStepAsync(() =>
            {
                _sequentialSession?.Stop();
                return Task.CompletedTask;
            }, "stop sequential session");

            await TryShutdownStepAsync(() =>
            {
                StopAnimation();
                return Task.CompletedTask;
            }, "stop animation playback");

            await TryShutdownStepAsync(() =>
            {
                _loadCancellation?.Cancel();
                return Task.CompletedTask;
            }, "cancel active viewer load");

            if (_sequentialSession is not null)
                await TryShutdownStepAsync(() => _sequentialSession.DisposeAsync().AsTask(),
                    "dispose sequential session");

            await TryShutdownStepAsync(async () => await _activeLoadTask,
                "wait for active viewer load");

            await TryShutdownStepAsync(() =>
            {
                _loadCancellation?.Dispose();
                _loadCancellation = null;
                return Task.CompletedTask;
            }, "dispose viewer load cancellation");

            await TryShutdownStepAsync(async () => await _activeSaveTask,
                "wait for active viewer save");

            if (_loadedMedia is { } loaded && !_loadedMediaIsCached)
                await TryShutdownStepAsync(
                    () => _mediaFileStore.DeleteStagedAsync(loaded.StagedFilePath),
                    "delete staged viewer media");

            _loadedMedia = null;
            _loadedMediaIsCached = false;

            await TryShutdownStepAsync(() =>
            {
                _image.Source = null;
                return Task.CompletedTask;
            }, "clear viewer image source");

            await TryShutdownStepAsync(() =>
            {
                _bitmap?.Dispose();
                _bitmap = null;
                return Task.CompletedTask;
            }, "dispose displayed viewer bitmap");

            await TryShutdownStepAsync(() =>
            {
                _animationPlayer.Dispose();
                return Task.CompletedTask;
            }, "dispose animation player");

            await TryShutdownStepAsync(
                () => _mediaSession.DisposeAsync().AsTask(),
                "dispose viewer media session");
        };
        UpdateNavigationButtons();
    }

    private Task TryShutdownStepAsync(Func<Task> cleanup, string operation) =>
        GalleryViewerShutdownCleanup.TryRunAsync(
            cleanup,
            (exception, failedOperation) =>
                _logger.LogWarning(exception, "Viewer shutdown step failed: {Operation}.", failedOperation),
            operation);

    private async Task<GalleryViewerLoadResult> LoadMediaForControllerAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(_viewerController.CurrentPost, post) || _viewerController.MediaIndex != mediaIndex)
            return GalleryViewerLoadResult.Failed;

        return await LoadCurrentAsync(cancellationToken);
    }

    private Task<GalleryViewerLoadResult> LoadCurrentAsync(CancellationToken cancellationToken = default) =>
        LoadCurrentAsync(_viewerController.PostIndex, _viewerController.MediaIndex, cancellationToken);

    private Task<GalleryViewerLoadResult> LoadCurrentAsync(
        int postIndex, int mediaIndex, CancellationToken cancellationToken)
    {
        var task = LoadCurrentCoreAsync(postIndex, mediaIndex, cancellationToken);
        _activeLoadTask = task;
        return task;
    }

    private async Task<GalleryViewerLoadResult> LoadCurrentCoreAsync(
        int postIndex, int mediaIndex, CancellationToken externalCancellationToken)
    {
        if (_posts.Count == 0 || (uint)postIndex >= (uint)_posts.Count || mediaIndex < 0)
            return GalleryViewerLoadResult.Failed;
        var mediaCount = 1;
        var post = _posts[postIndex];
        var token = await PrepareLoadAsync(post, postIndex, mediaIndex, externalCancellationToken);
        StagedMediaFile? stagedMedia = null;
        var stagedMediaIsCached = false;
        using var logScope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = Guid.NewGuid().ToString("N"),
            ["SourceId"] = post.SourceId,
            ["PostId"] = post.Id,
            ["MediaIndex"] = mediaIndex
        });

        try
        {
            var acquisition = await _mediaSession.LoadOriginalAsync(
                post, mediaIndex, _localFiles, useCache: !_sequentialMode, cancellationToken: token);
            mediaCount = acquisition.MediaCount ?? 1;
            if (acquisition.Original is not { } original)
            {
                SetStatus($"Could not load original: {acquisition.Error ?? "unknown media error"}");
                return acquisition.IsOutOfRange
                    ? GalleryViewerLoadResult.OutOfRange
                    : GalleryViewerLoadResult.Failed;
            }

            if (!_sequentialMode)
                _viewerController.SetMediaCount(acquisition.MediaCount);
            _title.Text = $"{post.SourceId} · #{post.Id}" +
                (mediaCount > 1 ? $" · image {mediaIndex + 1}/{mediaCount}" : string.Empty) +
                $" · {post.DimensionsText} · {post.FileExtension}";
            UpdateNavigationButtons();
            stagedMedia = original.File;
            stagedMediaIsCached = original.IsCached;
            var loadedFromLocal = original.IsLocal;
            var isSample = original.IsSample;
            if (original.CacheHit)
                SetStatus($"Opening cached original · {postIndex + 1}/{_posts.Count}");
            else if (loadedFromLocal)
                SetStatus($"Opening local {(isSample ? "sample" : "original")} · {postIndex + 1}/{_posts.Count}");
            var extension = await GetImageExtensionAsync(stagedMedia.Path, post.FileExtension, token);
            _loadedMedia = new LoadedMedia(post, mediaIndex, mediaCount,
                stagedMedia.Path, stagedMedia.ByteLength, stagedMedia.Sha256, extension.TrimStart('.'), isSample);
            _loadedMediaIsCached = original.IsCached;
            var preview = await DecodePreviewAsync(stagedMedia.Path, extension, token);
            try
            {
                token.ThrowIfCancellationRequested();
            }
            catch
            {
                preview.Bitmap.Dispose();
                throw;
            }

            _preserveOriginalOnly = preview.IsSupportedAnimation ||
                extension.Equals(".gif", StringComparison.OrdinalIgnoreCase);
            PublishLoadedPreview(post, postIndex, mediaIndex, stagedMedia, original,
                loadedFromLocal, preview.Bitmap, preview.Animation, preview.IsSupportedAnimation);
            return GalleryViewerLoadResult.Loaded;
        }
        catch (OperationCanceledException) when (externalCancellationToken.IsCancellationRequested)
        {
            await DiscardCancelledMediaAsync(stagedMedia, stagedMediaIsCached);
            throw;
        }
        catch (OperationCanceledException)
        {
            await DiscardCancelledMediaAsync(stagedMedia, stagedMediaIsCached);
            return GalleryViewerLoadResult.Failed;
        }
        catch (Exception ex)
        {
            if (stagedMedia is not null && _loadedMedia is null && !stagedMediaIsCached)
                await _mediaFileStore.DeleteStagedAsync(stagedMedia.Path);
            if (externalCancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(externalCancellationToken);
            if (token.IsCancellationRequested)
                return GalleryViewerLoadResult.Failed;

            // The original bytes are already fetched and hashed. Preview decoding is optional:
            // Sequential must still save this exact media item if the decoder cannot display it.
            if (_loadedMedia is { } loaded &&
                loaded.Post.SourceId == post.SourceId &&
                loaded.Post.Id == post.Id &&
                loaded.MediaIndex == mediaIndex)
            {
                _saveToFolderButton.IsEnabled = !_sequentialMode;
                _saveAsButton.IsEnabled = !_sequentialMode;
                _saveFormatSelector.IsEnabled = !_preserveOriginalOnly;
                SetStatus($"Original file ready ({loaded.ByteLength:N0} bytes, SHA-256 verified); preview unavailable: {ex.Message}");
                return _sequentialMode
                    ? GalleryViewerLoadResult.Loaded
                    : GalleryViewerLoadResult.Failed;
            }

            SetStatus($"Original was acquired but could not be displayed: {ex.Message}");
            return GalleryViewerLoadResult.Failed;
        }
    }

    private async Task DiscardCancelledMediaAsync(StagedMediaFile? stagedMedia, bool isCached)
    {
        if (stagedMedia is null)
            return;

        if (_loadedMedia is { } loaded &&
            string.Equals(loaded.StagedFilePath, stagedMedia.Path, StringComparison.OrdinalIgnoreCase))
        {
            _loadedMedia = null;
            _loadedMediaIsCached = false;
            _preserveOriginalOnly = false;
            _image.Source = null;
            _saveToFolderButton.IsEnabled = false;
            _saveAsButton.IsEnabled = false;
            _saveFormatSelector.IsEnabled = false;
            _bitmap?.Dispose();
            _bitmap = null;
        }

        StopAnimation();

        // Cached files are owned by GalleryViewerMediaSession; only uncached staged files
        // belong to this load operation and may be deleted here.
        if (!isCached)
        {
            try
            {
                await _mediaFileStore.DeleteStagedAsync(stagedMedia.Path);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception,
                    "Could not delete cancelled viewer media staging file {StagedFilePath}.",
                    stagedMedia.Path);
            }
        }
    }

    private async Task<CancellationToken> PrepareLoadAsync(
        GalleryPost post, int postIndex, int mediaIndex, CancellationToken externalCancellationToken)
    {
        StopAnimation();
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = externalCancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalCancellationToken)
            : new CancellationTokenSource();

        if (_loadedMedia is { } previousMedia && !_loadedMediaIsCached)
            await _mediaFileStore.DeleteStagedAsync(previousMedia.StagedFilePath);
        _loadedMedia = null;
        _loadedMediaIsCached = false;

        _image.Source = null;
        _saveToFolderButton.IsEnabled = false;
        _saveAsButton.IsEnabled = false;
        _preserveOriginalOnly = false;
        _saveFormatSelector.IsEnabled = false;
        _bitmap?.Dispose();
        _bitmap = null;
        _title.Text = $"{post.SourceId} · #{post.Id} · {post.DimensionsText} · {post.FileExtension}";
        SetStatus($"Loading original {postIndex + 1}/{_posts.Count} · media {mediaIndex + 1}…");
        UpdateNavigationButtons();
        return _loadCancellation.Token;
    }

    private async Task<(Bitmap Bitmap, GalleryViewerAnimationLoadResult? Animation, bool IsSupportedAnimation)>
        DecodePreviewAsync(string stagedPath, string extension, CancellationToken cancellationToken)
    {
        var isGifOrWebp = extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) ||
                          extension.Equals(".webp", StringComparison.OrdinalIgnoreCase);
        GalleryViewerAnimationLoadResult? animation = null;
        if (isGifOrWebp)
        {
            try
            {
                animation = await _animationPlayer.TryLoadAsync(stagedPath, cancellationToken);
            }
            catch (InvalidDataException)
            {
                // Keep the regular file-backed Avalonia path as a fallback for unsupported variants.
            }
        }

        var bitmap = animation?.FirstFrame ??
            await _imagePresenter.DecodeFileAsync(stagedPath, cancellationToken);
        return (bitmap, animation, animation is not null);
    }

    private void PublishLoadedPreview(
        GalleryPost post,
        int postIndex,
        int mediaIndex,
        StagedMediaFile stagedMedia,
        GalleryViewerOriginal original,
        bool loadedFromLocal,
        Bitmap bitmap,
        GalleryViewerAnimationLoadResult? animation,
        bool isSupportedAnimation)
    {
        _bitmap = bitmap;
        _saveToFolderButton.IsEnabled = !_sequentialMode;
        _saveAsButton.IsEnabled = !_sequentialMode;
        _saveFormatSelector.IsEnabled = !_preserveOriginalOnly;
        _image.Source = bitmap;
        _fitScale = Math.Min(1d, Math.Min(
            (Width - 70) / Math.Max(1, bitmap.PixelSize.Width),
            (Height - 190) / Math.Max(1, bitmap.PixelSize.Height)));
        _zoomSlider.Value = 100;
        ApplyZoom();

        var localSuffix = loadedFromLocal
            ? _localFiles.TryGetValue((post.SourceId, post.Id), out var openedLocalFile) && openedLocalFile.IsSample
                ? " · local sample"
                : " · local original"
            : string.Empty;
        SetStatus(isSupportedAnimation
            ? $"{bitmap.PixelSize.Width:N0} × {bitmap.PixelSize.Height:N0} · {animation!.Format} · {animation.FrameCount} frames · {stagedMedia.ByteLength / 1024d / 1024d:N1} MB · {postIndex + 1}/{_posts.Count}{localSuffix}"
            : $"{bitmap.PixelSize.Width:N0} × {bitmap.PixelSize.Height:N0} · {stagedMedia.ByteLength / 1024d / 1024d:N1} MB · {postIndex + 1}/{_posts.Count}{localSuffix}");

        if (isSupportedAnimation)
            _animationPlayer.Start();

        _logger.LogDebug("Viewer media opened. Source={SourceId} PostId={PostId} MediaIndex={MediaIndex} Bytes={Bytes} CacheHit={CacheHit}",
            post.SourceId, post.Id, mediaIndex, stagedMedia.ByteLength, original.CacheHit);
    }

    private void PrefetchNextMedia(ViewerPosition? nextPosition)
    {
        if (_sequentialMode || _isClosing || nextPosition is not { } next)
            return;

        var post = _posts[next.PostIndex];
        _ = _mediaSession.StartPrefetchNextAsync(post, next.MediaIndex, _localFiles);
    }

    private void OnAnimationFrameReady(Bitmap frameBitmap)
    {
        if (_isClosing)
        {
            frameBitmap.Dispose();
            return;
        }

        var previousBitmap = _bitmap;
        _bitmap = frameBitmap;
        _image.Source = frameBitmap;
        previousBitmap?.Dispose();
        ApplyZoom();
    }

    private void OnAnimationStateChanged(string label, bool canPlay)
    {
        _animationButton.Content = label;
        _animationButton.IsEnabled = canPlay;
    }

    private Task ToggleAnimationAsync() => _animationPlayer.ToggleAsync();

    private void StopAnimation() => _animationPlayer.Stop();

    private void ApplyZoom()
    {
        if (_bitmap is null) return;
        var scale = _fitScale * _zoomSlider.Value / 100d;
        _image.Width = Math.Max(1, _bitmap.PixelSize.Width * scale);
        _image.Height = Math.Max(1, _bitmap.PixelSize.Height * scale);
        _zoomLabel.Text = $"{_zoomSlider.Value:0}%";
    }

    private async Task SaveCurrentAsync(bool useDestination, CancellationToken cancellationToken = default)
    {
        if (_isSaving) return;

        _isSaving = true;
        _saveToFolderButton.IsEnabled = false;
        _saveAsButton.IsEnabled = false;
        UpdateNavigationButtons();
        _activeSaveTask = SaveCurrentCoreAsync(useDestination, cancellationToken);
        try
        {
            await _activeSaveTask;
        }
        finally
        {
            _isSaving = false;
            var canSave = _loadedMedia is not null && !_sequentialMode;
            _saveToFolderButton.IsEnabled = canSave;
            _saveAsButton.IsEnabled = canSave;
            UpdateNavigationButtons();
        }
    }

    private async Task SaveCurrentCoreAsync(bool useDestination, CancellationToken cancellationToken)
    {
        var loadedMedia = _loadedMedia;
        if (loadedMedia is null) return;
        _lastSaveSucceeded = false;
        _lastSavedPath = null;
        var post = loadedMedia.Post;
        var sourceExtension = "." + loadedMedia.Extension.TrimStart('.');
        var format = _saveFormatSelector.SelectedItem?.ToString() ?? "Original";
        if (_preserveOriginalOnly) format = "Original";

        var extension = format switch
        {
            "PNG" => ".png",
            "JPEG" => ".jpg",
            "WebP" => ".webp",
            _ => sourceExtension
        };
        var mediaSuffix = loadedMedia.MediaCount > 1
            ? $"_{loadedMedia.MediaIndex + 1:0000}" : string.Empty;
        var suggestedName = $"{post.SourceId}_{post.Id}{mediaSuffix}{extension}";
        string? destinationPath = null;
        IStorageFile? pickedFile = null;

        if (useDestination)
        {
            if (string.IsNullOrWhiteSpace(_destinationDirectory) || !Directory.Exists(_destinationDirectory))
            {
                SetStatus("No valid destination folder is configured. Use Save as…");
                return;
            }
            destinationPath = Path.Combine(_destinationDirectory, suggestedName);
        }
        else
        {
            pickedFile = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save image",
                SuggestedFileName = suggestedName,
                DefaultExtension = extension.TrimStart('.'),
                FileTypeChoices =
                [
                    new FilePickerFileType("Image files")
                    {
                        Patterns = ["*.jpg", "*.jpeg", "*.png", "*.gif", "*.webp", "*.avif", "*.bmp", "*.tif", "*.tiff"]
                    }
                ]
            });
            if (pickedFile is null) return;
        }

        SetStatus("Saving verified media bytes…");
        try
        {
            byte[]? convertedBytes = null;
            string? convertedHash = null;
            if (format != "Original")
            {
                var conversionFormat = format switch
                {
                    "PNG" => ImageConversionFormat.Png,
                    "JPEG" => ImageConversionFormat.Jpeg,
                    "WebP" => ImageConversionFormat.WebP,
                    _ => throw new InvalidOperationException("Unsupported output format.")
                };
                var converted = await _imageConverter.ConvertAsync(
                    loadedMedia.StagedFilePath, conversionFormat, cancellationToken);
                convertedBytes = converted.Bytes;
                convertedHash = converted.Sha256;
            }

            var outputHash = format == "Original" ? loadedMedia.Sha256 : convertedHash!;
            var outputLength = format == "Original" ? loadedMedia.ByteLength : convertedBytes!.LongLength;
            if (pickedFile is not null)
            {
                await using var output = await pickedFile.OpenWriteAsync();
                if (format == "Original")
                {
                    await using var original = new FileStream(loadedMedia.StagedFilePath, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await original.CopyToAsync(output, cancellationToken);
                }
                else await output.WriteAsync(convertedBytes!, cancellationToken);
                await output.FlushAsync(cancellationToken);
                SetStatus($"Saved: {pickedFile.Name}");
                _lastSavedPath = null;
            }
            else
            {
                await using Stream source = format == "Original"
                    ? new FileStream(loadedMedia.StagedFilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                        128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan)
                    : new MemoryStream(convertedBytes!, writable: false);
                var finalPath = await _mediaFileStore.SaveAtomicallyAsync(
                    destinationPath!, source, outputLength, outputHash, cancellationToken);
                SetStatus($"Saved: {finalPath}");
                _lastSavedPath = finalPath;
            }

            _lastSaveSucceeded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _lastSaveSucceeded = false;
            throw;
        }
        catch (Exception ex)
        {
            SetStatus($"Save failed: {ex.Message}");
            _lastSaveSucceeded = false;
        }
    }

    public async Task StopSequentialFromMainPanelAsync()
    {
        if (!_sequentialMode) return;
        _isSequentialStopping = true;
        _sequentialModeStop();
        if (_sequentialSession is not null)
            await _sequentialSession.Completion;

        SynchronizeManualPositionFromLoadedMedia();
        _isSequentialStopping = false;
        var session = _sequentialSession;
        SetStatus($"Sequential loading stopped · {session?.SavedCount ?? 0} saved · {session?.FailedCount ?? 0} failed");
        var canSave = _loadedMedia is not null && !_isSaving;
        _saveToFolderButton.IsEnabled = canSave;
        _saveAsButton.IsEnabled = canSave;
        UpdateNavigationButtons();
    }

    private void SynchronizeManualPositionFromLoadedMedia()
    {
        if (_loadedMedia is not { } loadedMedia)
            return;

        var postIndex = -1;
        for (var index = 0; index < _posts.Count; index++)
        {
            if (ReferenceEquals(_posts[index], loadedMedia.Post))
            {
                postIndex = index;
                break;
            }
        }

        // Fall back to the stable source/post identity if the list contains copied post objects.
        if (postIndex < 0)
        {
            for (var index = 0; index < _posts.Count; index++)
            {
                var post = _posts[index];
                if (post.SourceId == loadedMedia.Post.SourceId && post.Id == loadedMedia.Post.Id)
                {
                    postIndex = index;
                    break;
                }
            }
        }

        if (postIndex < 0)
            return;

        _viewerController.SetPosition(postIndex, loadedMedia.MediaIndex, loadedMedia.MediaCount);
    }

    private void _sequentialModeStop()
    {
        _sequentialMode = false;
        _sequentialSession?.Stop();
        _loadCancellation?.Cancel();
        _sequentialPauseButton.IsEnabled = false;
        var canSave = _loadedMedia is not null && !_isSaving && !_isSequentialStopping;
        _saveToFolderButton.IsEnabled = canSave;
        _saveAsButton.IsEnabled = canSave;
        UpdateNavigationButtons();
    }

    private Task<GallerySequentialMediaResult> ProcessSequentialMediaAsync(
        GalleryPost post, int postIndex, int mediaIndex, CancellationToken cancellationToken) =>
        _sequentialMediaProcessor.ProcessAsync(
            post,
            postIndex,
            mediaIndex,
            LoadCurrentAsync,
            () => _loadedMedia is null
                ? null
                : new GallerySequentialLoadedMedia(
                    _loadedMedia.Post.SourceId,
                    _loadedMedia.Post.Id,
                    _loadedMedia.MediaIndex,
                    _loadedMedia.IsSample),
            token => SaveCurrentAsync(useDestination: true, token),
            () => new GallerySequentialSaveResult(_lastSaveSucceeded, _lastSavedPath),
            cancellationToken);

    private static async Task<string> GetImageExtensionAsync(string path, string? fallback, CancellationToken cancellationToken)
    {
        var header = new byte[16];
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var read = await stream.ReadAsync(header, cancellationToken);
        return GetImageExtension(header.AsSpan(0, read), fallback);
    }

    private static string GetImageExtension(ReadOnlySpan<byte> bytes, string? fallback)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return ".png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";
        if (bytes.Length >= 6 &&
            (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8)))
            return ".gif";
        if (bytes.Length >= 12 &&
            bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
            return ".webp";
        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D)
            return ".bmp";
        if (bytes.Length >= 4 &&
            ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00) ||
             (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A)))
            return ".tiff";
        if (bytes.Length >= 12 && bytes.Slice(4, 4).SequenceEqual("ftyp"u8) &&
            (bytes.Slice(8, 4).SequenceEqual("avif"u8) || bytes.Slice(8, 4).SequenceEqual("avis"u8)))
            return ".avif";
        return NormalizeExtension(fallback);
    }

    private static string NormalizeExtension(string? extension)
    {
        var value = extension?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!value.StartsWith(".", StringComparison.Ordinal)) value = "." + value;
        return value.Length is >= 2 and <= 12 && value[1..].All(char.IsAsciiLetterOrDigit) ? value : ".jpg";
    }

    private void SetStatus(string status) => _viewerController.SetStatus(status);

    private void UpdateNavigationButtons()
    {
        _previousButton.IsEnabled = !_sequentialMode && !_isSequentialStopping && !_isSaving && !_viewerState.IsLoading && _viewerState.CanGoPrevious;
        _nextButton.IsEnabled = !_sequentialMode && !_isSequentialStopping && !_isSaving && !_viewerState.IsLoading && _viewerState.CanGoNext;
    }
}
