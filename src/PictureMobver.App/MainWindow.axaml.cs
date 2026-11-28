using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using PictureMobver.Core;
using SkiaSharp;

namespace PictureMobver.App;

public sealed partial class MainWindow : Window
{
    private readonly ImageCatalog _catalog = new();
    private readonly FileSortService _sorter = new();
    private readonly ObservableCollection<ImageFile> _images = [];
    private readonly List<SortDestination> _destinations = [];
    private readonly Stack<SortOperation> _undo = new();
    private WriteableBitmap? _bitmap;
    private string? _source;
    private int _index;

    public MainWindow()
    {
        InitializeComponent();
        ImageList.ItemsSource = _images;
        OpenSourceButton.Click += async (_, _) => await ChooseSource();
        RescanButton.Click += async (_, _) => await Scan();
        AddDestinationButton.Click += async (_, _) => await AddDestination();
        PreviousButton.Click += (_, _) => Navigate(-1);
        SkipButton.Click += (_, _) => Navigate(1);
        UndoButton.Click += (_, _) => Undo();
        ImageList.SelectionChanged += async (_, _) => { if (ImageList.SelectedIndex >= 0) { _index = ImageList.SelectedIndex; await ShowImage(); } };
        UpdateControls();
    }

    private async Task ChooseSource()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose source folder" });
        var path = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        _source = path;
        SourceLabel.Text = path;
        await Scan();
    }

    private async Task AddDestination()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose destination folder" });
        var path = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path) || _destinations.Any(d => string.Equals(d.DirectoryPath, path, StringComparison.OrdinalIgnoreCase))) return;
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var destination = new SortDestination(string.IsNullOrEmpty(name) ? path : name, path);
        _destinations.Add(destination);
        var button = new Button { Content = destination.Name, MinHeight = 44, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        button.Click += (_, _) => SortCurrent(destination);
        DestinationButtons.Children.Add(button);
        StatusLabel.Text = $"Added {path}";
    }

    private async Task Scan()
    {
        if (_source is null) return;
        try
        {
            StatusLabel.Text = "Scanning…";
            OpenSourceButton.IsEnabled = RescanButton.IsEnabled = false;
            var found = await _catalog.ScanAsync(_source);
            _images.Clear();
            foreach (var item in found) _images.Add(item);
            _index = 0;
            QueueLabel.Text = $"{_images.Count:N0} images";
            if (_images.Count > 0) { ImageList.SelectedIndex = 0; await ShowImage(); } else ClearPreview();
            StatusLabel.Text = $"Found {_images.Count:N0} images";
        }
        catch (Exception ex) { StatusLabel.Text = ex.Message; }
        finally { OpenSourceButton.IsEnabled = RescanButton.IsEnabled = true; UpdateControls(); }
    }

    private void SortCurrent(SortDestination destination)
    {
        if (_images.Count == 0 || _index >= _images.Count) return;
        var item = _images[_index];
        try
        {
            var mode = ModeComboBox.SelectedIndex == 1 ? SortMode.Copy : SortMode.Move;
            _undo.Push(_sorter.Sort(item.FullPath, destination.DirectoryPath, mode));
            if (mode == SortMode.Move) { _images.RemoveAt(_index); _index = Math.Min(_index, Math.Max(0, _images.Count - 1)); }
            else _index++;
            QueueLabel.Text = $"{_images.Count:N0} images remaining";
            if (_images.Count == 0) ClearPreview(); else { ImageList.SelectedIndex = _index; _ = ShowImage(); }
            StatusLabel.Text = $"{mode}: {item.FileName} → {destination.Name}";
        }
        catch (Exception ex) { StatusLabel.Text = $"Sort failed: {ex.Message}"; }
        UpdateControls();
    }

    private void Navigate(int delta)
    {
        if (_images.Count == 0) return;
        _index = Math.Clamp(_index + delta, 0, _images.Count - 1);
        ImageList.SelectedIndex = _index;
        _ = ShowImage();
    }

    private void Undo()
    {
        if (!_undo.TryPeek(out var operation)) return;
        try
        {
            _sorter.Undo(operation);
            _undo.Pop();
            if (operation.Mode == SortMode.Move)
            {
                var info = new FileInfo(operation.SourcePath);
                _images.Insert(Math.Clamp(_index, 0, _images.Count), new ImageFile(operation.SourcePath, info.Length, info.LastWriteTimeUtc));
            }
            _index = Math.Clamp(_index, 0, Math.Max(0, _images.Count - 1));
            ImageList.SelectedIndex = _index;
            _ = ShowImage();
            StatusLabel.Text = "Last operation undone";
        }
        catch (Exception ex) { StatusLabel.Text = $"Undo failed: {ex.Message}"; }
        UpdateControls();
    }

    private async Task ShowImage()
    {
        if (_images.Count == 0 || _index < 0 || _index >= _images.Count) { ClearPreview(); return; }
        var item = _images[_index];
        FileInfoLabel.Text = $"{item.FileName} · {item.SizeBytes / 1024d:N0} KB";
        StatusLabel.Text = $"{_index + 1:N0} / {_images.Count:N0}";
        try
        {
            var bitmap = await Task.Run(() => Decode(item.FullPath));
            _bitmap?.Dispose();
            _bitmap = bitmap;
            PreviewImage.Source = bitmap;
        }
        catch (Exception ex) { ClearPreview(); StatusLabel.Text = $"Preview failed: {ex.Message}"; }
        UpdateControls();
    }

    private static WriteableBitmap Decode(string path)
    {
        using var source = SKBitmap.Decode(path) ?? throw new InvalidDataException("Unsupported or damaged image.");
        var result = new WriteableBitmap(new PixelSize(source.Width, source.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var target = result.Lock();
        var row = new byte[source.Width * 4];
        var pixels = source.GetPixels();
        for (var y = 0; y < source.Height; y++)
        {
            Marshal.Copy(IntPtr.Add(pixels, y * source.RowBytes), row, 0, row.Length);
            Marshal.Copy(row, 0, IntPtr.Add(target.Address, y * target.RowBytes), row.Length);
        }
        return result;
    }

    private void ClearPreview() { PreviewImage.Source = null; _bitmap?.Dispose(); _bitmap = null; FileInfoLabel.Text = ""; UpdateControls(); }
    private void UpdateControls()
    {
        PreviousButton.IsEnabled = _images.Count > 0 && _index > 0;
        SkipButton.IsEnabled = _images.Count > 0 && _index < _images.Count - 1;
        UndoButton.IsEnabled = _undo.Count > 0;
    }
    protected override void OnClosed(EventArgs e) { _bitmap?.Dispose(); base.OnClosed(e); }
}
