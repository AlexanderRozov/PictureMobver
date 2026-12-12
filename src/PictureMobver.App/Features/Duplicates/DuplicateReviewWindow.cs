using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Microsoft.VisualBasic.FileIO;
using PictureMobver.Core.Duplicates;
using PictureMobver.Application.Imaging;
using SkiaSharp;

namespace PictureMobver.App.Features.Duplicates;

/// <summary>
/// Manual review surface for one duplicate group. Files are never changed on open.
/// A file is sent to the OS recycle bin only after explicit selection and confirmation.
/// </summary>
public sealed class DuplicateReviewWindow : Window
{
    private readonly StackPanel _cards = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 14 };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly List<(DuplicateFileRecord File, CheckBox Remove, Border Card)> _items = [];
    private readonly IDuplicateIndexRepository _repository;

    public DuplicateReviewWindow(DuplicateGroup group, IDuplicateIndexRepository repository)
    {
        ArgumentNullException.ThrowIfNull(group);
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        Title = $"Review {group.Kind} duplicates";
        Width = 1040;
        Height = 760;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Avalonia.Media.Brushes.Black;

        var root = new StackPanel { Margin = new Thickness(18), Spacing = 12 };
        root.Children.Add(new TextBlock
        {
            Text = $"{group.Kind.ToString().ToUpperInvariant()} DUPLICATES · {group.Files.Count} FILES",
            FontSize = 18,
            FontWeight = Avalonia.Media.FontWeight.Bold
        });
        root.Children.Add(new TextBlock
        {
            Text = "Inspect every image below. Mark only the copies you want to remove; one file must remain in the group. Removal sends files to the Windows Recycle Bin.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Foreground = Avalonia.Media.Brushes.LightGray
        });

        var gallery = new ScrollViewer
        {
            Content = _cards,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Height = 560
        };
        root.Children.Add(gallery);

        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        var recycleButton = new Button { Content = "Move selected to Recycle Bin", MinWidth = 220 };
        var closeButton = new Button { Content = "Close", MinWidth = 90 };
        recycleButton.Click += async (_, _) => await MoveSelectedToRecycleBinAsync();
        closeButton.Click += (_, _) => Close();
        actions.Children.Add(recycleButton);
        actions.Children.Add(closeButton);
        root.Children.Add(actions);
        root.Children.Add(_status);
        Content = new ScrollViewer { Content = root };

        foreach (var file in group.Files)
            AddFileCard(file);
    }

    private void AddFileCard(DuplicateFileRecord file)
    {
        var remove = new CheckBox
        {
            Content = "Mark for removal",
            IsChecked = false,
            Margin = new Thickness(0, 6, 0, 0)
        };
        var content = new StackPanel { Spacing = 5 };
        content.Children.Add(CreateThumbnail(file.FullPath));
        content.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(file.FullPath),
            FontWeight = Avalonia.Media.FontWeight.Bold,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 220
        });
        content.Children.Add(new TextBlock
        {
            Text = $"{file.Width} × {file.Height} · {FormatBytes(file.SizeBytes)} · {file.Format}",
            Foreground = Avalonia.Media.Brushes.LightGray,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = file.FullPath,
            FontSize = 10,
            Foreground = Avalonia.Media.Brushes.Gray,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 220
        });
        content.Children.Add(remove);

        var card = new Border
        {
            Width = 250,
            Padding = new Thickness(10),
            Margin = new Thickness(2),
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#202329")),
            CornerRadius = new CornerRadius(6),
            Child = content
        };
        _cards.Children.Add(card);
        _items.Add((file, remove, card));
    }

    private static Control CreateThumbnail(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path)
                ?? throw new InvalidDataException("Unsupported image.");
            var sourceInfo = codec.Info;
            if (sourceInfo.Width <= 0 || sourceInfo.Height <= 0 ||
                sourceInfo.Width > ImageDecodeLimits.MaximumImageDimension ||
                sourceInfo.Height > ImageDecodeLimits.MaximumImageDimension)
                throw new InvalidDataException("Image dimensions exceed the 10000px safety limit.");

            var decodedBytes = (long)sourceInfo.Width * sourceInfo.Height * 4;
            var peakDecodedBytes = codec.EncodedOrigin == SKEncodedOrigin.TopLeft
                ? decodedBytes
                : checked(decodedBytes * 2);
            if (peakDecodedBytes > ImageDecodeLimits.MaximumDecodedImageBytes)
                throw new InvalidDataException(
                    $"Image exceeds the {ImageDecodeLimits.MaximumImageDimension} × {ImageDecodeLimits.MaximumImageDimension} dimension or 128 MiB decoded working-set limit.");
            using var decoded = SKBitmap.Decode(path)
                ?? throw new InvalidDataException("Skia could not decode the image.");
            using var oriented = ApplyOrientation(
                decoded, codec?.EncodedOrigin ?? SKEncodedOrigin.TopLeft);

            var maxDimension = 220;
            var scale = Math.Min(1d, (double)maxDimension / Math.Max(oriented.Width, oriented.Height));
            var width = Math.Max(1, (int)Math.Round(oriented.Width * scale));
            var height = Math.Max(1, (int)Math.Round(oriented.Height * scale));
            using var thumbnail = oriented.Resize(
                new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            if (thumbnail is null)
                throw new InvalidDataException("Could not create thumbnail.");

            using var image = SKImage.FromBitmap(thumbnail);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 85);
            using var stream = new MemoryStream(encoded.ToArray());
            var bitmap = new Bitmap(stream);
            return new Image
            {
                Source = bitmap,
                Width = width,
                Height = height,
                Stretch = Avalonia.Media.Stretch.Uniform,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           InvalidDataException or ArgumentException)
        {
            return new Border
            {
                Width = 220,
                Height = 140,
                Background = Avalonia.Media.Brushes.DimGray,
                Child = new TextBlock
                {
                    Text = $"Preview unavailable\n{exception.Message}",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
                }
            };
        }
    }

    private async Task MoveSelectedToRecycleBinAsync()
    {
        var selected = _items.Where(item => item.Remove.IsChecked == true).ToArray();
        if (selected.Length == 0)
        {
            _status.Text = "Select at least one file first.";
            return;
        }

        var selectedPaths = selected.Select(item => item.File.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remainingExisting = _items.Count(item =>
            !selectedPaths.Contains(item.File.FullPath) && File.Exists(item.File.FullPath));
        if (remainingExisting < 1)
        {
            _status.Text = "Safety rule: at least one existing file from this duplicate group must remain.";
            return;
        }

        var names = string.Join(Environment.NewLine, selected.Select(item => Path.GetFileName(item.File.FullPath)));
        var buttonPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8
        };
        var cancelButton = new Button { Content = "Cancel", MinWidth = 90 };
        var confirmButton = new Button { Content = "Move to Recycle Bin", MinWidth = 170 };
        buttonPanel.Children.Add(cancelButton);
        buttonPanel.Children.Add(confirmButton);

        var confirmation = new Window
        {
            Title = "Confirm file removal",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Avalonia.Media.Brushes.Black,
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Move {selected.Length} selected file(s) to the Windows Recycle Bin? This is not a permanent delete.",
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = names,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                        Foreground = Avalonia.Media.Brushes.LightGray
                    },
                    buttonPanel
                }
            }
        };
        cancelButton.Click += (_, _) => confirmation.Close(false);
        confirmButton.Click += (_, _) => confirmation.Close(true);

        var confirmed = await confirmation.ShowDialog<bool>(this);
        if (!confirmed) return;

        var moved = 0;
        var errors = new List<string>();
        foreach (var item in selected)
        {
            try
            {
                var currentInfo = new FileInfo(item.File.FullPath);
                if (!currentInfo.Exists)
                    throw new FileNotFoundException("File no longer exists.", item.File.FullPath);
                if (currentInfo.Length != item.File.SizeBytes ||
                    currentInfo.LastWriteTimeUtc != item.File.LastWriteTimeUtc)
                    throw new IOException("File changed after the scan. Run a new scan before removing it.");

                FileSystem.DeleteFile(
                    item.File.FullPath,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin);
                moved++;
                _cards.Children.Remove(item.Card);
                _items.Remove(item);
            }
            catch (Exception exception)
            {
                errors.Add($"{Path.GetFileName(item.File.FullPath)}: {exception.Message}");
            }
        }

        if (moved > 0)
        {
            try
            {
                await _repository.ClearLastCompletedScanAsync();
            }
            catch (Exception exception)
            {
                errors.Add($"Could not invalidate saved scan results: {exception.Message}");
            }
        }

        _status.Text = $"Moved to Recycle Bin: {moved}. Failed: {errors.Count}." +
                       (errors.Count == 0 ? string.Empty : " " + string.Join(" | ", errors));
    }


    private static SKBitmap ApplyOrientation(SKBitmap source, SKEncodedOrigin origin)
    {
        var swapsDimensions = origin is SKEncodedOrigin.LeftTop or
            SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var width = swapsDimensions ? source.Height : source.Width;
        var height = swapsDimensions ? source.Width : source.Height;
        var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            var matrix = origin switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, source.Width, 0, 1, 0, 0, 0, 1),
                SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, source.Width, 0, -1, source.Height, 0, 0, 1),
                SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, source.Height, 0, 0, 1),
                SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightTop => new SKMatrix(0, -1, source.Height, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, source.Height, -1, 0, source.Width, 0, 0, 1),
                SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, source.Width, 0, 0, 1),
                _ => SKMatrix.CreateIdentity()
            };
            using var canvas = new SKCanvas(result);
            canvas.Clear(SKColors.Transparent);
            canvas.SetMatrix(matrix);
            canvas.DrawBitmap(source, 0, 0);
            canvas.Flush();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:N1} {units[unit]}";
    }
}
