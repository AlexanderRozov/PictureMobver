using Avalonia.Controls;
using Avalonia.Threading;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Shell;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Collections.ObjectModel;
using System.Threading.Channels;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Avalonia presenter for the Application-owned Download All workflow.
/// It feeds live discovery into DownloadAllRun and maps immutable progress events to controls.

/// </summary>
internal sealed partial class GalleryController
{
    private const int MaxDownloadLanes = 4;

    private readonly ObservableCollection<DownloadLane> _downloadLanes = [];
    private readonly DownloadAllViewModel _downloadAllViewModel;

    private GalleryDownloadAllSettings _downloadAllSettings = new();
    private CancellationTokenSource? _downloadAllCancellation;
    private DownloadAllRun? _downloadAllRun;
    private int _downloadAllPageLimit;
    private int _downloadAllImageLimit;
    private bool _xCollectionRunning;
    private bool _xBatchProcessing;

    private bool _downloadAllRunning
    {
        get => _downloadAllViewModel.IsRunning;
        set => _downloadAllViewModel.IsRunning = value;
    }

    private bool _downloadAllNavigating
    {
        get => _downloadAllViewModel.IsNavigating;
        set => _downloadAllViewModel.IsNavigating = value;
    }

    private bool _downloadAllStopRequested
    {
        get => _downloadAllViewModel.StopRequested;
        set => _downloadAllViewModel.StopRequested = value;
    }

    private bool _downloadAllStartingDiscovery
    {
        get => _downloadAllViewModel.StartingDiscovery;
        set => _downloadAllViewModel.StartingDiscovery = value;
    }

    private bool _downloadAllDiscoveryFailed
    {
        get => _downloadAllViewModel.DiscoveryFailed;
        set => _downloadAllViewModel.DiscoveryFailed = value;
    }

    private bool _downloadAllSearchCancellationRequested
    {
        get => _downloadAllViewModel.SearchCancellationRequested;
        set => _downloadAllViewModel.SearchCancellationRequested = value;
    }

    private bool _downloadAllSeedingExistingPosts
    {
        get => _downloadAllViewModel.SeedingExistingPosts;
        set => _downloadAllViewModel.SeedingExistingPosts = value;
    }

    // ---- persistence -------------------------------------------------------------------------------

    private void LoadDownloadAllSettings()
    {
        _downloadAllSettings = _services.DownloadAllSettingsStore.Load();
        _downloadAllSettings.DownloadExtensions ??= DownloadExtensionPolicy.Default.AllowedExtensions.ToList();
        _downloadAllSettings.IgnoredExtensions ??= [];

        if (!string.IsNullOrWhiteSpace(_downloadAllSettings.Destination))
        {
            _galleryDestination = _downloadAllSettings.Destination;
            _view.GalleryDestinationButton.Content = Path.GetFileName(
                _galleryDestination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        _services.ConfigureRule34Credentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
        _view.GalleryDownloadLanesList.ItemsSource = _downloadLanes;
        _view.GalleryDownloadLanesSlider.Value = Math.Clamp(_downloadAllSettings.Lanes, 1, MaxDownloadLanes);
        UpdateDownloadLanesLabel();
        _view.GalleryDownloadLanesSlider.ValueChanged += (_, _) =>
        {
            UpdateDownloadLanesLabel();
            _downloadAllSettings.Lanes = (int)_view.GalleryDownloadLanesSlider.Value;
            SaveDownloadAllSettings();
        };
        UpdateDownloadAllButton();
        if (_downloadAllSettings.Session is { Active: true } session)
            _view.GalleryStatusLabel.Text =
                $"An unfinished Download all was found (page {session.Page}). Press Resume download all to continue.";
    }

    private void UpdateDownloadLanesLabel() =>
        _view.GalleryDownloadLanesLabel.Text =
            $"Parallel downloads: {(int)_view.GalleryDownloadLanesSlider.Value} (each lane has its own selector and progress bar)";

    private void SaveDownloadAllSettings() =>
        _services.DownloadAllSettingsStore.Save(_downloadAllSettings);

    private DownloadExtensionPolicy ExtensionPolicy => new(
        _downloadAllSettings.DownloadExtensions,
        _downloadAllSettings.IgnoredExtensions);

    private bool IsDownloadExtensionAllowed(GalleryPost post) =>
        ExtensionPolicy.IsAllowed(post);

    private async Task ShowGallerySettingsAsync()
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
        var themeSettingsStore = new AppThemeSettingsStore();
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
            Text = $"{(int)thumbnailWorkersSlider.Value} workers",
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            MinWidth = 85
        };
        thumbnailWorkersSlider.ValueChanged += (_, args) =>
            thumbnailWorkersLabel.Text = $"{(int)Math.Round(args.NewValue)} workers";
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
            _view.GalleryStatusLabel.Text = $"Provider settings were not saved: {ex.Message}";
            return;
        }

