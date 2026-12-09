using Avalonia.Controls;

namespace PictureMobver.App.Features.Shell;

/// <summary>
/// Window-level view elements used by the shell presenter: the UI scale host and the
/// text-entry controls that must keep regular navigation shortcuts disabled while focused.
/// The record keeps owner lookup, scaling and key routing out of <c>MainWindow</c>.
/// </summary>
internal sealed record ShellView(
    LayoutTransformControl MainTabsScaleHost,
    Button SettingsButton,
    Slider UiScaleLocalSlider,
    Slider UiScaleGallerySlider,
    Slider UiScaleDownloadsSlider,
    TextBox SearchBox,
    ComboBox ModeComboBox,
    TextBox GalleryTagInput,
    TextBox GalleryNegativeTagInput,
    ListBox GalleryTagSuggestions,
    ListBox GalleryNegativeTagSuggestions,
    TextBox GallerySearchBox,
    TextBox GalleryDownloadStartPageInput,
    TextBox GalleryDownloadImageLimitInput,
    TextBox GalleryDownloadPageLimitInput,
    TextBox XBrowserAddressBox);
