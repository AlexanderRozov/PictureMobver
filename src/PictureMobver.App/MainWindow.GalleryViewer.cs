using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.App.Features.Duplicates;
using PictureMobver.App.Features.Retouch.Views;
using PictureMobver.Application.Catalog;
using PictureMobver.Application.Sources;
using PictureMobver.Core;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Core.Duplicates;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.Infrastructure.Duplicates;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Text.Json;

namespace PictureMobver.App;

public sealed partial class MainWindow
{
    private async Task StartSequentialGalleryLoadingAsync()
    {
        if (GalleryResultsList.SelectedItem is not GalleryPostPreview selected || _galleryPosts.Count == 0)
        {
            GalleryDownloadAllProgressLabel.Text = "Select a gallery image to choose the starting point.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_galleryDestination) || !Directory.Exists(_galleryDestination))
        {
            await ChooseGalleryDestinationAsync();
            if (string.IsNullOrWhiteSpace(_galleryDestination) || !Directory.Exists(_galleryDestination))
                return;
        }

        var posts = _galleryPosts.Select(item => item.Post).ToArray();
        var index = Array.FindIndex(posts, post =>
            post.SourceId.Equals(selected.Post.SourceId, StringComparison.OrdinalIgnoreCase) &&
            post.Id == selected.Post.Id);
        if (index < 0) return;

        var localFiles = new Dictionary<(string SourceId, long Id), LocalGalleryFile>();
        foreach (var preview in _galleryPosts)
        {
            if (_localGalleryFileIndex.TryGet(preview.Post.SourceId, preview.Post.Id, out var localFile))
                localFiles.TryAdd((preview.Post.SourceId, preview.Post.Id), localFile);
        }
        var format = (GallerySequentialFormatComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Original";
        if (_sequentialGalleryViewer is { } activeViewer)
        {
            activeViewer.Activate();
            return;
        }

        var viewer = new GalleryImageViewerWindow(
            _galleryProviders, posts, index, localFiles, _galleryDestination,
            sequentialMode: true, sequentialFormat: format, mediaFileStore: _mediaFileStore, outcomeJournal: _galleryOutcomeJournal);
        _sequentialGalleryViewer = viewer;
        GallerySequentialButton.IsEnabled = false;
        GallerySequentialStopButton.IsEnabled = true;
        viewer.Closed += (_, _) =>
        {
            if (ReferenceEquals(_sequentialGalleryViewer, viewer))
                _sequentialGalleryViewer = null;
            GallerySequentialButton.IsEnabled = true;
            GallerySequentialStopButton.IsEnabled = false;
        };
        viewer.Show(this);
    }

    private void StopSequentialGalleryLoadingFromPanel()
    {
        _sequentialGalleryViewer?.StopSequentialFromMainPanel();
        GallerySequentialStopButton.IsEnabled = false;
    }

    private async Task OpenGalleryImageViewerAsync()
    {
        if (GalleryResultsList.SelectedItem is not GalleryPostPreview selected || _galleryPosts.Count == 0)
            return;
        _galleryThumbnailBitmapCache.Touch(selected);

        var posts = _galleryPosts.Select(item => item.Post).ToArray();
        var index = Array.FindIndex(posts, post =>
            post.SourceId.Equals(selected.Post.SourceId, StringComparison.OrdinalIgnoreCase) &&
            post.Id == selected.Post.Id);
        if (index < 0) return;

        var localFiles = new Dictionary<(string SourceId, long Id), LocalGalleryFile>();
        foreach (var preview in _galleryPosts)
        {
            if (_localGalleryFileIndex.TryGet(preview.Post.SourceId, preview.Post.Id, out var localFile))
                localFiles.TryAdd((preview.Post.SourceId, preview.Post.Id), localFile);
        }
        var viewer = new GalleryImageViewerWindow(_galleryProviders, posts, index, localFiles, _galleryDestination, mediaFileStore: _mediaFileStore, outcomeJournal: _galleryOutcomeJournal);
        await viewer.ShowDialog(this);
    }

    private void SyncGallerySelectionFromList()
    {
        if (_isSyncingGallerySelection) return;
        _isSyncingGallerySelection = true;
        try
        {
            var selected = GalleryResultsList.SelectedItems?
                .OfType<GalleryPostPreview>()
                .ToHashSet() ?? [];
            foreach (var item in _galleryPosts)
                item.IsSelected = selected.Contains(item);
        }
        finally
        {
            _isSyncingGallerySelection = false;
        }
    }

    private void OnGalleryPostPreviewPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_isSyncingGallerySelection || e.PropertyName != nameof(GalleryPostPreview.IsSelected) ||
            sender is not GalleryPostPreview item || GalleryResultsList.SelectedItems is not { } selectedItems)
            return;

        _isSyncingGallerySelection = true;
        try
        {
            if (item.IsSelected)
            {
                if (!selectedItems.Contains(item))
                    selectedItems.Add(item);
            }
            else if (selectedItems.Contains(item))
            {
                selectedItems.Remove(item);
            }
        }
        finally
        {
            _isSyncingGallerySelection = false;
        }
    }