        _downloadAllSettings.Rule34ApiKey = string.IsNullOrWhiteSpace(apiKey.Text) ? null : apiKey.Text.Trim();
        _downloadAllSettings.Rule34UserId = string.IsNullOrWhiteSpace(userId.Text) ? null : userId.Text.Trim();
        _downloadAllSettings.DownloadExtensions = extensionRows.Where(row => row.Download.IsChecked == true).Select(row => row.Extension).ToList();
        _downloadAllSettings.IgnoredExtensions = extensionRows.Where(row => row.Ignore.IsChecked == true).Select(row => row.Extension).ToList();
        _services.ConfigureRule34Credentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
        SaveDownloadAllSettings();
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
            SaveGalleryBrowserState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _view.GalleryStatusLabel.Text = $"Provider settings saved, but appearance settings failed: {ex.Message}";
            return;
        }
        _view.GalleryStatusLabel.Text = "Provider settings and application appearance saved.";
    }

    private GalleryDownloadAllSession CaptureDownloadAllSession(bool active) => new()
    {
        Active = active,
        Tags = [.. _criteria.IncludedTags],
        AdvancedQuery = _view.GallerySearchBox.Text?.Trim(),
        SourceIds = [.. _browserNavigation.SelectedSourceIds],
        Page = _galleryPage,
        PageSize = (int)_view.GalleryPageSizeSlider.Value
    };

    private void UpdateDownloadAllButton()
    {
        _view.GalleryDownloadAllPagesButton.Content = _downloadAllRunning
            ? "Pause download all"
            : _downloadAllSettings.Session is { Active: true } session
                ? $"Resume download all · page {session.Page}"
                : "Download all";
        _view.GalleryDownloadAllStopButton.IsEnabled = _downloadAllRunning ||
            _downloadAllSettings.Session is { Active: true };
    }

    private bool IsSameSearch(GalleryDownloadAllSession session) =>
        session.Tags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(_criteria.IncludedTags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase) &&
        string.Equals(session.AdvancedQuery ?? string.Empty, _view.GallerySearchBox.Text?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
        session.SourceIds.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(_browserNavigation.SelectedSourceIds);

    private Task RestoreDownloadAllSessionAsync(GalleryDownloadAllSession session)
    {
        _criteria = new GallerySearchCriteria(session.Tags, _criteria.ExcludedTags, session.AdvancedQuery);
        RenderGallerySelectedTags();
        _view.GallerySearchBox.Text = session.AdvancedQuery;
        _view.GalleryPageSizeSlider.Value = Math.Clamp(
            session.PageSize, _view.GalleryPageSizeSlider.Minimum, _view.GalleryPageSizeSlider.Maximum);

        _browserNavigation.RestoreSelectedSources(session.SourceIds);
        foreach (var box in _view.GallerySourceSelectors.Children.OfType<CheckBox>())
            box.IsChecked = box.Tag is string id && _browserNavigation.IsSourceSelected(id);

        // Discovery is restarted after the pipeline is ready so newly found posts can
        // flow directly into its bounded channel instead of being accumulated first.
        _browserNavigation.ResetPage();
        return Task.CompletedTask;
    }

    // ---- main flow ---------------------------------------------------------------------------------

    private async Task ToggleDownloadAllAsync()
    {
        if (_downloadAllRunning)
        {
            PauseDownloadAll();
            return;
        }

        await RunDownloadAllAsync();
    }

    private void PauseDownloadAll()
    {
        if (!_downloadAllRunning)
            return;
        _downloadAllSearchCancellationRequested = true;
        _downloadAllRun?.Cancel();
        _downloadAllCancellation?.Cancel();
        _view.GalleryStatusLabel.Text = "Pausing Download all… current file will be retried or skipped on resume.";
    }

    private void StopDownloadAll()
    {
        if (_downloadAllRunning)
        {
            _downloadAllStopRequested = true;
            _downloadAllSearchCancellationRequested = true;
            _downloadAllRun?.Cancel();
            _downloadAllCancellation?.Cancel();
            _view.GalleryStatusLabel.Text = "Stopping Download all…";
            return;
        }

        _downloadAllSettings.Session = null;
        SaveDownloadAllSettings();
        UpdateDownloadAllButton();
        _view.GalleryDownloadAllProgressLabel.Text = "Download all session stopped";
        _view.GalleryDownloadAllProgressBar.Value = 0;
        _view.GalleryStatusLabel.Text = "Download all session cleared";
    }

    private async Task RunDownloadAllAsync()
    {
        if (_galleryDownloadRunning)
        {
            _view.GalleryStatusLabel.Text = "Pause the persistent queue before starting Download all";
            return;
        }
        if (_gallerySearchInProgress && _downloadAllSettings.Session is { Active: true })
        {
            _view.GalleryStatusLabel.Text = "The previous discovery request is still finishing after pause. Resume when the search settles.";
            return;
        }

        var selectedProviders = GetSelectedGalleryProviders();
        var pinterestSelected = selectedProviders.Any(provider =>
            provider.SourceId.Equals("pinterest", StringComparison.OrdinalIgnoreCase));
        if (pinterestSelected && selectedProviders.Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Select Pinterest by itself; Board IDs are provider-specific.";
            return;
        }
        if (pinterestSelected && !BuildGalleryQuery().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(term => term.StartsWith("board_id:", StringComparison.OrdinalIgnoreCase)))
        {
            _view.GalleryStatusLabel.Text = "Pinterest text search is not enabled yet. Enter board_id:<numeric-board-id> in the query.";
            return;
        }

        if (_browserNavigation.IsSourceSelected("x") && GetSelectedGalleryProviders().Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Select X by itself; X profile URLs cannot be combined with booru tag searches.";
            return;
        }
        if (_browserNavigation.IsSourceSelected("x") && string.IsNullOrWhiteSpace(_view.GallerySearchBox.Text))
        {
            _view.GalleryStatusLabel.Text = "For X, paste a profile URL or @handle into the Advanced query field.";
            return;
        }

        if (!await EnsureGalleryDestinationAsync())
            return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);

        var restartDiscovery = false;
        if (_downloadAllSettings.Session is { Active: true } saved &&
            (_galleryPosts.Count == 0 || IsSameSearch(saved)))
        {
            await RestoreDownloadAllSessionAsync(saved);
            restartDiscovery = !_gallerySearchInProgress;
        }

        if (_galleryPosts.Count == 0 && !_gallerySearchInProgress && !restartDiscovery)
        {
            _view.GalleryStatusLabel.Text = "Run a search first, then press Download all";
            return;
        }

        _ = int.TryParse(_view.GalleryDownloadPageLimitInput.Text, out _downloadAllPageLimit);
        _ = int.TryParse(_view.GalleryDownloadImageLimitInput.Text, out _downloadAllImageLimit);
        _downloadAllPageLimit = Math.Max(0, _downloadAllPageLimit);
        _downloadAllImageLimit = Math.Max(0, _downloadAllImageLimit);

        _downloadAllCancellation = new CancellationTokenSource();
        var token = _downloadAllCancellation.Token;
        _downloadAllViewModel.ResetProgress();
        _downloadAllRunning = true;
        _downloadAllStopRequested = false;
        _downloadAllDiscoveryFailed = false;
        _downloadAllSearchCancellationRequested = false;
        _browserNavigation.ResetPage();

        var activeSession = CaptureDownloadAllSession(active: true);
        activeSession.Page = 1;
        _downloadAllSettings.Session = activeSession;
        SaveDownloadAllSettings();

        _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
        _view.GalleryDownloadAllProgressBar.Value = 0;
        _view.GalleryDownloadAllProgressLabel.Text = "Starting downloads while discovery continues…";
        UpdateDownloadAllButton();

        var sourceIds = _galleryProviders.Providers.Select(provider => provider.SourceId)
            .Concat(_galleryPosts.Select(item => item.Post.SourceId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sourceIds.Length == 0)
            sourceIds = ["danbooru"];

        var configuredLanes = Math.Clamp((int)_view.GalleryDownloadLanesSlider.Value, 1, MaxDownloadLanes);
        var laneCount = Math.Max(1, Math.Min(configuredLanes,
            _services.DownloadAllCoordinator.GetMaxLaneCount(sourceIds)));
        _downloadLanes.Clear();
        for (var number = 1; number <= laneCount; number++)
            _downloadLanes.Add(new DownloadLane(number));

        var run = _services.DownloadAllCoordinator.Start(new DownloadAllOptions(
            _galleryDestination!,
            laneCount,
            _downloadAllPageLimit,
            _downloadAllImageLimit,
            500,
            sourceIds,
            _localGalleryFileIndex.Stems,
            ExtensionPolicy));
        _downloadAllRun = run;
        run.ProgressChanged += progress => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_downloadAllRun, run))
                ShowDownloadAllProgress(progress);
        });
        run.LaneChanged += progress => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_downloadAllRun, run) ||
                progress.Lane < 1 || progress.Lane > _downloadLanes.Count)
                return;
            var lane = _downloadLanes[progress.Lane - 1];
            if (progress.IsIdle)
                lane.SetIdle(progress.Title);
            else
            {
                lane.Title = progress.Title;
                lane.Progress = progress.Progress;
                lane.IsIndeterminate = progress.IsIndeterminate;
            }
        });
        run.ItemChanged += progress => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_downloadAllRun, run))
                ApplyDownloadAllItemProgress(progress);
        });

        var completed = false;
        try
        {
            // If discovery was already in progress, its first results are already in the
            // collection. The same Application-owned target set prevents duplicate enqueue.
            if (!restartDiscovery)
            {
                _downloadAllSeedingExistingPosts = true;
                try
                {
                    foreach (var preview in _galleryPosts.ToArray())
                    {
                        await QueueDiscoveredDownloadAsync(preview, preview.DiscoveryPage);
                        if (run.IsCancellationRequested)
                            break;
                    }
                }
                finally
                {
                    _downloadAllSeedingExistingPosts = false;
                }
            }

            if (restartDiscovery)
            {
                _downloadAllStartingDiscovery = true;
                try
                {
                    _ = SearchGalleryAsync(true);
                }
                finally
                {
                    _downloadAllStartingDiscovery = false;
                }
            }
            else if (!_gallerySearchInProgress)
                run.CompleteDiscovery();

            await run.Completion;
            completed = !run.IsCancellationRequested && !_downloadAllDiscoveryFailed && !run.IsDiscoveryFailed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || run.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _view.GalleryStatusLabel.Text = $"Download all failed: {ex.Message}";
            run.CompleteDiscovery(failed: true);
        }
        finally
        {
            run.CompleteDiscovery(failed: _downloadAllDiscoveryFailed);
            try { await run.Completion; }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                _view.GalleryStatusLabel.Text = $"Download All shutdown warning: {exception.Message}";
            }

            var totals = run.CurrentProgress;
            var downloadedTotal = totals.Downloaded;
            var failedTotal = totals.Failed;
            var skippedTotal = totals.Skipped;
            var reducedTotal = totals.Reduced;
            var attemptedTotal = totals.Total;

            _downloadAllRunning = false;
            _downloadAllCancellation?.Dispose();
            _downloadAllCancellation = null;
            if (ReferenceEquals(_downloadAllRun, run))
                _downloadAllRun = null;
            await run.DisposeAsync();
            foreach (var lane in _downloadLanes)
                lane.SetIdle();

            _downloadAllPageLimit = 0;
            _downloadAllImageLimit = 0;
            _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
            if (completed || _downloadAllStopRequested)
                _downloadAllSettings.Session = null;
            else
            {
                var session = CaptureDownloadAllSession(active: true);
                session.Page = 1;
                _downloadAllSettings.Session = session;
            }
            SaveDownloadAllSettings();
            UpdateDownloadAllButton();

            var summary = $"{downloadedTotal:N0} downloaded" +
                (skippedTotal > 0 ? $" · {skippedTotal:N0} already on disk / skipped" : string.Empty) +
                (reducedTotal > 0 ? $" · {reducedTotal:N0} sample only" : string.Empty) +
                $" · {failedTotal:N0} failed";
            if (completed)
            {
                _view.GalleryDownloadAllProgressLabel.Text =
                    $"Finished · {summary} · {attemptedTotal:N0} discovered";
                _view.GalleryDownloadAllProgressBar.Value = 100;
                _view.GalleryStatusLabel.Text = $"Download all finished · {downloadedTotal:N0} downloaded" +
                    (failedTotal > 0 ? $" · {failedTotal:N0} not downloaded (see download-all-failed.log)" : string.Empty);
            }
            else if (_downloadAllStopRequested)
            {
                _view.GalleryDownloadAllProgressLabel.Text =
                    $"Stopped · {downloadedTotal:N0} downloaded · session cleared";
                _view.GalleryDownloadAllProgressBar.Value = 0;
                _view.GalleryStatusLabel.Text = "Download all stopped · saved files are kept";
            }
            else if (token.IsCancellationRequested || run.IsCancellationRequested)
            {
                _view.GalleryDownloadAllProgressLabel.Text = $"Paused · {summary}";
                _view.GalleryStatusLabel.Text =
                    $"Download all paused · {downloadedTotal:N0} downloaded. Resume will rediscover from the beginning and skip completed files.";
            }
            else if (_downloadAllDiscoveryFailed || run.IsDiscoveryFailed)
            {
                _view.GalleryDownloadAllProgressLabel.Text = $"Paused after discovery error · {summary}";
                _view.GalleryStatusLabel.Text =
                    "Gallery discovery failed during Download all. Progress is saved; resume will retry discovery from the beginning.";
            }
        }
    }

    private async Task QueueDiscoveredDownloadAsync(GalleryPostPreview preview, int page)
    {
        var run = _downloadAllRun;
        if (run is null)
            return;

        try
        {
            await run.EnqueueAsync(
                preview.Post,
                page,
                preview.LocalFilePath,
                preview.LocalFilePath is { } localPath && File.Exists(localPath),
                preview.LocalFileIsSample);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
        catch (ChannelClosedException)
        {
            // Discovery can finish while the final provider callback is still unwinding.
        }
    }

    private void ApplyDownloadAllItemProgress(DownloadAllItemProgress progress)
    {
        if ((progress.State is DownloadAllItemState.Done or DownloadAllItemState.ReducedQuality) &&
            !string.IsNullOrWhiteSpace(progress.FilePath) &&
            File.Exists(progress.FilePath))
        {
            // Import independently of whether the post is still present in the visible
            // gallery collection. Download All can outlive search-result UI changes.
            _ = ImportDownloadedProviderTagsAsync(progress.Post, progress.FilePath);
        }

        var preview = _galleryDiscoveredPosts.FirstOrDefault(item =>
            item.Post.SourceId.Equals(progress.Post.SourceId, StringComparison.OrdinalIgnoreCase) &&
            item.Post.Id == progress.Post.Id);
        if (preview is null)
            return;

        switch (progress.State)
        {
            case DownloadAllItemState.Active:
                preview.SetDownloadState(GalleryDownloadState.Active, progress.Lane);
                break;
            case DownloadAllItemState.None:
                if (progress.Message == "Stale local file entry removed")
                    InvalidateLocalGalleryFile(preview);
                else
                    preview.SetDownloadState(GalleryDownloadState.None, message: progress.Message);
                break;
            case DownloadAllItemState.Failed:
                preview.SetDownloadState(GalleryDownloadState.Failed, message: progress.Message);
                break;
            case DownloadAllItemState.ReducedQuality:
                if (!string.IsNullOrWhiteSpace(progress.FilePath) && File.Exists(progress.FilePath))
                {
                    _localGalleryFileIndex.Add(progress.Post.SourceId, progress.Post.Id, progress.FilePath);
                    if (_localGalleryFileIndex.TryGet(progress.Post.SourceId, progress.Post.Id, out var sampleFile))
                        preview.SetLocalFile(sampleFile);
                }
                preview.SetDownloadState(GalleryDownloadState.ReducedQuality, message: progress.Message);
                break;
            case DownloadAllItemState.Done:
                if (!string.IsNullOrWhiteSpace(progress.FilePath) && File.Exists(progress.FilePath))
                {
                    _localGalleryFileIndex.Add(progress.Post.SourceId, progress.Post.Id, progress.FilePath);
                    if (_localGalleryFileIndex.TryGet(progress.Post.SourceId, progress.Post.Id, out var localFile))
                        preview.SetLocalFile(localFile);
                }
                preview.SetDownloadState(GalleryDownloadState.Done, message: progress.Message);
                break;
        }
    }

    private async Task ImportDownloadedProviderTagsAsync(GalleryPost post, string localPath)
    {
        try
        {
            await _galleryTags.ImportProviderTagsForDownloadedFileAsync(localPath, post);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text =
                $"Downloaded {post.SourceId} #{post.Id}, but provider tags could not be saved: {exception.Message}";
        }
    }

    private void ShowDownloadAllProgress(DownloadAllProgress progress)
    {
        _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
        _view.GalleryDownloadAllProgressBar.Value =
            progress.Total == 0 ? 0 : progress.Completed * 100d / progress.Total;
        var text = $"Discovered {progress.Total:N0} · {progress.Completed:N0} completed · {progress.Downloaded:N0} new" +
            (progress.Skipped > 0 ? $" · {progress.Skipped:N0} already on disk / skipped" : string.Empty) +
            (progress.Reduced > 0 ? $" · {progress.Reduced:N0} sample only" : string.Empty) +
            (progress.Failed > 0 ? $" · {progress.Failed:N0} failed" : string.Empty) +
            $" · {progress.AllowedLanes}/{progress.LaneCount} lane(s)";
        _downloadAllViewModel.UpdatePageProgress(
            progress.Page, 0, progress.Total, progress.Completed,
            progress.Skipped, progress.Reduced, progress.Failed);
        _view.GalleryDownloadAllProgressLabel.Text = text;
        _view.GalleryStatusLabel.Text = string.IsNullOrWhiteSpace(progress.Message)
            ? "Download all · " + text
            : $"Download all · {progress.Message} · {text}";
    }
}
