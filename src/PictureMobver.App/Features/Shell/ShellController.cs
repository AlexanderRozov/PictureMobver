using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.LocalLibrary;

namespace PictureMobver.App.Features.Shell;

/// <summary>
/// Window-level presentation policy: coordinates the three UI-scale sliders and forwards
/// keyboard shortcuts to the local-library presenter while text inputs own the keyboard.
/// No gallery, download or filesystem rules live here.
/// </summary>
internal sealed class ShellController : IDisposable
{
    private readonly ShellView _view;
    private readonly LocalLibraryController _localLibrary;
    private bool _updatingUiScale;
    private readonly AppThemeSettingsStore _settingsStore = new();

    public ShellController(ShellView view, LocalLibraryController localLibrary)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _localLibrary = localLibrary ?? throw new ArgumentNullException(nameof(localLibrary));
    }

    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        AppThemeManager.Apply(_settingsStore.Load());
        _view.SettingsButton.Click += async (_, _) => await ShowSettingsAsync(window);
        _view.UiScaleLocalSlider.ValueChanged += (_, args) => ApplyUiScale(args.NewValue);
        _view.UiScaleGallerySlider.ValueChanged += (_, args) => ApplyUiScale(args.NewValue);
        _view.UiScaleDownloadsSlider.ValueChanged += (_, args) => ApplyUiScale(args.NewValue);
        window.KeyDown += HandleWindowKeyDown;
    }

    private async Task ShowSettingsAsync(Window owner)
    {
        var current = _settingsStore.Load();
        var updated = await AppThemeSettingsDialog.ShowAsync(owner, current);
        if (updated is null)
            return;

        try
        {
            _settingsStore.Save(updated);
            AppThemeManager.Apply(updated);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Preserve the current appearance if persistence fails.
            AppThemeManager.Apply(current);
        }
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

        _localLibrary.HandleKeyDown(sender, e);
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
