using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PictureMobver.App.Configuration;

namespace PictureMobver.App.Features.Shell;

/// <summary>
/// Window-level presentation policy: coordinates the three UI-scale sliders and forwards
/// keyboard shortcuts to the local-library presenter while text inputs own the keyboard.
/// No gallery, download or filesystem rules live here.
/// </summary>
internal sealed class ShellController : IDisposable
{
    private readonly ShellView _view;
    private readonly Action<object?, KeyEventArgs> _handleLocalLibraryKeyDown;
    private bool _updatingUiScale;
    private readonly AppThemeSettingsStore _themeSettingsStore;

    public ShellController(ShellView view, Action<object?, KeyEventArgs> handleLocalLibraryKeyDown, AppThemeSettingsStore themeSettingsStore)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _handleLocalLibraryKeyDown = handleLocalLibraryKeyDown ?? throw new ArgumentNullException(nameof(handleLocalLibraryKeyDown));
        _themeSettingsStore = themeSettingsStore ?? throw new ArgumentNullException(nameof(themeSettingsStore));
    }

    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var settings = _themeSettingsStore.Load();
        AppThemeManager.Apply(settings);
        _view.UiScaleLocalSlider.ValueChanged += (_, args) => ApplyUiScale(args.NewValue);
        _view.UiScaleGallerySlider.ValueChanged += (_, args) => ApplyUiScale(args.NewValue);
        _view.UiScaleDownloadsSlider.ValueChanged += (_, args) => ApplyUiScale(args.NewValue);
        _view.UiScaleLocalSlider.Value = Math.Clamp(settings.UiScale, 0.8, 1.2);
        window.KeyDown += HandleWindowKeyDown;
    }

    private void ApplyUiScale(double scale)
    {
        if (_updatingUiScale)
            return;

        _updatingUiScale = true;
        try
        {
            scale = Math.Clamp(scale, 0.8, 1.2);
            _view.MainTabsScaleHost.LayoutTransform = new ScaleTransform(scale, scale);
            _view.UiScaleLocalSlider.Value = scale;
            _view.UiScaleGallerySlider.Value = scale;
            _view.UiScaleDownloadsSlider.Value = scale;
        }
        finally
        {
            _updatingUiScale = false;
        }
    }

    private void HandleWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // Do not steal navigation/editing keys while the user is typing in any feature control.
        if (IsTextInputFocused())
            return;

        _handleLocalLibraryKeyDown(sender, e);
    }

    private bool IsTextInputFocused() =>
        _view.SearchBox.IsKeyboardFocusWithin ||
        _view.ModeComboBox.IsKeyboardFocusWithin ||
        _view.GalleryTagInput.IsKeyboardFocusWithin ||
        _view.GalleryNegativeTagInput.IsKeyboardFocusWithin ||
        _view.GalleryTagSuggestions.IsKeyboardFocusWithin ||
        _view.GalleryNegativeTagSuggestions.IsKeyboardFocusWithin ||
        _view.GallerySearchBox.IsKeyboardFocusWithin ||
        _view.GalleryDownloadStartPageInput.IsKeyboardFocusWithin ||
        _view.GalleryDownloadImageLimitInput.IsKeyboardFocusWithin ||
        _view.GalleryDownloadPageLimitInput.IsKeyboardFocusWithin ||
        _view.XBrowserAddressBox.IsKeyboardFocusWithin;

    public void Dispose()
    {
        // Event subscriptions live for the lifetime of the window and its controls.
    }
}
