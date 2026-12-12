using PictureMobver.App.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Shell;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Imaging;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private void SyncGallerySelectionFromList()
    {
        if (_isSyncingGallerySelection)
            return;
        _isSyncingGallerySelection = true;
        try
        {
            var selected = _view.GalleryResultsList.SelectedItems?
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
            sender is not GalleryPostPreview item || _view.GalleryResultsList.SelectedItems is not { } selectedItems)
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

    private async Task ChooseGalleryDestinationAsync()
    {
        var path = await _pickFolder("Choose gallery download folder");
        if (string.IsNullOrWhiteSpace(path))
            return;
        _galleryDestination = path;
        PersistGalleryDestination(path);
        _view.GalleryDestinationButton.Content =
            Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        _view.XBrowserDestinationLabel.Text = path;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        _view.GalleryStatusLabel.Text =
            $"Download folder indexed · {_localGalleryFileIndex.Count:N0} local images";
    }

    private async Task<bool> EnsureGalleryDestinationAsync()
    {
        if (!string.IsNullOrWhiteSpace(_galleryDestination))
            return true;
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
        var refreshTask = Task.Run(() => _services.LocalGalleryFileIndexFactory.Build(directory));
        _localGalleryIndexRefreshTask = refreshTask;
        try
        {
            var index = await refreshTask;
            // A forced refresh can supersede an earlier build for the same destination.
            if (!ReferenceEquals(_localGalleryIndexRefreshTask, refreshTask) ||
                !string.Equals(_galleryDestination, directory, StringComparison.OrdinalIgnoreCase))
                return;

            var previousLocalPaths = _galleryPosts
                .Select(preview => (Preview: preview, LocalFilePath: preview.LocalFilePath))
                .ToArray();
            _localGalleryFileIndex = index;
            _localGalleryIndexedDirectory = directory;
            foreach (var preview in _galleryPosts)
                ApplyLocalGalleryFile(preview);
            var localAssignmentsChanged = previousLocalPaths.Any(previous =>
                !string.Equals(previous.LocalFilePath, previous.Preview.LocalFilePath,
                    StringComparison.OrdinalIgnoreCase));
            if (reloadThumbnails && localAssignmentsChanged)
                RestartGalleryThumbnailPipeline();
        }
        finally
        {
            if (ReferenceEquals(_localGalleryIndexRefreshTask, refreshTask))
                _localGalleryIndexBuildingDirectory = null;
        }
    }

    private void ApplyLocalGalleryFile(GalleryPostPreview preview)
    {
        if (_localGalleryFileIndex.TryGet(preview.Post.SourceId, preview.Post.Id, out var file))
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
        _downloadAllPresenter.RemoveExistingTarget(stem);
        _downloadAllPresenter.RemoveExistingTarget(stem + GalleryFileNaming.SampleSuffix);
        preview.SetLocalFile(null);
        preview.SetDownloadState(GalleryDownloadState.None);
    }

    private void PersistGalleryDestination(string path) =>
        _downloadAllPresenter.SetDestination(path);

    private async Task ShowGalleryPostAsync()
    {
        if (_view.GalleryResultsList.SelectedItem is not GalleryPostPreview selected)
            return;
        _galleryThumbnailBitmapCache.Touch(selected);
        var post = selected.Post;
        _view.GallerySelectedPostLabel.Text =
            $"{post.SourceId} · Post #{post.Id}" +
            (post.Rating is null ? string.Empty : $" · Rating {post.Rating}");
        _view.GalleryPreviewDetailsLabel.Text =
            $"{post.DimensionsText} · {post.FileExtension.ToUpperInvariant()} · {post.FileSizeText}";
        RenderGalleryPostTags(post);
        _ = _localTagsPresenter.LoadAsync(selected);
        _view.GalleryPreviewErrorLabel.Text = Strings.Status_GalleryPreviewLoading;
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryPreviewCancellation = new CancellationTokenSource();
        var token = _galleryPreviewCancellation.Token;
        _view.GalleryPreviewImage.Source = null;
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
                        return SkiaPreviewBitmapFactory.Create(SkiaGalleryThumbnailRenderer.DecodePreview(localStream, 1400, 1400));
                    }, token);
                    if (token.IsCancellationRequested)
                    {
                        localBitmap.Dispose();
                        return;
                    }
                    _galleryPreviewBitmap = localBitmap;
                    _view.GalleryPreviewImage.Source = localBitmap;
                    _view.GalleryPreviewErrorLabel.Text = string.Empty;
                    var localInfo = new FileInfo(localPreviewPath);
                    _view.GalleryPreviewDetailsLabel.Text =
                        $"{post.Width?.ToString() ?? localBitmap.PixelSize.Width.ToString("N0")} × {post.Height?.ToString() ?? localBitmap.PixelSize.Height.ToString("N0")} · " +
                        $"{post.FileExtension.ToUpperInvariant()} · {DisplayFormat.Bytes(localInfo.Length)} local {(selected.LocalFileIsSample ? "sample" : "original")}";
                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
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
                    await using var requestPermit =
                        await _galleryQueueViewModel.AcquireProviderRequestAsync(post.SourceId, token);
                    var provider = _galleryProviders.GetRequired(post.SourceId);
                    await using var input = string.Equals(url, post.FileUrl, StringComparison.OrdinalIgnoreCase)
                        ? await provider.OpenViewerReadAsync(post, 0, token)
                        : await provider.OpenReadAsync(mediaUri, token);
                    bytes = await ReadGalleryImageBytesAsync(input, 32 * 1024 * 1024, token);
                    if (LooksLikeHtmlResponse(bytes))
                        throw new InvalidDataException(
                            "The server returned HTML instead of an image (possible hotlink protection or access challenge).");
                    if (bytes.Length <= 512 * 1024)
                        _galleryThumbnailCache.Set(url, bytes, bytes.Length);
                }

                using var memory = new MemoryStream(bytes, writable: false);
                var bitmap = await Task.Run(() =>
                    SkiaPreviewBitmapFactory.Create(SkiaGalleryThumbnailRenderer.DecodePreview(memory, 1600, 1600)), token);
                if (token.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }
                _galleryQueueViewModel.ReportProviderRequestSuccess(post.SourceId);
                _galleryPreviewBitmap = bitmap;
                _view.GalleryPreviewImage.Source = bitmap;
                _view.GalleryPreviewErrorLabel.Text = string.Empty;
                _view.GalleryPreviewDetailsLabel.Text =
                    $"{post.Width?.ToString() ?? "?"} × {post.Height?.ToString() ?? "?"} · {post.FileExtension.ToUpperInvariant()} · {DisplayFormat.Bytes(bytes.LongLength)} actual response · {post.FileSizeText} reported by source";
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (ex is HttpRequestException httpError && IsTransientGalleryHttpFailure(httpError))
                    _galleryQueueViewModel.ReportProviderRequestFailure(post.SourceId,
                        httpError.StatusCode == System.Net.HttpStatusCode.TooManyRequests);
                else if (ex is IOException or InvalidDataException)
                    _galleryQueueViewModel.ReportProviderRequestFailure(post.SourceId);
                lastError = new InvalidDataException($"{post.SourceId} #{post.Id}: {ex.Message}", ex);
            }
        }

        if (!token.IsCancellationRequested)
        {
            var reason = lastError?.Message ?? "No usable image URL";
            _view.GalleryPreviewErrorLabel.Text = string.Format(Strings.Status_GalleryPreviewUnavailable, reason);
            _view.GalleryPreviewDetailsLabel.Text =
                $"{post.SourceId} · #{post.Id} · {post.DimensionsText} · {post.FileExtension.ToUpperInvariant()} · {post.FileSizeText}";
            RenderGalleryPostTags(post);
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_GalleryPreviewFailed, reason);
        }
    }

    private void RenderGalleryPostTags(GalleryPost post)
    {
        _view.GalleryPreviewTagsPanel.Children.Clear();
        foreach (var tag in post.Tags
                     .Where(value => !string.IsNullOrWhiteSpace(value))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var alreadyIncluded = _criteria.IncludedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            var alreadyExcluded = _criteria.ExcludedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);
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
                : alreadyExcluded
                    ? $"Currently excluded: {tag}"
                    : $"Add '{tag}' to included search tags");
            chip.Click += (_, _) =>
            {
                AddGalleryTag(tag);
                RenderGalleryPostTags(post);
            };
            _view.GalleryPreviewTagsPanel.Children.Add(chip);
        }
    }

    private static bool IsTransientGalleryHttpFailure(HttpRequestException exception)
    {
        if (exception.StatusCode is null)
            return true;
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

    private async Task EnqueueSelectedGalleryPostAsync()
    {
        if (_gallerySearchInProgress)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_GalleryWaitForSearch;
            return;
        }
        var selectedPreviews = _view.GalleryResultsList.SelectedItems?.OfType<GalleryPostPreview>().ToArray() ?? [];
        if (selectedPreviews.Length == 0 && _view.GalleryResultsList.SelectedItem is GalleryPostPreview current)
            selectedPreviews = [current];
        if (selectedPreviews.Length == 0)
        {
            _view.GalleryStatusLabel.Text = Strings.Status_GallerySelectPosts;
            return;
        }
        await _queuePresenter.Initialization;
        if (!await EnsureGalleryDestinationAsync())
            return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        foreach (var preview in selectedPreviews)
            ApplyLocalGalleryFile(preview);
        var extensionAllowed = selectedPreviews.Where(preview => IsDownloadExtensionAllowed(preview.Post)).ToArray();
        var ignored = selectedPreviews.Length - extensionAllowed.Length;
        var missing = extensionAllowed.Where(preview => !preview.HasLocalFile)
            .Select(preview => preview.Post).ToArray();
        if (missing.Length == 0)
        {
            _view.GalleryStatusLabel.Text =
                $"No new downloads · {selectedPreviews.Length - ignored - missing.Length:N0} already local · {ignored:N0} ignored by extension filter";
            return;
        }
        var added = await _galleryQueueViewModel.EnqueueAsync(missing, _galleryDestination!);
        _queuePresenter.Refresh();
        _view.GalleryStatusLabel.Text =
            $"Queued {added:N0} images · {selectedPreviews.Length - ignored - missing.Length:N0} already local · {ignored:N0} ignored by extension filter";
        await _queuePresenter.ResumeAsync();
    }
}