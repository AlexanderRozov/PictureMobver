using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Imaging;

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
    private int _index;
    private double _fitScale = 1;

    public GalleryImageViewerWindow(
        GallerySourceProviderRegistry providers,
        IReadOnlyList<GalleryPost> posts,
        int selectedIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile>? localFiles = null)
    {
        _providers = providers;
        _posts = posts;
        _localFiles = localFiles ?? new Dictionary<(string SourceId, long Id), LocalGalleryFile>();
        _index = Math.Clamp(selectedIndex, 0, Math.Max(0, posts.Count - 1));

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
        _zoomLabel = new TextBlock { Text = "100%", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AAB0BC")), VerticalAlignment = VerticalAlignment.Center };
        _zoomSlider = new Slider { Minimum = 10, Maximum = 300, Value = 100, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        _zoomSlider.ValueChanged += (_, _) => ApplyZoom();

        _previousButton = new Button { Content = "← Previous", MinWidth = 100, MinHeight = 36 };
        _nextButton = new Button { Content = "Next →", MinWidth = 100, MinHeight = 36 };
        var saveButton = new Button { Content = "Save image", MinWidth = 110, MinHeight = 36 };
        _animationButton = new Button { Content = "Play animation", MinWidth = 120, MinHeight = 36, IsEnabled = false };
        var closeButton = new Button { Content = "Close", MinWidth = 90, MinHeight = 36 };
        _previousButton.Click += async (_, _) => await NavigateAsync(-1);
        _nextButton.Click += async (_, _) => await NavigateAsync(1);
        saveButton.Click += async (_, _) => await SaveCurrentAsync();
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
        footer.Children.Add(saveButton);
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

        Opened += async (_, _) => await LoadCurrentAsync();
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Left)
            {
                e.Handled = true;
                await NavigateAsync(-1);
            }
            else if (e.Key == Key.Right)
            {
                e.Handled = true;
                await NavigateAsync(1);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                await SaveCurrentAsync();
            }
        };
        Closed += (_, _) =>
        {
            StopAnimation();
            _loadCancellation?.Cancel();
            _loadCancellation?.Dispose();
            _bitmap?.Dispose();
            _bitmap = null;
        };
        UpdateNavigationButtons();
    }

    private async Task NavigateAsync(int delta)
    {
        var next = _index + delta;
        if (next < 0 || next >= _posts.Count) return;
        _index = next;
        await LoadCurrentAsync();
    }

    private async Task LoadCurrentAsync()
    {
        if (_posts.Count == 0) return;
        StopAnimation();
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = new CancellationTokenSource();
        var token = _loadCancellation.Token;
        var post = _posts[_index];

        _image.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        _title.Text = $"{post.SourceId} · #{post.Id} · {post.DimensionsText} · {post.FileExtension}";
        _status.Text = $"Loading original {_index + 1}/{_posts.Count}…";
        UpdateNavigationButtons();

        try
        {
            Exception? lastError = null;
            MemoryStream? loadedMemory = null;
            var loadedFromLocal = false;
            if (_localFiles.TryGetValue((post.SourceId, post.Id), out var localFile) &&
                File.Exists(localFile.Path))
            {
                try
                {
                    var localInfo = new FileInfo(localFile.Path);
                    if (localInfo.Length > 512L * 1024 * 1024)
                        throw new InvalidDataException("The local image exceeds the 512 MB viewer limit.");

                    var localBytes = await File.ReadAllBytesAsync(localFile.Path, token);
                    loadedMemory = new MemoryStream(
                        localBytes, 0, localBytes.Length, writable: false, publiclyVisible: true);
                    loadedFromLocal = true;
                    _status.Text = $"Opening local {(localFile.IsSample ? "sample" : "original")} · {_index + 1}/{_posts.Count}";
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // If the indexed file was removed or damaged, fall back to the provider URL.
                    lastError = ex;
                }
            }

            if (loadedMemory is null)
            {
                var provider = _providers.GetRequired(post.SourceId);
                var candidates = new List<Uri> { new(post.FileUrl, UriKind.Absolute) };
                var resolvedAlternates = false;
                for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        await using var source = await provider.OpenReadAsync(candidates[candidateIndex], token);
                        var candidateMemory = new MemoryStream();
                        var buffer = new byte[128 * 1024];
                        int read;
                        while ((read = await source.ReadAsync(buffer, token)) > 0)
                        {
                            if (candidateMemory.Length + read > 512L * 1024 * 1024)
                            {
                                candidateMemory.Dispose();
                                throw new InvalidDataException("The original image exceeds the 512 MB viewer limit.");
                            }
                            await candidateMemory.WriteAsync(buffer.AsMemory(0, read), token);
                        }
                        loadedMemory = candidateMemory;
                        break;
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

            if (loadedMemory is null)
                throw lastError ?? new HttpRequestException("No usable original media URL was found.");
            using var memory = loadedMemory;
            if (!memory.TryGetBuffer(out var encodedSegment) || encodedSegment.Array is null)
                throw new InvalidDataException("The viewer could not access the downloaded image buffer.");
            var encodedBytes = encodedSegment.Array;
            var encodedLength = checked((int)memory.Length);
            var extension = post.FileExtension.TrimStart('.');
            var isGifOrWebp = extension.Equals("gif", StringComparison.OrdinalIgnoreCase) ||
                              extension.Equals("webp", StringComparison.OrdinalIgnoreCase);
            AnimatedImageMetadata? animationMetadata = null;
            if (isGifOrWebp)
            {
                try
                {
                    animationMetadata = await Task.Run(
                        () => AnimatedImageDecoder.TryGetMetadata(encodedBytes, encodedLength), token);
                }
                catch (InvalidDataException)
                {
                    // Keep the regular Avalonia image path as a fallback for GIF/WebP variants
                    // that the installed Skia codec cannot inspect as animations.
                }
            }
            var isSupportedAnimation = animationMetadata is not null &&
                (animationMetadata.Format.Equals("Gif", StringComparison.OrdinalIgnoreCase) ||
                 animationMetadata.Format.Equals("Webp", StringComparison.OrdinalIgnoreCase));

            Bitmap bitmap;
            if (isSupportedAnimation)
            {
                _animationEncodedBytes = encodedBytes;
                _animationEncodedLength = encodedLength;
                _animationFrameDurations = animationMetadata!.Frames
                    .Select(frame => frame.DurationMilliseconds)
                    .ToArray();
                _animationRepeatCount = animationMetadata.RepetitionCount;
                _animationFormat = animationMetadata.Format;
                var firstFramePng = await Task.Run(
                    () => AnimatedImageDecoder.DecodeFrameToPng(encodedBytes, encodedLength, 0), token);
                using var firstFrameStream = new MemoryStream(firstFramePng, writable: false);
                bitmap = new Bitmap(firstFrameStream);
            }
            else
            {
                memory.Position = 0;
                bitmap = new Bitmap(memory);
            }

            if (token.IsCancellationRequested) { bitmap.Dispose(); return; }
            _bitmap = bitmap;
            _image.Source = bitmap;
            _fitScale = Math.Min(1d, Math.Min((Width - 70) / Math.Max(1, bitmap.PixelSize.Width), (Height - 190) / Math.Max(1, bitmap.PixelSize.Height)));
            _zoomSlider.Value = 100;
            ApplyZoom();
            var localSuffix = loadedFromLocal
                ? _localFiles.TryGetValue((post.SourceId, post.Id), out var openedLocalFile) && openedLocalFile.IsSample
                    ? " · local sample"
                    : " · local original"
                : string.Empty;
            _status.Text = isSupportedAnimation
                ? $"{bitmap.PixelSize.Width:N0} × {bitmap.PixelSize.Height:N0} · {_animationFormat} · {_animationFrameDurations.Length} frames · {memory.Length / 1024d / 1024d:N1} MB · {_index + 1}/{_posts.Count}{localSuffix}"
                : $"{bitmap.PixelSize.Width:N0} × {bitmap.PixelSize.Height:N0} · {memory.Length / 1024d / 1024d:N1} MB · {_index + 1}/{_posts.Count}{localSuffix}";

            if (isSupportedAnimation)
            {
                _animationButton.IsEnabled = true;
                StartAnimation();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                _status.Text = $"Could not load original: {ex.Message}";
        }
    }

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
            _status.Text = $"Animation playback stopped: {ex.Message}";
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

    private async Task SaveCurrentAsync()
    {
        if (_posts.Count == 0) return;
        var post = _posts[_index];
        var extension = NormalizeExtension(post.FileExtension);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save original image",
            SuggestedFileName = $"{post.SourceId}_{post.Id}{extension}",
            DefaultExtension = extension.TrimStart('.'),
            FileTypeChoices =
            [
                new FilePickerFileType("Image files")
                {
                    Patterns = ["*.jpg", "*.jpeg", "*.png", "*.gif", "*.webp", "*.avif", "*.bmp", "*.tif", "*.tiff"]
                }
            ]
        });
        if (file is null) return;

        _status.Text = "Saving original…";
        try
        {
            var provider = _providers.GetRequired(post.SourceId);
            var candidates = new List<Uri> { new(post.FileUrl, UriKind.Absolute) };
            Exception? lastError = null;
            var saved = false;
            var resolvedAlternates = false;
            for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
            {
                try
                {
                    await using var input = await provider.OpenReadAsync(candidates[candidateIndex]);
                    await using var output = await file.OpenWriteAsync();
                    await input.CopyToAsync(output, 128 * 1024);
                    saved = true;
                    break;
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    lastError = ex;
                    if (!resolvedAlternates)
                    {
                        resolvedAlternates = true;
                        candidates.AddRange(await provider.ResolveOriginalMediaUrlsAsync(post));
                    }
                }
            }
            if (!saved) throw lastError ?? new HttpRequestException("No usable original media URL was found.");
            _status.Text = $"Saved: {file.Name}";
        }
        catch (Exception ex)
        {
            _status.Text = $"Save failed: {ex.Message}";
        }
    }

    private static string NormalizeExtension(string? extension)
    {
        var value = extension?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!value.StartsWith(".", StringComparison.Ordinal)) value = "." + value;
        return value.Length is >= 2 and <= 12 && value[1..].All(char.IsAsciiLetterOrDigit) ? value : ".jpg";
    }

    private void UpdateNavigationButtons()
    {
        _previousButton.IsEnabled = _index > 0;
        _nextButton.IsEnabled = _index < _posts.Count - 1;
    }
}
