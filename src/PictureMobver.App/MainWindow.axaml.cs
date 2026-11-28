using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Net.Http;
using PictureMobver.Infrastructure.Downloads;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PictureMobver.Core;
using PictureMobver.Application.Catalog;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;
using PictureMobver.Core.Abstractions;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.App;

public sealed partial class MainWindow : Window
{
    private const int ScanBatchSize = 128;
    private readonly LocalFolderImageSourceProvider _sourceProvider = new();
    private readonly StreamImageCatalog _catalog;
    private readonly IImagePreviewProvider _previewProvider;
    private readonly FileSortService _sorter = new();
    private readonly ObservableCollection<ImageFile> _images = [];
    private readonly List<SortDestination> _destinations = [];
    private readonly List<Button> _destinationButtons = [];
    private SortDestination? _activeDestination;
    private readonly Stack<SortOperation> _undo = new();
    private WriteableBitmap? _bitmap;
    private Bitmap? _galleryPreviewBitmap;
    private readonly Task _galleryQueueInitialization;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _previewCancellation;
    private string? _source;
    private string? _activeSourceId;
    private int _index;
    private bool _sortInProgress;
    private readonly DanbooruGalleryProvider _danbooruProvider = new();
    private readonly GallerySourceProviderRegistry _galleryProviders;
    private readonly GalleryDownloadQueue _galleryQueue = new();
    private readonly ObservableCollection<GalleryPost> _galleryPosts = [];
    private readonly HttpClient _galleryPreviewClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private CancellationTokenSource? _galleryPreviewCancellation;
    private CancellationTokenSource? _galleryDownloadCancellation;
    private string? _galleryDestination;
    private int _galleryPage = 1;
    private bool _galleryHasMore;
    private bool _gallerySearchInProgress;

