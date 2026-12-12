using Avalonia.Controls;
using PictureMobver.App.Gallery;
using PictureMobver.App.Resources;
using PictureMobver.Application.Gallery;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private async Task StartSequentialGalleryLoadingAsync()
    {
        if (_view.GalleryResultsList.SelectedItem is not GalleryPostPreview selected || _galleryPosts.Count == 0)
        {
            _view.GalleryDownloadAllProgressLabel.Text = Strings.Status_GallerySelectStartPoint;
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
        if (index < 0)
            return;

        var localFiles = new Dictionary<(string SourceId, long Id), LocalGalleryFile>();
        foreach (var preview in _galleryPosts)
        {
            if (_localGalleryFileIndex.TryGet(preview.Post.SourceId, preview.Post.Id, out var localFile))
                localFiles.TryAdd((preview.Post.SourceId, preview.Post.Id), localFile);
        }
        var format = (_view.GallerySequentialFormatComboBox.SelectedItem as ComboBoxItem) is { } item ? (item.Tag ?? item.Content)?.ToString() ?? "Original" : "Original";
        if (_sequentialGalleryViewer is { } activeViewer)
        {
            activeViewer.Activate();
            return;
        }

        var viewer = new GalleryImageViewerWindow(
            _galleryProviders, posts, index, localFiles, _galleryDestination,
            sequentialMode: true, sequentialFormat: format, mediaFileStore: _mediaFileStore,
            viewerMediaCache: _services.CreateViewerMediaCache(),
            logger: _services.ViewerLogger, outcomeRecorder: _outcomeJournal,
            imageConverter: _services.ImageConverter, animationDecoder: _services.AnimationDecoder,
            imageFilePreviewDecoder: _services.ImageFilePreviewDecoder);
        _sequentialGalleryViewer = viewer;
        _view.GallerySequentialButton.IsEnabled = false;
        _view.GallerySequentialStopButton.IsEnabled = true;
        viewer.Closed += (_, _) =>
        {
            if (ReferenceEquals(_sequentialGalleryViewer, viewer))
                _sequentialGalleryViewer = null;
            _view.GallerySequentialButton.IsEnabled = true;
            _view.GallerySequentialStopButton.IsEnabled = false;
        };
        viewer.Show(_owner);
    }

    private async Task StopSequentialGalleryLoadingFromPanelAsync()
    {
        if (_sequentialGalleryViewer is { } viewer)
            await viewer.StopSequentialFromMainPanelAsync();
        _view.GallerySequentialStopButton.IsEnabled = false;
    }

    private async Task OpenGalleryImageViewerAsync()
    {
        if (_view.GalleryResultsList.SelectedItem is not GalleryPostPreview selected || _galleryPosts.Count == 0)
            return;
        _galleryThumbnailBitmapCache.Touch(selected);

        var posts = _galleryPosts.Select(item => item.Post).ToArray();
        var index = Array.FindIndex(posts, post =>
            post.SourceId.Equals(selected.Post.SourceId, StringComparison.OrdinalIgnoreCase) &&
            post.Id == selected.Post.Id);
        if (index < 0)
            return;

        var localFiles = new Dictionary<(string SourceId, long Id), LocalGalleryFile>();
        foreach (var preview in _galleryPosts)
        {
            if (_localGalleryFileIndex.TryGet(preview.Post.SourceId, preview.Post.Id, out var localFile))
                localFiles.TryAdd((preview.Post.SourceId, preview.Post.Id), localFile);
        }
        var viewer = new GalleryImageViewerWindow(_galleryProviders, posts, index, localFiles, _galleryDestination,
            mediaFileStore: _mediaFileStore, viewerMediaCache: _services.CreateViewerMediaCache(),
            logger: _services.ViewerLogger, outcomeRecorder: _outcomeJournal,
            imageConverter: _services.ImageConverter, animationDecoder: _services.AnimationDecoder,
            imageFilePreviewDecoder: _services.ImageFilePreviewDecoder);
        await viewer.ShowDialog(_owner);
    }
}
