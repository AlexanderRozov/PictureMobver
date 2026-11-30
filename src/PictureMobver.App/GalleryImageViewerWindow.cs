using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

/// <summary>Full-size gallery viewer opened by double-clicking a result tile.</summary>
public sealed class GalleryImageViewerWindow : Window
{
    private readonly GallerySourceProviderRegistry _providers;
    private readonly IReadOnlyList<GalleryPost> _posts;
    private readonly Image _image;
    private readonly TextBlock _title;
    private readonly TextBlock _status;
    private readonly TextBlock _zoomLabel;
    private readonly Slider _zoomSlider;
    private readonly Button _previousButton;
    private readonly Button _nextButton;
    private Bitmap? _bitmap;
    private CancellationTokenSource? _loadCancellation;
    private int _index;
    private double _fitScale = 1;

    public GalleryImageViewerWindow(
        GallerySourceProviderRegistry providers,
        IReadOnlyList<GalleryPost> posts,
        int selectedIndex)
    {
        _providers = providers;
        _posts = posts;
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
        var closeButton = new Button { Content = "Close", MinWidth = 90, MinHeight = 36 };
        _previousButton.Click += async (_, _) => await NavigateAsync(-1);
        _nextButton.Click += async (_, _) => await NavigateAsync(1);
        saveButton.Click += async (_, _) => await SaveCurrentAsync();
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
            var provider = _providers.GetRequired(post.SourceId);
            var candidates = new List<Uri> { new(post.FileUrl, UriKind.Absolute) };
            Exception? lastError = null;
            MemoryStream? loadedMemory = null;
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

            if (loadedMemory is null)
                throw lastError ?? new HttpRequestException("No usable original media URL was found.");
            using var memory = loadedMemory;

            memory.Position = 0;
            var bitmap = new Bitmap(memory);
            if (token.IsCancellationRequested) { bitmap.Dispose(); return; }
            _bitmap = bitmap;
            _image.Source = bitmap;
            _fitScale = Math.Min(1d, Math.Min((Width - 70) / Math.Max(1, bitmap.PixelSize.Width), (Height - 190) / Math.Max(1, bitmap.PixelSize.Height)));
            _zoomSlider.Value = 100;
            ApplyZoom();
            _status.Text = $"{bitmap.PixelSize.Width:N0} × {bitmap.PixelSize.Height:N0} · {memory.Length / 1024d / 1024d:N1} MB · {_index + 1}/{_posts.Count}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                _status.Text = $"Could not load original: {ex.Message}";
        }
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
