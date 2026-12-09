using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Caching;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using PictureMobver.Infrastructure.Gallery;

namespace PictureMobver.App;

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
    private DispatcherTimer? _animationTimer;
    private byte[]? _animationEncodedBytes;
    private int _animationEncodedLength;
    private int[] _animationFrameDurations = [];
    private int _animationFrameIndex;
    private int _animationRepeatCount;
    private int _animationCompletedLoops;
    private bool _animationFrameLoading;
    private bool _animationFinished;
    private string _animationFormat = string.Empty;
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _prefetchCancellation;
    private Task _prefetchTask = Task.CompletedTask;
    private Task<bool> _activeLoadTask = Task.FromResult(false);
    private Task _activeSaveTask = Task.CompletedTask;
    private bool _isSaving;
    private readonly GalleryViewerViewModel _viewModel;
    // The sequential workflow needs a terminal cursor equal to PostCount; the VM keeps only valid viewer positions.
    private int _sequentialPostIndex;
    private int _index { get => _viewModel.PostIndex; set => _viewModel.SetPostIndex(value); }
    private int _currentMediaIndex { get => _viewModel.MediaIndex; set => _viewModel.SetMediaIndex(value); }
    private int _currentMediaCount { get => _viewModel.MediaCount; set => _viewModel.SetMediaCount(value); }
    private bool _lastLoadOutOfRange;
    private double _fitScale = 1;
    private readonly string? _destinationDirectory;
    private LoadedMedia? _loadedMedia;
    private readonly IMediaFileStore _mediaFileStore;
    private readonly ViewerMediaDiskCache _viewerMediaCache;
    private readonly ILogger<GalleryImageViewerWindow> _logger;
    private readonly GalleryDownloadOutcomeJournal? _outcomeJournal;
    private string? _lastSavedPath;
    private bool _preserveOriginalOnly;
    private readonly ComboBox _saveFormatSelector;
    private readonly Button _saveToFolderButton;
    private readonly Button _saveAsButton;
    private readonly Button _sequentialPauseButton;
    private bool _sequentialMode;
    private bool _sequentialPaused;
    private bool _sequentialAdvancing;
    private bool _lastSaveSucceeded;
    private int _sequentialSaved;
    private int _sequentialFailed;

    public GalleryImageViewerWindow(
        GallerySourceProviderRegistry providers,
        IReadOnlyList<GalleryPost> posts,
        int selectedIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile>? localFiles = null,
        string? destinationDirectory = null,
        bool sequentialMode = false,
        string sequentialFormat = "Original",
        IMediaFileStore? mediaFileStore = null,
        ViewerMediaDiskCache? viewerMediaCache = null,
        ILogger<GalleryImageViewerWindow>? logger = null,
        GalleryDownloadOutcomeJournal? outcomeJournal = null)
    {
        _providers = providers;
        _mediaFileStore = mediaFileStore ?? throw new ArgumentNullException(nameof(mediaFileStore));
        _viewerMediaCache = viewerMediaCache ?? throw new ArgumentNullException(nameof(viewerMediaCache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _outcomeJournal = outcomeJournal;
        _posts = posts;
        _viewModel = new GalleryViewerViewModel(posts, selectedIndex, LoadMediaForViewModelAsync);
        _sequentialPostIndex = _viewModel.PostIndex;
        _localFiles = localFiles ?? new Dictionary<(string SourceId, long Id), LocalGalleryFile>();
        _destinationDirectory = destinationDirectory;
        _sequentialMode = sequentialMode;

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
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(GalleryViewerViewModel.Status)) _status.Text = _viewModel.Status;
            if (args.PropertyName is nameof(GalleryViewerViewModel.IsLoading) or nameof(GalleryViewerViewModel.CanGoNext) or nameof(GalleryViewerViewModel.CanGoPrevious))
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
        _sequentialPauseButton.Click += async (_, _) =>
        {
            _sequentialPaused = !_sequentialPaused;
            _sequentialPauseButton.Content = _sequentialPaused ? "Resume sequential" : "Pause sequential";
            if (!_sequentialPaused) await ProcessSequentialCurrentAsync();
        };
        Closed += (_, _) =>
        {
            if (_sequentialMode) _sequentialModeStop();
        };
        _animationButton = new Button { Content = "Play animation", MinWidth = 120, MinHeight = 36, IsEnabled = false };
        var closeButton = new Button { Content = "Close", MinWidth = 90, MinHeight = 36 };
        _previousButton.Click += async (_, _) => await _viewModel.PreviousCommand.ExecuteAsync();
        _nextButton.Click += async (_, _) => await _viewModel.NextCommand.ExecuteAsync();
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
            if (_sequentialMode) await ProcessSequentialCurrentAsync();
            else await _viewModel.LoadCurrentAsync();
        };
        KeyDown += async (_, e) =>
        {
            if (!_sequentialMode && !_isSaving && e.Key == Key.Left)
            {
                e.Handled = true;
                await _viewModel.PreviousCommand.ExecuteAsync();
            }
            else if (!_sequentialMode && !_isSaving && e.Key == Key.Right)
            {
                e.Handled = true;
                await _viewModel.NextCommand.ExecuteAsync();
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
            StopAnimation();
            _loadCancellation?.Cancel();
            _prefetchCancellation?.Cancel();
            try { await _activeLoadTask; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogDebug(ex, "Viewer load ended during window shutdown."); }
            _loadCancellation?.Dispose();
            _loadCancellation = null;
            try { await _prefetchTask; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogDebug(ex, "Viewer prefetch ended during window shutdown."); }
            try { await _activeSaveTask; }
            catch (Exception ex) { _logger.LogDebug(ex, "Viewer save ended during window shutdown."); }
            _prefetchCancellation?.Dispose();
            _prefetchCancellation = null;
            if (_sequentialMode && _loadedMedia is { } loaded)
                await _mediaFileStore.DeleteStagedAsync(loaded.StagedFilePath);
            _loadedMedia = null;
            _bitmap?.Dispose();
            _bitmap = null;
            await _viewerMediaCache.DisposeAsync();
        };
        UpdateNavigationButtons();
    }

    private async Task<GalleryViewerLoadResult> LoadMediaForViewModelAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(_viewModel.CurrentPost, post) || _viewModel.MediaIndex != mediaIndex)
            return GalleryViewerLoadResult.Failed;

        var loaded = await LoadCurrentAsync();
        return loaded
            ? GalleryViewerLoadResult.Loaded
            : _lastLoadOutOfRange ? GalleryViewerLoadResult.OutOfRange : GalleryViewerLoadResult.Failed;
    }

    private Task<bool> LoadCurrentAsync()
    {
        var task = LoadCurrentCoreAsync();
        _activeLoadTask = task;
        return task;
    }

    private async Task<bool> LoadCurrentCoreAsync()
    {
        if (_posts.Count == 0) return false;
        _lastLoadOutOfRange = false;
        _prefetchCancellation?.Cancel();
        try { await _prefetchTask; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _logger.LogDebug(ex, "Previous viewer prefetch ended with an error."); }
        _prefetchCancellation?.Dispose();
        _prefetchCancellation = null;
        _prefetchTask = Task.CompletedTask;
        if (!_sequentialMode)
            await _viewerMediaCache.SetActiveAsync(null);
        StopAnimation();
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = new CancellationTokenSource();
        var token = _loadCancellation.Token;
        if (_sequentialMode && _loadedMedia is { } previousMedia)
            await _mediaFileStore.DeleteStagedAsync(previousMedia.StagedFilePath);
        _loadedMedia = null;
        StagedMediaFile? stagedMedia = null;
        var post = _posts[_index];
        var provider = _providers.GetRequired(post.SourceId);
        using var logScope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = Guid.NewGuid().ToString("N"),
            ["SourceId"] = post.SourceId,
            ["PostId"] = post.Id,
            ["MediaIndex"] = _currentMediaIndex
        });

        _image.Source = null;
        _saveToFolderButton.IsEnabled = false;
        _saveAsButton.IsEnabled = false;
        _preserveOriginalOnly = false;
        _saveFormatSelector.IsEnabled = false;
        _bitmap?.Dispose();
        _bitmap = null;
        _title.Text = $"{post.SourceId} · #{post.Id}" +
            (_currentMediaCount > 1 ? $" · image {_currentMediaIndex + 1}/{_currentMediaCount}" : string.Empty) +
            $" · {post.DimensionsText} · {post.FileExtension}";
        SetStatus($"Loading original {_index + 1}/{_posts.Count}" +
            (_currentMediaCount > 1 ? $" · image {_currentMediaIndex + 1}/{_currentMediaCount}" : string.Empty) + "…");
        UpdateNavigationButtons();

        try
        {
            var mediaCount = await provider.GetViewerMediaCountOrSingleAsync(post, token);
            _viewModel.SetMediaCount(mediaCount);
            _title.Text = $"{post.SourceId} · #{post.Id}" +
                (_currentMediaCount > 1 ? $" · image {_currentMediaIndex + 1}/{_currentMediaCount}" : string.Empty) +
                $" · {post.DimensionsText} · {post.FileExtension}";
            UpdateNavigationButtons();
            Exception? lastError = null;
            var cacheKey = new ViewerMediaCacheKey(post.SourceId, post.Id, _currentMediaIndex);
            var loadedFromLocal = false;
            var isSample = post.IsSample;
            if (!_sequentialMode && _viewerMediaCache.TryGet(cacheKey, out var cachedMedia))
            {
                stagedMedia = cachedMedia.File;
                loadedFromLocal = cachedMedia.IsLocal;
                isSample = cachedMedia.IsSample;
                SetStatus($"Opening cached original · {_index + 1}/{_posts.Count}");
            }
            else if (_currentMediaIndex == 0 &&
                _localFiles.TryGetValue((post.SourceId, post.Id), out var localFile) &&
                File.Exists(localFile.Path))
            {
                try
                {
                    var localInfo = new FileInfo(localFile.Path);
                    if (localInfo.Length > 512L * 1024 * 1024)
                        throw new InvalidDataException("The local image exceeds the 512 MB viewer limit.");

                    await using var localStream = new FileStream(localFile.Path, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    stagedMedia = await _mediaFileStore.StageAsync(localStream, post.FileExtension,
                        512L * 1024 * 1024, token);
                    loadedFromLocal = true;
                    isSample = localFile.IsSample;
                    SetStatus($"Opening local {(localFile.IsSample ? "sample" : "original")} · {_index + 1}/{_posts.Count}");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // If the indexed file was removed or damaged, fall back to the provider URL.
                    lastError = ex;
                }
            }

            if (stagedMedia is null)
            {
                var candidates = new List<Uri> { new(post.FileUrl, UriKind.Absolute) };
                var resolvedAlternates = false;
                for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        for (var attempt = 1; attempt <= 3; attempt++)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                await using var source = candidateIndex == 0
                                    ? await provider.OpenViewerMediaAsync(post, _currentMediaIndex, token)
                                    : await provider.OpenReadAsync(candidates[candidateIndex], token);
                                stagedMedia = await _mediaFileStore.StageAsync(source, post.FileExtension,
                                    512L * 1024 * 1024, token);
                                break;
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception ex) when (IsRetryableViewerError(ex) && attempt < 3)
                            {
                                lastError = ex;
                                await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt), token);
                            }
                        }
                        if (stagedMedia is not null) break;
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        lastError = ex;
                        if (!resolvedAlternates)
                        {
                            resolvedAlternates = true;
                            candidates.AddRange(await provider.ResolveOriginalMediaUrlsAsync(post, token));
                        }
                    }
                }
            }

            if (stagedMedia is null)
                throw lastError ?? new HttpRequestException("No usable original media URL was found.");
            var extension = await GetImageExtensionAsync(stagedMedia.Path, post.FileExtension, token);
            _loadedMedia = new LoadedMedia(post, _currentMediaIndex, _currentMediaCount,
                stagedMedia.Path, stagedMedia.ByteLength, stagedMedia.Sha256, extension.TrimStart('.'), isSample);
            if (!_sequentialMode)
            {
                await _viewerMediaCache.StoreAsync(cacheKey, new CachedViewerMedia(stagedMedia, loadedFromLocal, isSample));
                await _viewerMediaCache.SetActiveAsync(cacheKey);
            }
            var isGifOrWebp = extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) ||
                              extension.Equals(".webp", StringComparison.OrdinalIgnoreCase);
            byte[]? animationBytes = null;
            var animationLength = 0;
            AnimatedImageMetadata? animationMetadata = null;
            if (isGifOrWebp)
            {
                try
                {
                    await using var metadataStream = new FileStream(stagedMedia.Path, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    animationMetadata = await Task.Run(
                        () => AnimatedImageDecoder.TryGetMetadata(metadataStream), token);
                    if (animationMetadata is not null)
                    {
                        // Only animated GIF/WebP retain encoded bytes for frame playback.
                        animationBytes = await File.ReadAllBytesAsync(stagedMedia.Path, token);
                        animationLength = animationBytes.Length;
                    }
                }
                catch (InvalidDataException)
                {
                    // Keep the regular file-backed Avalonia path as a fallback for unsupported variants.
                }
            }
            var isSupportedAnimation = animationMetadata is not null &&
                (animationMetadata.Format.Equals("Gif", StringComparison.OrdinalIgnoreCase) ||
                 animationMetadata.Format.Equals("Webp", StringComparison.OrdinalIgnoreCase));

            _preserveOriginalOnly = isSupportedAnimation || extension.Equals("gif", StringComparison.OrdinalIgnoreCase);
            Bitmap bitmap;
            if (isSupportedAnimation)
            {
                _animationEncodedBytes = animationBytes;
                _animationEncodedLength = animationLength;
                _animationFrameDurations = animationMetadata!.Frames
                    .Select(frame => frame.DurationMilliseconds)
                    .ToArray();
                _animationRepeatCount = animationMetadata.RepetitionCount;
                _animationFormat = animationMetadata.Format;
                var firstFramePng = await Task.Run(
                    () => AnimatedImageDecoder.DecodeFrameToPng(animationBytes!, animationLength, 0), token);
                using var firstFrameStream = new MemoryStream(firstFramePng, writable: false);
                bitmap = await Task.Run(() => Bitmap.DecodeToWidth(firstFrameStream, 4096), token);
            }
            else
            {
                await using var previewStream = new FileStream(stagedMedia.Path, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                bitmap = await Task.Run(() => Bitmap.DecodeToWidth(previewStream, 4096), token);
            }

            if (token.IsCancellationRequested) { bitmap.Dispose(); return false; }
            _bitmap = bitmap;
            _saveToFolderButton.IsEnabled = !_sequentialMode;
            _saveAsButton.IsEnabled = !_sequentialMode;
            _saveFormatSelector.IsEnabled = !_preserveOriginalOnly;
            _image.Source = bitmap;
            _fitScale = Math.Min(1d, Math.Min((Width - 70) / Math.Max(1, bitmap.PixelSize.Width), (Height - 190) / Math.Max(1, bitmap.PixelSize.Height)));
            _zoomSlider.Value = 100;
            ApplyZoom();
            var localSuffix = loadedFromLocal
                ? _localFiles.TryGetValue((post.SourceId, post.Id), out var openedLocalFile) && openedLocalFile.IsSample
                    ? " · local sample"
                    : " · local original"
                : string.Empty;
            SetStatus(isSupportedAnimation
                ? $"{bitmap.PixelSize.Width:N0} × {bitmap.PixelSize.Height:N0} · {_animationFormat} · {_animationFrameDurations.Length} frames · {stagedMedia.ByteLength / 1024d / 1024d:N1} MB · {_index + 1}/{_posts.Count}{localSuffix}"
                : $"{bitmap.PixelSize.Width:N0} × {bitmap.PixelSize.Height:N0} · {stagedMedia.ByteLength / 1024d / 1024d:N1} MB · {_index + 1}/{_posts.Count}{localSuffix}");

            if (isSupportedAnimation)
            {
                _animationButton.IsEnabled = true;
                StartAnimation();
            }
            _logger.LogDebug("Viewer media opened. Source={SourceId} PostId={PostId} MediaIndex={MediaIndex} Bytes={Bytes} CacheHit={CacheHit}",
                post.SourceId, post.Id, _currentMediaIndex, stagedMedia.ByteLength, _viewerMediaCache.Contains(cacheKey));
            StartPrefetchNextMedia();
            return true;
        }
        catch (OperationCanceledException)
        {
            _lastLoadOutOfRange = false;
            if (stagedMedia is not null && _loadedMedia is null)
                await _mediaFileStore.DeleteStagedAsync(stagedMedia.Path);
            return false;
        }
        catch (Exception ex)
        {
            _lastLoadOutOfRange = IsViewerOutOfRange(ex);
            if (stagedMedia is not null && _loadedMedia is null)
                await _mediaFileStore.DeleteStagedAsync(stagedMedia.Path);
            if (token.IsCancellationRequested)
                return false;

            // The original bytes are already fetched and hashed. Preview decoding is optional:
            // Sequential must still save this exact media item if the decoder cannot display it.
            if (_loadedMedia is { } loaded &&
                loaded.Post.SourceId == post.SourceId &&
                loaded.Post.Id == post.Id &&
                loaded.MediaIndex == _currentMediaIndex)
            {
                _saveToFolderButton.IsEnabled = !_sequentialMode;
                _saveAsButton.IsEnabled = !_sequentialMode;
                _saveFormatSelector.IsEnabled = !_preserveOriginalOnly;
                SetStatus($"Original file ready ({loaded.ByteLength:N0} bytes, SHA-256 verified); preview unavailable: {ex.Message}");
                StartPrefetchNextMedia();
                return _sequentialMode;
            }

            SetStatus($"Could not load original: {ex.Message}");
            return false;
        }
    }

    private void StartPrefetchNextMedia()
    {
        if (_sequentialMode) return;
        _prefetchCancellation?.Cancel();
        _prefetchCancellation?.Dispose();
        _prefetchCancellation = new CancellationTokenSource();
        _prefetchTask = PrefetchNextMediaAsync(_prefetchCancellation.Token);
    }

    private async Task PrefetchNextMediaAsync(CancellationToken cancellationToken)
    {
        StagedMediaFile? stagedMedia = null;
        var cached = false;
        try
        {
            if (_viewModel.PeekNext() is not { } nextPosition) return;
            var nextPostIndex = nextPosition.PostIndex;
            var nextMediaIndex = nextPosition.MediaIndex;

            var post = _posts[nextPostIndex];
            var cacheKey = new ViewerMediaCacheKey(post.SourceId, post.Id, nextMediaIndex);
            if (_viewerMediaCache.TryGet(cacheKey, out _)) return;

            var provider = _providers.GetRequired(post.SourceId);
            var mediaCount = await provider.GetViewerMediaCountOrSingleAsync(post, cancellationToken);
            // A known total bounds the prefetch; an unknown total means "try it".
            if (mediaCount.HasValue && nextMediaIndex >= Math.Max(1, mediaCount.Value)) return;
            if (_viewerMediaCache.TryGet(cacheKey, out _)) return;

            var isLocal = false;
            var isSample = post.IsSample;
            if (nextMediaIndex == 0 &&
                _localFiles.TryGetValue((post.SourceId, post.Id), out var localFile) &&
                File.Exists(localFile.Path))
            {
                var localInfo = new FileInfo(localFile.Path);
                if (localInfo.Length > 512L * 1024 * 1024)
                    throw new InvalidDataException("The local image exceeds the 512 MB viewer limit.");

                await using var localStream = new FileStream(localFile.Path, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                stagedMedia = await _mediaFileStore.StageAsync(localStream, post.FileExtension,
                    512L * 1024 * 1024, cancellationToken);
                isLocal = true;
                isSample = localFile.IsSample;
            }
            else
            {
                await using var source = await provider.OpenViewerMediaAsync(post, nextMediaIndex, cancellationToken);
                stagedMedia = await _mediaFileStore.StageAsync(source, post.FileExtension,
                    512L * 1024 * 1024, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            await _viewerMediaCache.StoreAsync(cacheKey,
                new CachedViewerMedia(stagedMedia, isLocal, isSample));
            cached = true;
            _logger.LogDebug("Prefetched next viewer media. Source={SourceId} PostId={PostId} MediaIndex={MediaIndex} Bytes={Bytes}",
                post.SourceId, post.Id, nextMediaIndex, stagedMedia.ByteLength);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Viewer media prefetch cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Viewer media prefetch failed; it will load on demand.");
        }
        finally
        {
            if (stagedMedia is not null && !cached)
                await _mediaFileStore.DeleteStagedAsync(stagedMedia.Path);
        }
    }

    private static bool IsRetryableViewerError(Exception error)
    {
        if (error is InvalidDataException dataError &&
            dataError.Message.Contains("512 MB", StringComparison.OrdinalIgnoreCase))
            return false;
        if (error is HttpRequestException httpError)
        {
            var status = (int?)httpError.StatusCode;
            return status is null or 408 or 429 or >= 500;
        }
        return error is IOException or TimeoutException;
    }

    private static bool IsViewerOutOfRange(Exception error) =>
        error is ArgumentOutOfRangeException ||
        (error is InvalidDataException &&
         error.Message.Contains("no image at index", StringComparison.OrdinalIgnoreCase));

    private void StartAnimation()
    {
        if (_animationEncodedBytes is null || _animationFrameDurations.Length < 2)
            return;

        _animationTimer?.Stop();
        _animationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(_animationFrameDurations[_animationFrameIndex])
        };
        _animationTimer.Tick += OnAnimationTimerTick;
        _animationTimer.Start();
        _animationButton.Content = "Pause animation";
    }

    private async Task ToggleAnimationAsync()
    {
        if (_animationTimer?.IsEnabled == true)
        {
            _animationTimer.Stop();
            _animationButton.Content = "Play animation";
            return;
        }

        if (_animationEncodedBytes is null) return;
        if (_animationFinished)
        {
            _animationFinished = false;
            _animationCompletedLoops = 0;
            await DisplayAnimationFrameAsync(0);
        }
        StartAnimation();
    }

    private async void OnAnimationTimerTick(object? sender, EventArgs e)
    {
        if (_animationFrameLoading || _animationEncodedBytes is null)
            return;

        var nextFrame = _animationFrameIndex + 1;
        if (nextFrame >= _animationFrameDurations.Length)
        {
            if (_animationRepeatCount >= 0 && _animationCompletedLoops >= _animationRepeatCount)
            {
                _animationTimer?.Stop();
                _animationFinished = true;
                _animationButton.Content = "Replay animation";
                return;
            }

            _animationCompletedLoops++;
            nextFrame = 0;
        }

        _animationFrameLoading = true;
        try
        {
            await DisplayAnimationFrameAsync(nextFrame);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _animationTimer?.Stop();
            _animationButton.Content = "Play animation";
            SetStatus($"Animation playback stopped: {ex.Message}");
        }
        finally
        {
            _animationFrameLoading = false;
        }
    }

    private async Task DisplayAnimationFrameAsync(int frameIndex)
    {
        var encodedBytes = _animationEncodedBytes;
        if (encodedBytes is null) return;
        var encodedLength = _animationEncodedLength;
        var token = _loadCancellation?.Token ?? CancellationToken.None;
        var pngBytes = await Task.Run(
            () => AnimatedImageDecoder.DecodeFrameToPng(encodedBytes, encodedLength, frameIndex), token);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(encodedBytes, _animationEncodedBytes)) return;

        using var frameStream = new MemoryStream(pngBytes, writable: false);
        var frameBitmap = new Bitmap(frameStream);
        var previousBitmap = _bitmap;
        _bitmap = frameBitmap;
        _image.Source = frameBitmap;
        previousBitmap?.Dispose();
        _animationFrameIndex = frameIndex;
        ApplyZoom();

        if (_animationTimer is not null)
            _animationTimer.Interval = TimeSpan.FromMilliseconds(_animationFrameDurations[frameIndex]);
    }

    private void StopAnimation()
    {
        if (_animationTimer is not null)
        {
            _animationTimer.Stop();
            _animationTimer.Tick -= OnAnimationTimerTick;
            _animationTimer = null;
        }

        _animationEncodedBytes = null;
        _animationEncodedLength = 0;
        _animationFrameDurations = [];
        _animationFrameIndex = 0;
        _animationRepeatCount = 0;
        _animationCompletedLoops = 0;
        _animationFrameLoading = false;
        _animationFinished = false;
        _animationFormat = string.Empty;
        _animationButton.IsEnabled = false;
        _animationButton.Content = "Play animation";
    }

    private void ApplyZoom()
    {
        if (_bitmap is null) return;
        var scale = _fitScale * _zoomSlider.Value / 100d;
        _image.Width = Math.Max(1, _bitmap.PixelSize.Width * scale);
        _image.Height = Math.Max(1, _bitmap.PixelSize.Height * scale);
        _zoomLabel.Text = $"{_zoomSlider.Value:0}%";
    }

    private async Task SaveCurrentAsync(bool useDestination)
    {
        if (_isSaving) return;

        _isSaving = true;
        _saveToFolderButton.IsEnabled = false;
        _saveAsButton.IsEnabled = false;
        UpdateNavigationButtons();
        _activeSaveTask = SaveCurrentCoreAsync(useDestination);
        try
        {
            await _activeSaveTask;
        }
        finally
        {
            _isSaving = false;
            var hasLoadedMedia = _loadedMedia is not null;
            _saveToFolderButton.IsEnabled = hasLoadedMedia;
            _saveAsButton.IsEnabled = hasLoadedMedia;
            UpdateNavigationButtons();
        }
    }

    private async Task SaveCurrentCoreAsync(bool useDestination)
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
                // Skia decoding/encoding and hashing can take noticeable time for large
                // originals. Keep all of it off the Avalonia UI thread.
                var converted = await Task.Run(() =>
                {
                    using var bitmap = SKBitmap.Decode(loadedMedia.StagedFilePath)
                        ?? throw new InvalidDataException("The loaded image cannot be decoded for conversion.");
                    using var image = SKImage.FromBitmap(bitmap);
                    var encodedFormat = format switch
                    {
                        "PNG" => SKEncodedImageFormat.Png,
                        "JPEG" => SKEncodedImageFormat.Jpeg,
                        "WebP" => SKEncodedImageFormat.Webp,
                        _ => throw new InvalidOperationException("Unsupported output format.")
                    };
                    using var data = image.Encode(encodedFormat, format == "JPEG" ? 95 : 100)
                        ?? throw new InvalidDataException($"Could not encode image as {format}.");
                    var bytes = data.ToArray();
                    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                    return (Bytes: bytes, Hash: hash);
                });
                convertedBytes = converted.Bytes;
                convertedHash = converted.Hash;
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
                    await original.CopyToAsync(output);
                }
                else await output.WriteAsync(convertedBytes!);
                await output.FlushAsync();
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
                    destinationPath!, source, outputLength, outputHash, CancellationToken.None);
                SetStatus($"Saved: {finalPath}");
                _lastSavedPath = finalPath;
            }

            _lastSaveSucceeded = true;
        }
        catch (Exception ex)
        {
            SetStatus($"Save failed: {ex.Message}");
            _lastSaveSucceeded = false;
        }
    }

    public void StopSequentialFromMainPanel()
    {
        if (!_sequentialMode) return;
        _sequentialModeStop();
        SetStatus($"Sequential loading stopped · {_sequentialSaved} saved · {_sequentialFailed} failed");
    }

    private void _sequentialModeStop()
    {
        _sequentialMode = false;
        _sequentialPaused = false;
        _loadCancellation?.Cancel();
        _saveToFolderButton.IsEnabled = _loadedMedia is not null;
        _saveAsButton.IsEnabled = _loadedMedia is not null;
        UpdateNavigationButtons();
    }

    private async Task ProcessSequentialCurrentAsync()
    {
        if (!_sequentialMode || _sequentialPaused || _sequentialAdvancing) return;

        _sequentialAdvancing = true;
        try
        {
            while (_sequentialMode && !_sequentialPaused && _sequentialPostIndex < _posts.Count)
            {
                _index = _sequentialPostIndex;
                var post = _posts[_sequentialPostIndex];
                var provider = _providers.GetRequired(post.SourceId);
                int mediaCount;
                try
                {
                    mediaCount = Math.Max(1, await provider.GetViewerMediaCountOrSingleAsync(
                        post, _loadCancellation?.Token ?? CancellationToken.None) ?? 1);
                }
                catch (OperationCanceledException) when (_loadCancellation?.IsCancellationRequested == true)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _sequentialFailed++;
                    SetStatus($"Could not enumerate {post.SourceId} #{post.Id}: {ex.Message}");
                    await RecordSequentialOutcomeAsync(post, 0, null,
                        GalleryDownloadOutcomeStatus.Failed, ex.Message);
                    _sequentialPostIndex++;
                    if (_sequentialPostIndex < _posts.Count) _index = _sequentialPostIndex;
                    _currentMediaIndex = 0;
                    continue;
                }

                _viewModel.SetMediaCount(mediaCount);
                for (var mediaIndex = _currentMediaIndex; mediaIndex < mediaCount; mediaIndex++)
                {
                    if (!_sequentialMode || _sequentialPaused) break;
                    _currentMediaIndex = mediaIndex;
                    await LoadCurrentAsync();
                    if (!_sequentialMode || _sequentialPaused) break;

                    var loadedMedia = _loadedMedia;
                    if (loadedMedia is not null &&
                        loadedMedia.Post.SourceId == post.SourceId &&
                        loadedMedia.Post.Id == post.Id &&
                        loadedMedia.MediaIndex == mediaIndex)
                    {
                        await SaveCurrentAsync(useDestination: true);
                        if (_lastSaveSucceeded)
                        {
                            _sequentialSaved++;
                            await RecordSequentialOutcomeAsync(post, mediaIndex,
                                _lastSavedPath, loadedMedia.IsSample
                                    ? GalleryDownloadOutcomeStatus.Reduced
                                    : GalleryDownloadOutcomeStatus.Success, null);
                        }
                        else
                        {
                            _sequentialFailed++;
                            await RecordSequentialOutcomeAsync(post, mediaIndex, null,
                                GalleryDownloadOutcomeStatus.Failed, "The verified media could not be saved.");
                        }
                    }
                    else
                    {
                        _sequentialFailed++;
                        await RecordSequentialOutcomeAsync(post, mediaIndex, null,
                            GalleryDownloadOutcomeStatus.Failed, "Media could not be loaded or verified.");
                    }
                    _currentMediaIndex = mediaIndex + 1;
                }

                if (!_sequentialMode || _sequentialPaused) break;
                _sequentialPostIndex++;
                if (_sequentialPostIndex < _posts.Count) _index = _sequentialPostIndex;
                _currentMediaIndex = 0;
            }

            if (_sequentialMode && !_sequentialPaused && _sequentialPostIndex >= _posts.Count)
            {
                _sequentialModeStop();
                SetStatus($"Sequential loading finished · {_sequentialSaved} saved · {_sequentialFailed} failed");
            }
        }
        finally
        {
            _sequentialAdvancing = false;
        }
    }

    private async Task RecordSequentialOutcomeAsync(
        GalleryPost post, int mediaIndex, string? path,
        GalleryDownloadOutcomeStatus status, string? error)
    {
        if (_outcomeJournal is null) return;
        try
        {
            await _outcomeJournal.RecordAsync(post.SourceId, post.Id, mediaIndex,
                status, path, error, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetStatus($"Outcome journal warning: {ex.Message}");
        }
    }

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

    private void SetStatus(string status)
    {
        _status.Text = status;
        _viewModel.SetStatus(status);
    }

    private void UpdateNavigationButtons()
    {
        _previousButton.IsEnabled = !_sequentialMode && !_isSaving && !_viewModel.IsLoading && _viewModel.CanGoPrevious;
        _nextButton.IsEnabled = !_sequentialMode && !_isSaving && !_viewModel.IsLoading && _viewModel.CanGoNext;
    }
}