    public MainWindow()
    {
        InitializeComponent();
        _catalog = new StreamImageCatalog(new ImageSourceProviderRegistry([_sourceProvider]));
        _galleryProviders = new GallerySourceProviderRegistry([_danbooruProvider]);
        _previewProvider = new CachedImagePreviewProvider(new SkiaImagePreviewProvider(_sourceProvider, maxConcurrentDecodes: 2));
        ImageList.ItemsSource = _images;
        GalleryResultsList.ItemsSource = _galleryPosts;
        GalleryResultsList.SelectionChanged += async (_, _) => await ShowGalleryPostAsync();
        GallerySearchButton.Click += async (_, _) => await SearchGalleryAsync(true);
        GallerySearchBox.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await SearchGalleryAsync(true); } };
        GalleryNextPageButton.Click += async (_, _) => await SearchGalleryAsync(false);
        GalleryDestinationButton.Click += async (_, _) => await ChooseGalleryDestinationAsync();
        GalleryDownloadCurrentButton.Click += async (_, _) => await EnqueueSelectedGalleryPostAsync();
        GalleryDownloadAllButton.Click += async (_, _) => await EnqueueGalleryResultsAsync();
        GalleryQueuePauseButton.Click += (_, _) => PauseGalleryDownloads();
        GalleryQueueResumeButton.Click += async (_, _) => await ResumeGalleryDownloadsAsync();
        GalleryQueueRetryButton.Click += async (_, _) => await RetryFailedGalleryDownloadsAsync();
        _galleryQueueInitialization = LoadGalleryQueueAsync();
        OpenSourceButton.Click += async (_, _) => await ChooseSource();
        RescanButton.Click += async (_, _) => await Scan();
        AddDestinationButton.Click += async (_, _) => await AddDestination();
        PreviousButton.Click += (_, _) => Navigate(-1);
        SkipButton.Click += (_, _) => Navigate(1);
        UndoButton.Click += async (_, _) => await Undo();
        KeyDown += HandleWindowKeyDown;
        ImageList.SelectionChanged += async (_, _) =>
        {
            if (ImageList.SelectedIndex >= 0 && ImageList.SelectedIndex != _index)
            {
                _index = ImageList.SelectedIndex;
                await ShowImage();
            }
        };
        UpdateControls();
    }

    private async Task LoadGalleryQueueAsync()
    {
        try { await _galleryQueue.LoadAsync(); RefreshGalleryQueueView(); }
        catch (Exception ex) { GalleryStatusLabel.Text = $"Queue restore failed: {ex.Message}"; }
    }

    private async Task SearchGalleryAsync(bool resetPage)
    {
        if (_gallerySearchInProgress) return;
        if (resetPage) _galleryPage = 1;
        _gallerySearchInProgress = true;
        GallerySearchButton.IsEnabled = GalleryNextPageButton.IsEnabled = false;
        GalleryStatusLabel.Text = "Searching Danbooru…";
        try
        {
            var page = await _galleryProviders.GetRequired("danbooru").SearchAsync(
                new GallerySearchRequest(GallerySearchBox.Text?.Trim() ?? string.Empty, _galleryPage, (int)GalleryPageSizeSlider.Value));
            if (resetPage) _galleryPosts.Clear();
            foreach (var post in page.Posts) _galleryPosts.Add(post);
            _galleryHasMore = page.HasMore;
            GalleryStatusLabel.Text = $"Page {_galleryPage} · {page.Posts.Count} posts · {_galleryPosts.Count} loaded";
            if (resetPage && _galleryPosts.Count > 0) GalleryResultsList.SelectedIndex = 0;
            _galleryPage++;
        }
        catch (Exception ex) { GalleryStatusLabel.Text = $"Search failed: {ex.Message}"; }
        finally
        {
            _gallerySearchInProgress = false;
            GallerySearchButton.IsEnabled = true;
            GalleryNextPageButton.IsEnabled = _galleryHasMore;
        }
    }

    private async Task ShowGalleryPostAsync()
    {
        if (GalleryResultsList.SelectedItem is not GalleryPost post) return;
        GalleryMetadataLabel.Text = post.DisplayTitle + (post.Rating is null ? string.Empty : $" · {post.Rating}");
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryPreviewCancellation = new CancellationTokenSource();
        var token = _galleryPreviewCancellation.Token;
        GalleryPreviewImage.Source = null;
        _galleryPreviewBitmap?.Dispose();
        _galleryPreviewBitmap = null;
        try
        {
            var bytes = await _galleryPreviewClient.GetByteArrayAsync(post.PreviewUrl, token);
            if (token.IsCancellationRequested) return;
            await using var stream = new MemoryStream(bytes, writable: false);
            _galleryPreviewBitmap = new Bitmap(stream);
            GalleryPreviewImage.Source = _galleryPreviewBitmap;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { GalleryStatusLabel.Text = $"Preview failed: {ex.Message}"; }
    }

    private async Task ChooseGalleryDestinationAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Choose gallery download folder", AllowMultiple = false });
        var path = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        _galleryDestination = path;
        GalleryDestinationButton.Content = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        GalleryStatusLabel.Text = $"Download folder: {path}";
    }

    private async Task<bool> EnsureGalleryDestinationAsync()
    {
        if (!string.IsNullOrWhiteSpace(_galleryDestination)) return true;
        await ChooseGalleryDestinationAsync();
        return !string.IsNullOrWhiteSpace(_galleryDestination);
    }

    private async Task EnqueueSelectedGalleryPostAsync()
    {
        if (GalleryResultsList.SelectedItem is not GalleryPost post) { GalleryStatusLabel.Text = "Select a gallery post first"; return; }
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        var added = await _galleryQueue.EnqueueAsync([post], _galleryDestination!);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = added == 0 ? "This post is already in the queue" : "Post added to download queue";
        await ResumeGalleryDownloadsAsync();
    }

    private async Task EnqueueGalleryResultsAsync()
    {
        if (_galleryPosts.Count == 0) { GalleryStatusLabel.Text = "Search for posts first"; return; }
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        var added = await _galleryQueue.EnqueueAsync(_galleryPosts, _galleryDestination!);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Added {added} posts to download queue";
        await ResumeGalleryDownloadsAsync();
    }

    private async Task ResumeGalleryDownloadsAsync()
    {
        await _galleryQueueInitialization;
        if (_galleryDownloadCancellation is { IsCancellationRequested: false }) return;
        _galleryDownloadCancellation?.Dispose();
        _galleryDownloadCancellation = new CancellationTokenSource();
        GalleryQueuePauseButton.IsEnabled = true;
        GalleryStatusLabel.Text = "Downloading queued posts…";
        try
        {
            await _galleryQueue.ProcessPendingAsync(_galleryProviders.GetRequired("danbooru"), _galleryDownloadCancellation.Token);
            GalleryStatusLabel.Text = "Download queue completed";
        }
        catch (OperationCanceledException) { GalleryStatusLabel.Text = "Download queue paused"; }
        catch (Exception ex) { GalleryStatusLabel.Text = $"Queue failed: {ex.Message}"; }
        finally { GalleryQueuePauseButton.IsEnabled = false; RefreshGalleryQueueView(); }
    }

    private void PauseGalleryDownloads()
    {
        _galleryDownloadCancellation?.Cancel();
        GalleryStatusLabel.Text = "Pausing download queue…";
    }

    private async Task RetryFailedGalleryDownloadsAsync()
    {
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        var failed = _galleryQueue.Items.Where(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Failed).Select(x => x.Post).ToArray();
        if (failed.Length == 0) { GalleryStatusLabel.Text = "No failed downloads to retry"; return; }
        var added = await _galleryQueue.EnqueueAsync(failed, _galleryDestination!);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Retrying {added} failed posts";
        await ResumeGalleryDownloadsAsync();
    }

    private void RefreshGalleryQueueView()
    {
        GalleryQueueList.ItemsSource = _galleryQueue.Items.OrderByDescending(x => x.AddedAtUtc).Take(250)
            .Select(x => $"{x.SourceId} #{x.PostId} · {x.Status}" +
                (string.IsNullOrWhiteSpace(x.Error) ? string.Empty : $" · {x.Error}")).ToArray();
        var items = _galleryQueue.Items;
        GalleryQueueSummaryLabel.Text =
            $"{items.Count(x => x.Status is global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Pending or global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Downloading)} pending · " +
            $"{items.Count(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Completed)} completed · " +
            $"{items.Count(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Failed)} failed";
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
        button.Click += async (_, _) =>
        {
            SetActiveDestination(destination);
            await SortCurrent(destination);
        };
        _destinationButtons.Add(button);
        DestinationButtons.Children.Add(button);
        if (_activeDestination is null) SetActiveDestination(destination);
        StatusLabel.Text = $"Added {path}";
    }

    private async Task Scan()
    {
        if (_source is null) return;
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _scanCancellation = new CancellationTokenSource();
        var token = _scanCancellation.Token;
        _previewCancellation?.Cancel();
        _images.Clear();
        _index = 0;
        ClearPreview();
        QueueLabel.Text = "Scanning…";
        StatusLabel.Text = "Enumerating images…";
        OpenSourceButton.IsEnabled = RescanButton.IsEnabled = false;
        _activeSourceId = $"local-folder:{Path.GetFullPath(_source)}";
        var request = new ImageSourceRequest(_activeSourceId, _source, Recursive: true);
        var pending = new List<ImageFile>(ScanBatchSize);
        var total = 0;

        try
        {
            await Task.Run(async () =>
            {
                await foreach (var asset in _catalog.ExecuteAsync(request, token).ConfigureAwait(false))
                {
                    pending.Add(new ImageFile(asset.LocalPath!, asset.SizeBytes ?? 0, asset.LastModified?.UtcDateTime ?? DateTime.MinValue));
                    if (pending.Count < ScanBatchSize) continue;
                    var batch = pending.ToArray();
                    pending.Clear();
                    total += batch.Length;
                    await Dispatcher.UIThread.InvokeAsync(() => AppendBatch(batch));
                }

                if (pending.Count > 0)
                {
                    var batch = pending.ToArray();
                    total += batch.Length;
                    await Dispatcher.UIThread.InvokeAsync(() => AppendBatch(batch));
                }
            }, token);

            StatusLabel.Text = $"Scan complete · {total:N0} images";
            QueueLabel.Text = $"{total:N0} images";
        }
        catch (OperationCanceledException) { StatusLabel.Text = "Scan cancelled"; }
        catch (Exception ex) { StatusLabel.Text = $"Scan failed: {ex.Message}"; }
        finally
        {
            OpenSourceButton.IsEnabled = RescanButton.IsEnabled = true;
            UpdateControls();
        }
    }

    private void AppendBatch(IReadOnlyList<ImageFile> batch)
    {
        var wasEmpty = _images.Count == 0;
        foreach (var image in batch) _images.Add(image);
        QueueLabel.Text = $"{_images.Count:N0} images loaded…";
        if (wasEmpty && _images.Count > 0)
        {
            _index = 0;
            ImageList.SelectedIndex = 0;
            _ = ShowImage();
        }
    }

    private async Task SortCurrent(SortDestination destination, SortMode? modeOverride = null)
    {
        if (_images.Count == 0 || _index < 0 || _index >= _images.Count) return;
        if (_sortInProgress) return;
        var item = _images[_index];
        _sortInProgress = true;
        UpdateControls();
        try
        {
            var mode = modeOverride ?? (ModeComboBox.SelectedIndex == 1 ? SortMode.Copy : SortMode.Move);
            var operation = await Task.Run(() => _sorter.Sort(item.FullPath, destination.DirectoryPath, mode));
            _undo.Push(operation);
            _previewCancellation?.Cancel();
            if (mode == SortMode.Move)
            {
                _images.RemoveAt(_index);
                _index = Math.Min(_index, Math.Max(0, _images.Count - 1));
            }
            else _index = Math.Min(_index + 1, _images.Count - 1);

            QueueLabel.Text = $"{_images.Count:N0} images remaining";
            if (_images.Count == 0) ClearPreview();
            else { ImageList.SelectedIndex = _index; _ = ShowImage(); }
            StatusLabel.Text = $"{mode}: {item.FileName} → {destination.Name}";
        }
        catch (Exception ex) { StatusLabel.Text = $"Sort failed: {ex.Message}"; }
        finally { _sortInProgress = false; UpdateControls(); }
    }

    private void SetActiveDestination(SortDestination destination)
    {
        _activeDestination = destination;
        for (var i = 0; i < _destinations.Count && i < _destinationButtons.Count; i++)
        {
            var isActive = ReferenceEquals(_destinations[i], destination);
            _destinationButtons[i].Content = isActive ? $"✓ {_destinations[i].Name}" : _destinations[i].Name;
        }
        StatusLabel.Text = $"Active destination: {destination.Name}";
    }

    private async void HandleWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // Do not steal navigation/editing keys while the user is typing in a control.
        if (SearchBox.IsKeyboardFocusWithin || ModeComboBox.IsKeyboardFocusWithin)
            return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Z)
        {
            e.Handled = true;
            await Undo();
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                e.Handled = true;
                Navigate(-1);
                break;
            case Key.Right:
                e.Handled = true;
                Navigate(1);
                break;
            case Key.C:
                e.Handled = true;
                if (_activeDestination is not null)
                    await SortCurrent(_activeDestination, SortMode.Copy);
                else
                    StatusLabel.Text = "Choose a destination folder first";
                break;
            case Key.M:
                e.Handled = true;
                if (_activeDestination is not null)
                    await SortCurrent(_activeDestination, SortMode.Move);
                else
                    StatusLabel.Text = "Choose a destination folder first";
                break;
            case Key.Enter:
                if (_activeDestination is not null)
                {
                    e.Handled = true;
                    await SortCurrent(_activeDestination);
                }
                break;
        }
    }

    private void Navigate(int delta)
    {
        if (_images.Count == 0) return;
        _index = Math.Clamp(_index + delta, 0, _images.Count - 1);
        ImageList.SelectedIndex = _index;
        _ = ShowImage();
    }

    private async Task Undo()
    {
        if (!_undo.TryPeek(out var operation)) return;
        if (_sortInProgress) return;
        _sortInProgress = true;
        UpdateControls();
        try
        {
            await Task.Run(() => _sorter.Undo(operation));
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
        finally { _sortInProgress = false; UpdateControls(); }
    }

    private async Task ShowImage()
    {
        if (_images.Count == 0 || _index < 0 || _index >= _images.Count) { ClearPreview(); return; }
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = new CancellationTokenSource();
        var token = _previewCancellation.Token;
        var item = _images[_index];
        FileInfoLabel.Text = $"{item.FileName} · {item.SizeBytes / 1024d:N0} KB";
        StatusLabel.Text = $"{_index + 1:N0} / {_images.Count:N0}";

        try
        {
            var asset = new ImageAsset(item.FullPath, _activeSourceId ?? "local-folder:unknown", item.FileName,
                GetContentType(Path.GetExtension(item.FullPath)), item.SizeBytes, item.LastModifiedUtc, LocalPath: item.FullPath);
            var preview = await _previewProvider.LoadAsync(asset, 2560, 1600, token);
            if (token.IsCancellationRequested) return;
            var bitmap = CreateBitmap(preview);
            _bitmap?.Dispose();
            _bitmap = bitmap;
            PreviewImage.Source = bitmap;
            _ = PrefetchAdjacentAsync(_index + 1, token);
            _ = PrefetchAdjacentAsync(_index - 1, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ClearPreview(); StatusLabel.Text = $"Preview failed: {ex.Message}"; }
        UpdateControls();
    }

    private async Task PrefetchAdjacentAsync(int index, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= _images.Count) return;
        var item = _images[index];
        var asset = new ImageAsset(item.FullPath, _activeSourceId ?? "local-folder:unknown", item.FileName,
            GetContentType(Path.GetExtension(item.FullPath)), item.SizeBytes, item.LastModifiedUtc, LocalPath: item.FullPath);
        try { await _previewProvider.LoadAsync(asset, 2560, 1600, cancellationToken); }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (InvalidDataException) { }
    }

    private static WriteableBitmap CreateBitmap(ImagePreview preview)
    {
        var bitmap = new WriteableBitmap(new PixelSize(preview.Width, preview.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var target = bitmap.Lock();
        var copyLength = preview.Width * 4;
        for (var y = 0; y < preview.Height; y++)
            Marshal.Copy(preview.Pixels, y * preview.RowBytes, IntPtr.Add(target.Address, y * target.RowBytes), copyLength);
        return bitmap;
    }

    private static string GetContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", _ => "application/octet-stream"
    };

    private void ClearPreview()
    {
        PreviewImage.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        FileInfoLabel.Text = "";
        UpdateControls();
    }

    private void UpdateControls()
    {
        PreviousButton.IsEnabled = _images.Count > 0 && _index > 0;
        SkipButton.IsEnabled = _images.Count > 0 && _index < _images.Count - 1;
        UndoButton.IsEnabled = _undo.Count > 0 && !_sortInProgress;
        DestinationButtons.IsEnabled = !_sortInProgress;
        ImageList.IsEnabled = !_sortInProgress;
        PreviousButton.IsEnabled &= !_sortInProgress;
        SkipButton.IsEnabled &= !_sortInProgress;
    }

    protected override void OnClosed(EventArgs e)
    {
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryPreviewBitmap?.Dispose();
        _galleryDownloadCancellation?.Cancel();
        _galleryDownloadCancellation?.Dispose();
        _galleryPreviewClient.Dispose();
        _danbooruProvider.Dispose();
        _bitmap?.Dispose();
        base.OnClosed(e);
    }
}
