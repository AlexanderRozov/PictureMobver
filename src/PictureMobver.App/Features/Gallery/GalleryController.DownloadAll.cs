using Avalonia.Controls;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Glue between the gallery browser state and <see cref="GalleryDownloadAllPresenter"/>:
/// session snapshots, destination persistence, extension policy and the settings dialog.
/// </summary>
internal sealed partial class GalleryController
{
    private bool _downloadAllRunning => _downloadAllPresenter.IsRunning;

    private bool IsDownloadExtensionAllowed(GalleryPost post) =>
        _downloadAllPresenter.IsExtensionAllowed(post);

    private Task ShowGallerySettingsAsync() =>
        new GallerySettingsDialog(
            _owner, _view, _services, _providerSettingsStore,
            _downloadAllPresenter.Settings, _downloadAllPresenter.Save, SaveGalleryBrowserState).ShowAsync();

    private GalleryDownloadAllSession CaptureDownloadAllSession() => new()
    {
        Active = true,
        Tags = [.. _criteria.IncludedTags],
        AdvancedQuery = _view.GallerySearchBox.Text?.Trim(),
        SourceIds = [.. _browserNavigation.SelectedSourceIds],
        Page = _galleryPage,
        PageSize = (int)_view.GalleryPageSizeSlider.Value
    };

    private bool IsSameDownloadAllSearch(GalleryDownloadAllSession session) =>
        session.Tags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(
                _criteria.IncludedTags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase) &&
        string.Equals(
            session.AdvancedQuery ?? string.Empty,
            _view.GallerySearchBox.Text?.Trim() ?? string.Empty,
            StringComparison.OrdinalIgnoreCase) &&
        session.SourceIds.ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(_browserNavigation.SelectedSourceIds);

    private void RestoreDownloadAllSession(GalleryDownloadAllSession session)
    {
        _criteria = new GallerySearchCriteria(session.Tags, _criteria.ExcludedTags, session.AdvancedQuery);
        RenderGallerySelectedTags();
        _view.GallerySearchBox.Text = session.AdvancedQuery;
        _view.GalleryPageSizeSlider.Value = Math.Clamp(
            session.PageSize, _view.GalleryPageSizeSlider.Minimum, _view.GalleryPageSizeSlider.Maximum);

        _browserNavigation.RestoreSelectedSources(session.SourceIds);
        foreach (var box in _view.GallerySourceSelectors.Children.OfType<CheckBox>())
            box.IsChecked = box.Tag is string id && _browserNavigation.IsSourceSelected(id);
    }

    private void ApplyDownloadAllDestination(string path)
    {
        _galleryDestination = path;
        _view.GalleryDestinationButton.Content = Path.GetFileName(
            _galleryDestination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }
}
