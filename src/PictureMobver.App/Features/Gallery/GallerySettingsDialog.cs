using Avalonia.Controls;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Shell;
using PictureMobver.App.Resources;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Modal gallery and provider settings: appearance, thumbnail pipeline, Rule34 credentials,
/// Pixiv/Pinterest/Zerochan identity, download extensions. Persisted through the services and
/// the settings callbacks supplied by <see cref="GalleryController"/>.
/// </summary>
internal sealed class GallerySettingsDialog
{
    private readonly Window _owner;
    private readonly GalleryView _view;
    private readonly GalleryControllerServices _services;
    private readonly GalleryProviderSettingsStore _providerSettingsStore;
    private readonly GalleryDownloadAllSettings _downloadAllSettings;
    private readonly Action _saveDownloadAllSettings;
    private readonly Action _saveBrowserState;

    public GallerySettingsDialog(
        Window owner,
        GalleryView view,
        GalleryControllerServices services,
        GalleryProviderSettingsStore providerSettingsStore,
        GalleryDownloadAllSettings downloadAllSettings,
        Action saveDownloadAllSettings,
        Action saveBrowserState)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _providerSettingsStore = providerSettingsStore ?? throw new ArgumentNullException(nameof(providerSettingsStore));
        _downloadAllSettings = downloadAllSettings ?? throw new ArgumentNullException(nameof(downloadAllSettings));
        _saveDownloadAllSettings = saveDownloadAllSettings ?? throw new ArgumentNullException(nameof(saveDownloadAllSettings));
        _saveBrowserState = saveBrowserState ?? throw new ArgumentNullException(nameof(saveBrowserState));
    }

    public async Task ShowAsync()
    {
        {
            var dialog = new Window
            {
                Title = "Gallery source settings",
                Width = 560,
                Height = 900,
                MinWidth = 540,
                MinHeight = 700,
                CanResize = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = AppThemeManager.GetBrush("SurfaceBrush", "#1C1F25"),
                Foreground = AppThemeManager.GetBrush("PrimaryTextBrush", "#E8EAF0")
            };

            var content = new StackPanel { Margin = new Avalonia.Thickness(18), Spacing = 10 };
            var themeSettingsStore = _services.ThemeSettingsStore;
            var currentTheme = themeSettingsStore.Load();
            content.Children.Add(new TextBlock { Text = "APPLICATION APPEARANCE", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold });
            content.Children.Add(new TextBlock
            {
                Text = "The palette is applied to the main workspace, gallery and settings dialogs.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC"),
                FontSize = 10
            });
            var themeCombo = new ComboBox { ItemsSource = new[] { "Dark", "Light" }, SelectedItem = currentTheme.Theme, MinHeight = 34 };
            var accentCombo = new ComboBox { ItemsSource = new[] { "Blue", "Violet", "Teal" }, SelectedItem = currentTheme.Accent, MinHeight = 34 };
            content.Children.Add(new TextBlock { Text = "Theme", FontSize = 11 });
            content.Children.Add(themeCombo);
            content.Children.Add(new TextBlock { Text = "Accent colour", FontSize = 11 });
            content.Children.Add(accentCombo);

            var uiScaleSlider = new Slider
            {
                Minimum = 0.8,
                Maximum = 1.2,
                Value = Math.Clamp(currentTheme.UiScale, 0.8, 1.2),
                TickFrequency = 0.05
            };
            var uiScaleValue = new TextBlock
            {
                Text = $"{uiScaleSlider.Value:P0}",
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                MinWidth = 48
            };
            uiScaleSlider.ValueChanged += (_, args) => uiScaleValue.Text = $"{args.NewValue:P0}";
            var uiScaleRow = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 10
            };
            uiScaleRow.Children.Add(uiScaleSlider);
            uiScaleRow.Children.Add(uiScaleValue);
            content.Children.Add(new TextBlock { Text = "Interface scale", FontSize = 11 });
            content.Children.Add(uiScaleRow);

            content.Children.Add(new TextBlock { Text = "THUMBNAIL PIPELINE", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold, Margin = new Avalonia.Thickness(0, 10, 0, 0) });
            var thumbnailWorkersSlider = new Slider
            {
                Minimum = 1,
                Maximum = 8,
                Value = Math.Clamp((int)Math.Round(_view.GalleryThumbnailConcurrencySlider.Value), 1, 8),
                TickFrequency = 1,
                IsSnapToTickEnabled = true
            };
            var thumbnailWorkersLabel = new TextBlock
            {
                Text = string.Format(Strings.Status_Workers, (int)thumbnailWorkersSlider.Value),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                MinWidth = 85
            };
            thumbnailWorkersSlider.ValueChanged += (_, args) =>
                thumbnailWorkersLabel.Text = string.Format(Strings.Status_Workers, (int)Math.Round(args.NewValue));
            var thumbnailWorkersRow = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 10
            };
            thumbnailWorkersRow.Children.Add(thumbnailWorkersSlider);
            thumbnailWorkersRow.Children.Add(thumbnailWorkersLabel);
            content.Children.Add(thumbnailWorkersRow);
            var backgroundThumbnails = new CheckBox
            {
                Content = "Load thumbnails in the background",
                IsChecked = _view.GalleryBackgroundThumbnailsCheckBox.IsChecked
            };
            content.Children.Add(backgroundThumbnails);
            content.Children.Add(new TextBlock
            {
                Text = "Visible items are prioritized. Disabling background loading keeps network and CPU work near the current viewport.",
                FontSize = 10,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = AppThemeManager.GetBrush("MutedTextBrush", "#9299A6")
            });

            content.Children.Add(new TextBlock { Text = "RULE34.XXX API CREDENTIALS", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold, Margin = new Avalonia.Thickness(0, 10, 0, 0) });
            content.Children.Add(new TextBlock
            {
                Text = "Rule34 made API credentials mandatory in August 2025. Create an account and generate the key in Account → Options → API Access Credentials.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC"),
                FontSize = 11
            });
            content.Children.Add(new TextBlock { Text = "API key", FontSize = 11 });
            var apiKey = new TextBox { Text = _downloadAllSettings.Rule34ApiKey ?? string.Empty, MinHeight = 36 };
            content.Children.Add(apiKey);
            content.Children.Add(new TextBlock { Text = "User ID", FontSize = 11 });
            var userId = new TextBox { Text = _downloadAllSettings.Rule34UserId ?? string.Empty, MinHeight = 36 };
            content.Children.Add(userId);
            content.Children.Add(new TextBlock
            {
                Text = "Credentials are stored locally in your PictureMobver application settings and sent only to Rule34.xxx API requests.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = AppThemeManager.GetBrush("MutedTextBrush", "#9299A6"),
                FontSize = 10
            });

            content.Children.Add(new TextBlock { Text = "PIXIV ACCOUNT", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold, Margin = new Avalonia.Thickness(0, 10, 0, 0) });
            content.Children.Add(new TextBlock
            {
                Text = "Optional PHPSESSID enables account-gated Pixiv results. It is encrypted with Windows DPAPI for the current Windows user and is never written to logs. Leave it blank to keep the saved session.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#AAB0BC")),
                FontSize = 10
            });
            var pixivSession = new TextBox { PlaceholderText = _providerSettingsStore.Current.PixivSessionId is null ? "PHPSESSID (optional)" : "Session configured · leave blank to keep", PasswordChar = '●', MinHeight = 36 };
            var clearPixivSession = new CheckBox { Content = "Clear saved Pixiv session" };
            content.Children.Add(pixivSession);
            content.Children.Add(clearPixivSession);

            content.Children.Add(new TextBlock { Text = "ZEROCHAN API IDENTITY", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold, Margin = new Avalonia.Thickness(0, 8, 0, 0) });
            content.Children.Add(new TextBlock
            {
                Text = "Zerochan asks API clients to identify the project and the user in the User-Agent.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#AAB0BC")),
                FontSize = 10
            });
            var zerochanUserName = new TextBox { Text = _providerSettingsStore.Current.ZerochanUserName, PlaceholderText = "Zerochan username", MinHeight = 36 };
            content.Children.Add(zerochanUserName);

            content.Children.Add(new TextBlock { Text = "PINTEREST OFFICIAL API", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold, Margin = new Avalonia.Thickness(0, 10, 0, 0) });
            content.Children.Add(new TextBlock
            {
                Text = "Paste an OAuth access token from your Pinterest Developer App. It is encrypted with Windows DPAPI for the current Windows user. Required scopes: boards:read and pins:read. Text search is not enabled in this version; enter board_id:<numeric-id> in the gallery query.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#AAB0BC")),
                FontSize = 10
            });
            var pinterestAccessToken = new TextBox
            {
                PlaceholderText = _providerSettingsStore.Current.PinterestAccessToken is null
                    ? "Pinterest OAuth access token"
                    : "Token configured · leave blank to keep",
                PasswordChar = '●',
                MinHeight = 36
            };
            var clearPinterestToken = new CheckBox { Content = "Clear saved Pinterest access token" };
            content.Children.Add(pinterestAccessToken);
            content.Children.Add(clearPinterestToken);

            content.Children.Add(new TextBlock { Text = "DOWNLOAD EXTENSIONS", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold, Margin = new Avalonia.Thickness(0, 10, 0, 0) });
            content.Children.Add(new TextBlock { Text = "Download is enabled only for checked extensions. Ignore takes priority if both are checked.", FontSize = 10, Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#9299A6")), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            var extensionRows = new List<(string Extension, CheckBox Download, CheckBox Ignore)>();
            var extensionPanel = new StackPanel { Spacing = 3 };
            void AddExtensionRow(string extension)
            {
                extension = DownloadExtensionPolicy.Normalize(extension);
                if (extension.Length < 2 || extension.Length > 16 ||
                    extension.Skip(1).Any(ch => !char.IsLetterOrDigit(ch)) ||
                    extensionRows.Any(row => row.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase)))
                    return;
                var download = new CheckBox { Content = "Download", IsChecked = _downloadAllSettings.DownloadExtensions.Any(x => DownloadExtensionPolicy.Normalize(x) == extension), MinWidth = 105 };
                var ignore = new CheckBox { Content = "Ignore", IsChecked = _downloadAllSettings.IgnoredExtensions.Any(x => DownloadExtensionPolicy.Normalize(x) == extension), MinWidth = 90 };
                download.IsCheckedChanged += (_, _) => { if (download.IsChecked == true) ignore.IsChecked = false; };
                ignore.IsCheckedChanged += (_, _) => { if (ignore.IsChecked == true) download.IsChecked = false; };
                var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12 };
                row.Children.Add(new TextBlock { Text = extension, Width = 90, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                row.Children.Add(download);
                row.Children.Add(ignore);
                extensionPanel.Children.Add(row);
                extensionRows.Add((extension, download, ignore));
            }
            foreach (var extension in _downloadAllSettings.DownloadExtensions.Concat(_downloadAllSettings.IgnoredExtensions)
                         .Concat(DownloadExtensionPolicy.Default.AllowedExtensions)
                         .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
                AddExtensionRow(extension);
            var addExtensionRow = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            var customExtension = new TextBox { PlaceholderText = ".jxl or heic", Width = 150, MinHeight = 32 };
            var addExtension = new Button { Content = "Add extension" };
            addExtension.Click += (_, _) =>
            {
                var value = DownloadExtensionPolicy.Normalize(customExtension.Text);
                var before = extensionRows.Count;
                AddExtensionRow(value);
                if (extensionRows.Count > before)
                    customExtension.Text = string.Empty;
            };
            addExtensionRow.Children.Add(customExtension);
            addExtensionRow.Children.Add(addExtension);
            content.Children.Add(addExtensionRow);
            content.Children.Add(new ScrollViewer { Content = extensionPanel, MaxHeight = 220, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });

            var buttons = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                Spacing = 8,
                Margin = new Avalonia.Thickness(0, 8, 0, 0)
            };
            var cancel = new Button { Content = "Cancel", MinWidth = 90 };
            cancel.Click += (_, _) => dialog.Close(false);
            var save = new Button { Content = "Save", MinWidth = 90, IsDefault = true };
            save.Click += (_, _) => dialog.Close(true);
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            content.Children.Add(buttons);
            dialog.Content = new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            };

            if (!await dialog.ShowDialog<bool>(_owner))
                return;
            var pixivSessionValue = clearPixivSession.IsChecked == true
                ? null
                : string.IsNullOrWhiteSpace(pixivSession.Text)
                    ? _providerSettingsStore.Current.PixivSessionId
                    : pixivSession.Text.Trim();
            var zerochanNameValue = string.IsNullOrWhiteSpace(zerochanUserName.Text) ? "PictureMobver" : zerochanUserName.Text.Trim();
            var pinterestTokenValue = clearPinterestToken.IsChecked == true
                ? null
                : string.IsNullOrWhiteSpace(pinterestAccessToken.Text)
                    ? _providerSettingsStore.Current.PinterestAccessToken
                    : pinterestAccessToken.Text.Trim();
            try
            {
                _providerSettingsStore.Save(pixivSessionValue, zerochanNameValue, pinterestTokenValue);
                _services.ConfigurePixivSession(pixivSessionValue);
                _services.ConfigurePinterestAccessToken(pinterestTokenValue);
                _services.ConfigureZerochanUserName(zerochanNameValue);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
                                       System.Security.Cryptography.CryptographicException or PlatformNotSupportedException)
            {
                _view.GalleryStatusLabel.Text = string.Format(Strings.Status_ProviderSettingsSaveFailed, ex.Message);
                return;
            }

            _downloadAllSettings.Rule34ApiKey = string.IsNullOrWhiteSpace(apiKey.Text) ? null : apiKey.Text.Trim();
            _downloadAllSettings.Rule34UserId = string.IsNullOrWhiteSpace(userId.Text) ? null : userId.Text.Trim();
            _downloadAllSettings.DownloadExtensions = extensionRows.Where(row => row.Download.IsChecked == true).Select(row => row.Extension).ToList();
            _downloadAllSettings.IgnoredExtensions = extensionRows.Where(row => row.Ignore.IsChecked == true).Select(row => row.Extension).ToList();
            _services.ConfigureRule34Credentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
            _saveDownloadAllSettings();
            try
            {
                var updatedTheme = new AppThemeSettings
                {
                    Theme = themeCombo.SelectedItem?.ToString() == "Light" ? "Light" : "Dark",
                    Accent = accentCombo.SelectedItem?.ToString() switch
                    {
                        "Violet" => "Violet",
                        "Teal" => "Teal",
                        _ => "Blue"
                    },
                    UiScale = Math.Clamp(uiScaleSlider.Value, 0.8, 1.2)
                };
                themeSettingsStore.Save(updatedTheme);
                AppThemeManager.Apply(updatedTheme);
                _view.UiScaleGallerySlider.Value = updatedTheme.UiScale;
                _view.GalleryThumbnailConcurrencySlider.Value =
                    Math.Clamp((int)Math.Round(thumbnailWorkersSlider.Value), 1, 8);
                _view.GalleryBackgroundThumbnailsCheckBox.IsChecked = backgroundThumbnails.IsChecked == true;
                _saveBrowserState();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _view.GalleryStatusLabel.Text = string.Format(Strings.Status_ProviderAndAppearanceSaveFailed, ex.Message);
                return;
            }
            _view.GalleryStatusLabel.Text = Strings.Status_ProviderSettingsSaved;
        }
    }
}