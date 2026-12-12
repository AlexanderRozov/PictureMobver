using PictureMobver.App.Resources;
using Avalonia;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private void ToggleGalleryLoadingPause()
    {
        if (_galleryLoadingPauseGate.IsPaused)
        {
            _galleryLoadingPauseGate.Resume();
            _view.GalleryStatusLabel.Text = Strings.Status_GalleryResumeLoading;
        }
        else
        {
            _galleryLoadingPauseGate.Pause();
            _view.GalleryStatusLabel.Text =
                "Gallery loading paused · current page/batch will finish, then workers wait";
        }

        SaveGalleryBrowserState();
        UpdateGalleryLoadingPauseButton();
    }

    private void UpdateGalleryLoadingPauseButton()
    {
        if (_view.GalleryLoadingPauseButton is null)
            return;
        var isActive = _gallerySearchInProgress || _galleryThumbnailBatchLoading ||
                       _galleryThumbnailRestoreLoading;
        _view.GalleryLoadingPauseButton.IsEnabled = isActive || _galleryLoadingPauseGate.IsPaused;
        _view.GalleryLoadingPauseButton.Content = _galleryLoadingPauseGate.IsPaused
            ? "Resume loading"
            : "Pause loading";
    }

    private void SetGallerySearchUiState(bool isLoading)
    {
        _view.GallerySearchProgressBar.IsVisible = isLoading;
        _view.GallerySearchProgressBar.IsIndeterminate = isLoading;
        _view.GallerySearchButton.IsEnabled = !_downloadAllRunning;
        _view.GallerySearchButton.Content = isLoading ? "Apply filters" : "Search";
        _view.GalleryDownloadCurrentButton.IsEnabled = !isLoading && !_downloadAllRunning;
        _view.GalleryDownloadAllButton.IsEnabled = !isLoading && !_downloadAllRunning;
        // Keep the button active during Download all's internal page transition so it can be paused.
        _view.GalleryDownloadAllPagesButton.IsEnabled =
            !isLoading || _downloadAllRunning || _galleryPosts.Count > 0;
        _queuePresenter.UpdateControlState();
        UpdateGalleryLoadingPauseButton();
    }


    private void SaveGalleryBrowserState()
    {
        var state = _services.BrowserSession.Capture(
            _browserNavigation.SelectedSourceIds,
            _criteria,
            _view.GallerySearchBox.Text,
            _galleryPage,
            _galleryThumbnailNextIndex,
            _galleryResultsScrollViewer?.Offset.Y ?? _galleryBrowserState.ScrollOffset,
            _view.GalleryLargeResultThumbnailsCheckBox.IsChecked == true,
            _view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true,
            GetGalleryThumbnailConcurrency(),
            _galleryLoadingPauseGate.IsPaused,
            Volatile.Read(ref _galleryThumbnailLoadedCount),
            Volatile.Read(ref _galleryThumbnailErrorCount));

        _galleryBrowserState = state;
        try
        {
            _services.BrowserSession.Save(state);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _view.GalleryStatusLabel.Text = string.Format(Strings.Status_GallerySaveSessionFailed, exception.Message);
        }
    }

    private async Task RestoreGalleryBrowserSessionAsync()
    {
        var state = _galleryBrowserState;
        if (!_services.BrowserSession.HasRestorableSearch(state))
            return;

        _criteria = _services.BrowserSession.CreateSearchCriteria(state);
        _view.GallerySearchBox.Text = state.AdvancedQuery;
        _galleryPage = Math.Max(1, state.Page);
        _galleryRestoreThumbnailCursor = Math.Max(0, state.ThumbnailNextIndex);
        _galleryRestoreScrollOffset = Math.Max(0, state.ScrollOffset);
        _isRestoringGallerySession = true;
        RenderGallerySelectedTags();

        await SearchGalleryAsync(false);

        if (_galleryResultsScrollViewer is not null)
            _galleryResultsScrollViewer.Offset = new Vector(
                _galleryResultsScrollViewer.Offset.X, _galleryRestoreScrollOffset);

        if (_view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true)
            _ = LoadNextGalleryThumbnailBatchAsync();
        else
            await RestoreVisibleGalleryThumbnailWindowAsync();

        UpdateGalleryThumbnailCounters();
    }

}