    private async Task ShowGalleryPostAsync()
    {
        if (GalleryResultsList.SelectedItem is not GalleryPostPreview selected) return;
        _galleryThumbnailBitmapCache.Touch(selected);
        var post = selected.Post;
        GallerySelectedPostLabel.Text = $"{post.SourceId} · Post #{post.Id}" + (post.Rating is null ? string.Empty : $" · Rating {post.Rating}");
        GalleryPreviewDetailsLabel.Text = $"{post.DimensionsText} · {post.FileExtension.ToUpperInvariant()} · {post.FileSizeText}";
        RenderGalleryPostTags(post);
        GalleryPreviewErrorLabel.Text = "Loading preview…";
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryPreviewCancellation = new CancellationTokenSource();
        var token = _galleryPreviewCancellation.Token;
        GalleryPreviewImage.Source = null;
        _galleryPreviewBitmap?.Dispose();
        _galleryPreviewBitmap = null;

        if (selected.LocalFilePath is { } localPreviewPath)
        {
            if (!File.Exists(localPreviewPath))
            {
                InvalidateLocalGalleryFile(selected);
            }
            else
            {
                try
                {
                    var localBitmap = await Task.Run(() =>
                    {
                        using var localStream = File.OpenRead(localPreviewPath);
                        return Bitmap.DecodeToWidth(localStream, 1400);
                    }, token);
                    if (token.IsCancellationRequested) { localBitmap.Dispose(); return; }
                    _galleryPreviewBitmap = localBitmap;
                    GalleryPreviewImage.Source = localBitmap;
                    GalleryPreviewErrorLabel.Text = string.Empty;
                    var localInfo = new FileInfo(localPreviewPath);
                    GalleryPreviewDetailsLabel.Text =
                        $"{post.Width?.ToString() ?? localBitmap.PixelSize.Width.ToString("N0")} × {post.Height?.ToString() ?? localBitmap.PixelSize.Height.ToString("N0")} · " +
                        $"{post.FileExtension.ToUpperInvariant()} · {FormatByteCount(localInfo.Length)} local {(selected.LocalFileIsSample ? "sample" : "original")}";
                    return;
                }
                catch (OperationCanceledException) { return; }
                catch
                {
                    // Fall through to the remote preview if the local file disappeared or cannot be decoded.
                    if (!File.Exists(localPreviewPath))
                        InvalidateLocalGalleryFile(selected);
                }
            }
        }

        var candidates = new[] { post.PreviewUrl, post.FileUrl }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase);
        Exception? lastError = null;
        foreach (var url in candidates)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var mediaUri) ||
                    mediaUri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("The provider returned an invalid or non-HTTPS media URL.");

                byte[] bytes;
                if (_galleryThumbnailCache.TryGet(url, out var cachedBytes))
                {
                    bytes = cachedBytes;
                }
                else
                {
                    await using var requestPermit = await _galleryQueue.AcquireProviderRequestAsync(post.SourceId, token);
                    var provider = _galleryProviders.GetRequired(post.SourceId);
                    await using var input = string.Equals(url, post.FileUrl, StringComparison.OrdinalIgnoreCase)
                        ? await provider.OpenViewerReadAsync(post, token)
                        : await provider.OpenReadAsync(mediaUri, token);
                    bytes = await ReadGalleryImageBytesAsync(input, 32 * 1024 * 1024, token);
                    if (LooksLikeHtmlResponse(bytes))
                        throw new InvalidDataException("The server returned HTML instead of an image (possible hotlink protection or access challenge).");
                    if (bytes.Length <= 512 * 1024)
                        _galleryThumbnailCache.Set(url, bytes, bytes.Length);
                }

                using var memory = new MemoryStream(bytes, writable: false);
                var bitmap = new Bitmap(memory);
                if (token.IsCancellationRequested) { bitmap.Dispose(); return; }
                _galleryQueue.ReportProviderRequestSuccess(post.SourceId);
                _galleryPreviewBitmap = bitmap;
                GalleryPreviewImage.Source = bitmap;
                GalleryPreviewErrorLabel.Text = string.Empty;
                GalleryPreviewDetailsLabel.Text = $"{post.Width?.ToString() ?? "?"} × {post.Height?.ToString() ?? "?"} · {post.FileExtension.ToUpperInvariant()} · {FormatByteCount(bytes.LongLength)} actual response · {post.FileSizeText} reported by source";
                return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (ex is HttpRequestException httpError && IsTransientGalleryHttpFailure(httpError))
                    _galleryQueue.ReportProviderRequestFailure(post.SourceId,
                        httpError.StatusCode == System.Net.HttpStatusCode.TooManyRequests);
                else if (ex is IOException || ex is InvalidDataException)
                    _galleryQueue.ReportProviderRequestFailure(post.SourceId);
                lastError = new InvalidDataException($"{post.SourceId} #{post.Id}: {ex.Message}", ex);
            }
        }

        if (!token.IsCancellationRequested)
        {
            var reason = lastError?.Message ?? "No usable image URL";
            GalleryPreviewErrorLabel.Text = $"Preview unavailable: {reason}";
            GalleryPreviewDetailsLabel.Text = $"{post.SourceId} · #{post.Id} · {post.DimensionsText} · {post.FileExtension.ToUpperInvariant()} · {post.FileSizeText}";
            RenderGalleryPostTags(post);
            GalleryStatusLabel.Text = $"Preview failed: {reason}";
        }
    }

    private void RenderGalleryPostTags(GalleryPost post)
    {
        GalleryPreviewTagsPanel.Children.Clear();
        foreach (var tag in post.Tags
                     .Where(value => !string.IsNullOrWhiteSpace(value))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var alreadyIncluded = _gallerySelectedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            var alreadyExcluded = _galleryExcludedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            var chip = new Button
            {
                Content = tag,
                Padding = new Thickness(7, 3),
                Margin = new Thickness(2),
                MinHeight = 25,
                FontSize = 10,
                Background = new SolidColorBrush(Color.Parse(
                    alreadyIncluded ? "#244A38" : alreadyExcluded ? "#4A292D" : "#303640")),
                Foreground = new SolidColorBrush(Color.Parse(
                    alreadyIncluded ? "#A7E3BC" : alreadyExcluded ? "#F0B8B8" : "#D8DDE7")),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5),
            };
            ToolTip.SetTip(chip, alreadyIncluded
                ? $"Already included: {tag}"
                : alreadyExcluded ? $"Currently excluded: {tag}" : $"Add '{tag}' to included search tags");
            chip.Click += (_, _) =>
            {
                AddGalleryTag(tag);
                RenderGalleryPostTags(post);
            };
            GalleryPreviewTagsPanel.Children.Add(chip);
        }
    }

    private static bool IsTransientGalleryHttpFailure(HttpRequestException exception)
    {
        if (exception.StatusCode is null) return true;
        var statusCode = (int)exception.StatusCode.Value;
        return statusCode is 408 or 429 || statusCode >= 500;
    }

    private static async Task<byte[]> ReadGalleryImageBytesAsync(
        Stream input, int maximumBytes, CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > maximumBytes)
                throw new InvalidDataException($"Image response exceeds {maximumBytes / 1024 / 1024} MB.");
            await memory.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (memory.Length == 0)
            throw new InvalidDataException("The image server returned an empty response.");
        return memory.ToArray();
    }

    private static bool LooksLikeHtmlResponse(byte[] bytes)
    {
        var prefix = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 512))
            .TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return prefix.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("<", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("{", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("[", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ChooseGalleryDestinationAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Choose gallery download folder", AllowMultiple = false });
        var path = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        _galleryDestination = path;
        PersistGalleryDestination(path);
        GalleryDestinationButton.Content = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        XBrowserDestinationLabel.Text = path;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        GalleryStatusLabel.Text = $"Download folder indexed · {_localGalleryFileIndex.Count:N0} local images";
    }

    private async Task<bool> EnsureGalleryDestinationAsync()
    {
        if (!string.IsNullOrWhiteSpace(_galleryDestination)) return true;
        await ChooseGalleryDestinationAsync();
        return !string.IsNullOrWhiteSpace(_galleryDestination);
    }

    private async Task EnsureLocalGalleryFileIndexAsync(bool forceRefresh = false, bool reloadThumbnails = false)
    {
        var directory = _galleryDestination;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return;

        if (!forceRefresh &&
            string.Equals(_localGalleryIndexedDirectory, directory, StringComparison.OrdinalIgnoreCase))
            return;

        if (!forceRefresh &&
            string.Equals(_localGalleryIndexBuildingDirectory, directory, StringComparison.OrdinalIgnoreCase))
        {
            await _localGalleryIndexRefreshTask;
            return;
        }

        _localGalleryIndexBuildingDirectory = directory;
        var refreshTask = Task.Run(() => LocalGalleryFileIndex.Build(directory));
        _localGalleryIndexRefreshTask = refreshTask;
        try
        {
            var index = await refreshTask;
            // A forced refresh can supersede an earlier build for the same destination.
            if (!ReferenceEquals(_localGalleryIndexRefreshTask, refreshTask) ||
                !string.Equals(_galleryDestination, directory, StringComparison.OrdinalIgnoreCase))
                return;

            var previousLocalPaths = _galleryPosts.ToDictionary(
                preview => preview, preview => preview.LocalFilePath);
            _localGalleryFileIndex = index;
            _localGalleryIndexedDirectory = directory;
            foreach (var preview in _galleryPosts)
                ApplyLocalGalleryFile(preview);
            var localAssignmentsChanged = _galleryPosts.Any(preview =>
                !string.Equals(previousLocalPaths[preview], preview.LocalFilePath, StringComparison.OrdinalIgnoreCase));
            if (reloadThumbnails && localAssignmentsChanged)
                RestartGalleryThumbnailPipeline();
        }
        finally
        {
            if (ReferenceEquals(_localGalleryIndexRefreshTask, refreshTask))
                _localGalleryIndexBuildingDirectory = null;
        }
    }

    private void RestartGalleryThumbnailPipeline()
    {
        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailsCancellation?.Dispose();
        _galleryThumbnailsCancellation = new CancellationTokenSource();
        _galleryThumbnailGeneration++;
        _galleryThumbnailBatchLoading = false;
        _galleryThumbnailRestoreLoading = false;
        _galleryThumbnailBitmapCache.Clear();
        foreach (var item in _galleryPosts)
        {
            item.ReleaseThumbnail();
            item.ThumbnailLoaded = false;
            item.ThumbnailFailed = false;
        }

        _galleryThumbnailItems = _galleryPosts.ToArray();
        _galleryThumbnailNextIndex = 0;
        _galleryThumbnailViewportPrioritySeen.Clear();
        _ = LoadNextGalleryThumbnailBatchAsync();
    }

    private void ApplyLocalGalleryFile(GalleryPostPreview preview)
    {
        if (_localGalleryFileIndex.TryGet(
                preview.Post.SourceId, preview.Post.Id, out var file))
        {
            preview.SetLocalFile(file);
            preview.SetDownloadState(
                file.IsSample ? GalleryDownloadState.ReducedQuality : GalleryDownloadState.Done,
                message: file.IsSample ? "Local sample file · original is not present" : "Already downloaded · using local file");
        }
        else
        {
            var hadLocalFile = preview.HasLocalFile;
            preview.SetLocalFile(null);
            if (hadLocalFile)
                preview.SetDownloadState(GalleryDownloadState.None);
        }
    }

    private void InvalidateLocalGalleryFile(GalleryPostPreview preview)
    {
        var stem = $"{preview.Post.SourceId}_{preview.Post.Id}";
        _localGalleryFileIndex.Remove(preview.Post.SourceId, preview.Post.Id);
        _downloadAllExistingTargets?.Remove(stem);
        _downloadAllExistingTargets?.Remove(stem + GalleryFileNaming.SampleSuffix);
        preview.SetLocalFile(null);
        preview.SetDownloadState(GalleryDownloadState.None);
    }

    private async Task EnqueueSelectedGalleryPostAsync()
    {
        if (_gallerySearchInProgress) { GalleryStatusLabel.Text = "Wait until the gallery finishes loading before starting downloads"; return; }
        var selectedPreviews = GalleryResultsList.SelectedItems?.OfType<GalleryPostPreview>().ToArray() ?? [];
        if (selectedPreviews.Length == 0 && GalleryResultsList.SelectedItem is GalleryPostPreview current)
            selectedPreviews = [current];
        if (selectedPreviews.Length == 0) { GalleryStatusLabel.Text = "Select one or more gallery posts"; return; }
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        foreach (var preview in selectedPreviews) ApplyLocalGalleryFile(preview);
        var extensionAllowed = selectedPreviews.Where(preview => IsDownloadExtensionAllowed(preview.Post)).ToArray();
        var ignored = selectedPreviews.Length - extensionAllowed.Length;
        var missing = extensionAllowed.Where(preview => !preview.HasLocalFile).Select(preview => preview.Post).ToArray();
        if (missing.Length == 0)
        {
            GalleryStatusLabel.Text = $"No new downloads · {selectedPreviews.Length - ignored - missing.Length:N0} already local · {ignored:N0} ignored by extension filter";
            return;
        }
        var added = await _galleryQueue.EnqueueAsync(missing, _galleryDestination!);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Queued {added:N0} images · {selectedPreviews.Length - ignored - missing.Length:N0} already local · {ignored:N0} ignored by extension filter";
        await ResumeGalleryDownloadsAsync();
    }
}
