using Avalonia.Controls;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Shell;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Gallery;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Threading.Channels;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// "Download all" attaches bounded download workers to the live gallery discovery stream.
/// Posts are queued as search pages arrive; thumbnail acquisition runs independently. A
/// bounded channel applies backpressure, while per-source gates, retries and resumable
/// checkpoints protect the remote services and local files.
/// </summary>
internal sealed partial class GalleryController
{
    private static readonly string DownloadAllSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PictureMobver",
        "gallery-download-all.json");

    private const int MaxDownloadLanes = 4;
    private const int DownloadAllChannelCapacity = 500;

    private readonly ObservableCollection<DownloadLane> _downloadLanes = [];
    private readonly DownloadAllViewModel _downloadAllViewModel;

    private GalleryDownloadAllSettings _downloadAllSettings = new();
    private CancellationTokenSource? _downloadAllCancellation;
    private Channel<DownloadWorkItem>? _downloadAllDiscoveryChannel;
    private PageDownloadState? _downloadAllPipelineState;
    private HashSet<string>? _downloadAllExistingTargets;
    private HashSet<string>? _downloadAllScheduledTargets;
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
        try
        {
            if (File.Exists(DownloadAllSettingsPath))
            {
                using var stream = File.OpenRead(DownloadAllSettingsPath);
                _downloadAllSettings = JsonSerializer.Deserialize(
                    stream, GalleryDownloadAllJsonContext.Default.GalleryDownloadAllSettings) ?? new();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _downloadAllSettings = new();
        }

        _downloadAllSettings.DownloadExtensions ??= DownloadExtensionPolicy.Default.AllowedExtensions.ToList();
        _downloadAllSettings.IgnoredExtensions ??= [];

        if (!string.IsNullOrWhiteSpace(_downloadAllSettings.Destination))
        {
            _galleryDestination = _downloadAllSettings.Destination;
            _view.GalleryDestinationButton.Content = Path.GetFileName(
                _galleryDestination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        _composition.Rule34Provider.SetCredentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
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

    private void SaveDownloadAllSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DownloadAllSettingsPath)!);
            var temp = DownloadAllSettingsPath + ".tmp";
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, _downloadAllSettings, GalleryDownloadAllJsonContext.Default.GalleryDownloadAllSettings);
            File.Move(temp, DownloadAllSettingsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private DownloadExtensionPolicy ExtensionPolicy => new(
        _downloadAllSettings.DownloadExtensions,
        _downloadAllSettings.IgnoredExtensions);

    private bool IsDownloadExtensionAllowed(GalleryPost post) => ExtensionPolicy.IsAllowed(post);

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
        try
        {
            _providerSettingsStore.Save(pixivSessionValue, zerochanNameValue);
            _composition.PixivProvider.SetSessionId(pixivSessionValue);
            _composition.ZerochanProvider.SetUserName(zerochanNameValue);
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
        _composition.Rule34Provider.SetCredentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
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
        SourceIds = [.. _selectedGallerySourceIds],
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
        _downloadAllViewModel.ToggleCommand.NotifyCanExecuteChanged();
        _downloadAllViewModel.StopCommand.NotifyCanExecuteChanged();
    }

    private void AppendDownloadFailure(int page, GalleryPost post, string? error)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{post.SourceId}\t#{post.Id}\tpage {page}\t{post.FileUrl}\t{error}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(_galleryDestination!, "download-all-failed.log"), line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ---- session restore ---------------------------------------------------------------------------

    private bool IsSameSearch(GalleryDownloadAllSession session) =>
        session.Tags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(_criteria.IncludedTags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase) &&
        string.Equals(session.AdvancedQuery ?? string.Empty, _view.GallerySearchBox.Text?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
        session.SourceIds.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(_selectedGallerySourceIds);

    private Task RestoreDownloadAllSessionAsync(GalleryDownloadAllSession session)
    {
        _criteria = new GallerySearchCriteria(session.Tags, _criteria.ExcludedTags, session.AdvancedQuery);
        RenderGallerySelectedTags();
        _view.GallerySearchBox.Text = session.AdvancedQuery;
        _view.GalleryPageSizeSlider.Value = Math.Clamp(
            session.PageSize, _view.GalleryPageSizeSlider.Minimum, _view.GalleryPageSizeSlider.Maximum);

        _selectedGallerySourceIds.Clear();
        foreach (var id in session.SourceIds)
            _selectedGallerySourceIds.Add(id);
        foreach (var box in _view.GallerySourceSelectors.Children.OfType<CheckBox>())
            box.IsChecked = box.Tag is string id && _selectedGallerySourceIds.Contains(id);

        // Discovery is restarted after the pipeline is ready so newly found posts can
        // flow directly into its bounded channel instead of being accumulated first.
        _galleryPage = 1;
        return Task.CompletedTask;
    }

    // ---- main flow ---------------------------------------------------------------------------------

    private async Task ToggleDownloadAllAsync()
    {
        if (_downloadAllRunning)
        {
            await _downloadAllViewModel.PauseCommand.ExecuteAsync();
            return;
        }

        await RunDownloadAllAsync();
    }

    private void PauseDownloadAll()
    {
        if (!_downloadAllRunning)
            return;
        _downloadAllSearchCancellationRequested = true;
        _downloadAllCancellation?.Cancel();
        _view.GalleryStatusLabel.Text = "Pausing Download all… current file will be retried or skipped on resume.";
    }

    private void StopDownloadAll()
    {
        if (_downloadAllRunning)
        {
            _downloadAllStopRequested = true;
            _downloadAllSearchCancellationRequested = true;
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

        if (_selectedGallerySourceIds.Contains("x") && GetSelectedGalleryProviders().Count > 1)
        {
            _view.GalleryStatusLabel.Text = "Select X by itself; X profile URLs cannot be combined with booru tag searches.";
            return;
        }
        if (_selectedGallerySourceIds.Contains("x") && string.IsNullOrWhiteSpace(_view.GallerySearchBox.Text))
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
        _galleryPage = 1;
        var activeSession = CaptureDownloadAllSession(active: true);
        activeSession.Page = 1;
        _downloadAllSettings.Session = activeSession;
        SaveDownloadAllSettings();
        _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
        _view.GalleryDownloadAllProgressBar.Value = 0;
        _view.GalleryDownloadAllProgressLabel.Text = "Starting downloads while discovery continues…";
        UpdateDownloadAllButton();

        var existingTargets = new HashSet<string>(
            _localGalleryFileIndex.Stems, StringComparer.OrdinalIgnoreCase);
        var channel = Channel.CreateBounded<DownloadWorkItem>(new BoundedChannelOptions(DownloadAllChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = false,
            SingleReader = false
        });
        var state = new PageDownloadState();
        _downloadAllExistingTargets = existingTargets;
        _downloadAllScheduledTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _downloadAllPipelineState = state;
        _downloadAllDiscoveryChannel = channel;

        var selectedSourceIds = _galleryProviders.Providers.Select(provider => provider.SourceId)
            .Concat(_galleryPosts.Select(item => item.Post.SourceId))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (selectedSourceIds.Length == 0)
            selectedSourceIds = ["danbooru"];
        var gates = selectedSourceIds.ToDictionary(
            id => id, id => new SemaphoreSlim(LaneLimit(id)), StringComparer.OrdinalIgnoreCase);
        var configured = Math.Clamp((int)_view.GalleryDownloadLanesSlider.Value, 1, MaxDownloadLanes);
        var laneCount = Math.Max(1, Math.Min(configured, selectedSourceIds.Select(LaneLimit).DefaultIfEmpty(1).Max()));
        state.AllowedLanes = laneCount;

        _downloadLanes.Clear();
        for (var number = 1; number <= laneCount; number++)
            _downloadLanes.Add(new DownloadLane(number));
        ShowPageProgress(_galleryPage, state, laneCount);

        var completed = false;
        try
        {
            var workers = _downloadLanes.ToArray()
                .Select(lane => RunDownloadWorkerAsync(lane, channel.Reader, state, gates, laneCount, token))
                .ToArray();

            // If discovery was already in progress, these are its first results. The same
            // target-key set prevents them from being enqueued twice when the search continues.
            if (!restartDiscovery)
            {
                _downloadAllSeedingExistingPosts = true;
                try
                {
                    foreach (var preview in _galleryPosts.ToArray())
                        await QueueDiscoveredDownloadAsync(preview, preview.DiscoveryPage);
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
                channel.Writer.TryComplete();

            await Task.WhenAll(workers);
            completed = !token.IsCancellationRequested && !_downloadAllDiscoveryFailed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _view.GalleryStatusLabel.Text = $"Download all failed: {ex.Message}";
            channel.Writer.TryComplete(ex);
        }
        finally
        {
            channel.Writer.TryComplete();
            foreach (var gate in gates.Values)
                gate.Dispose();
            foreach (var lane in _downloadLanes)
                lane.SetIdle();

            var downloadedTotal = Volatile.Read(ref state.Downloaded);
            var failedTotal = Volatile.Read(ref state.Failed);
            var skippedTotal = Volatile.Read(ref state.Skipped);
            var reducedTotal = Volatile.Read(ref state.Reduced);
            var attemptedTotal = Volatile.Read(ref state.Total);

            _downloadAllRunning = false;
            _downloadAllCancellation?.Dispose();
            _downloadAllCancellation = null;
            _downloadAllDiscoveryChannel = null;
            _downloadAllPipelineState = null;
            _downloadAllExistingTargets = null;
            _downloadAllScheduledTargets = null;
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

            var totals = $"{downloadedTotal:N0} downloaded" +
                (skippedTotal > 0 ? $" · {skippedTotal:N0} already on disk" : string.Empty) +
                (reducedTotal > 0 ? $" · {reducedTotal:N0} sample only" : string.Empty) +
                $" · {failedTotal:N0} failed";
            if (completed)
            {
                _view.GalleryDownloadAllProgressLabel.Text =
                    $"Finished · {totals} · {attemptedTotal:N0} discovered";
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
            else if (token.IsCancellationRequested)
            {
                _view.GalleryDownloadAllProgressLabel.Text = $"Paused · {totals}";
                _view.GalleryStatusLabel.Text =
                    $"Download all paused · {downloadedTotal:N0} downloaded. Resume will rediscover from the beginning and skip completed files.";
            }
            else if (_downloadAllDiscoveryFailed)
            {
                _view.GalleryDownloadAllProgressLabel.Text = $"Paused after discovery error · {totals}";
                _view.GalleryStatusLabel.Text =
                    "Gallery discovery failed during Download all. Progress is saved; resume will retry discovery from the beginning.";
            }
        }
    }

    private async Task QueueDiscoveredDownloadAsync(GalleryPostPreview preview, int page)
    {
        var channel = _downloadAllDiscoveryChannel;
        var state = _downloadAllPipelineState;
        if (channel is null || state is null)
            return;
        if (_downloadAllPageLimit > 0 && page > _downloadAllPageLimit)
            return;

        if (_downloadAllImageLimit > 0 && Volatile.Read(ref state.Total) >= _downloadAllImageLimit)
            return;

        var post = preview.Post;
        if (!IsDownloadExtensionAllowed(post))
        {
            preview.SetDownloadState(GalleryDownloadState.Done, message: $"Ignored by extension filter ({post.FileExtension})");
            Interlocked.Increment(ref state.Total);
            Interlocked.Increment(ref state.Skipped);
            ShowPageProgress(page, state, _downloadLanes.Count);
            return;
        }

        var postStem = $"{post.SourceId}_{post.Id}";
        var targetStem = postStem + (post.IsSample ? GalleryFileNaming.SampleSuffix : string.Empty);
        var existing = _downloadAllExistingTargets;
        var scheduled = _downloadAllScheduledTargets;
        var targetAlreadyListed = existing is not null &&
            (existing.Contains(postStem) || existing.Contains(postStem + GalleryFileNaming.SampleSuffix));
        var localFileExists = preview.LocalFilePath is { } localPath && File.Exists(localPath);
        if (targetAlreadyListed && localFileExists)
        {
            // Preserve the local original/sample distinction already resolved by the gallery index.
            preview.SetDownloadState(
                preview.LocalFileIsSample ? GalleryDownloadState.ReducedQuality : GalleryDownloadState.Done,
                message: preview.LocalFileIsSample
                    ? "Local sample file · original is not present"
                    : "Already downloaded · using local file");
            Interlocked.Increment(ref state.Total);
            if (preview.LocalFileIsSample)
                Interlocked.Increment(ref state.Reduced);
            else
                Interlocked.Increment(ref state.Skipped);
            ShowPageProgress(page, state, _downloadLanes.Count);
            return;
        }

        if (targetAlreadyListed && !localFileExists)
        {
            existing!.Remove(postStem);
            existing.Remove(postStem + GalleryFileNaming.SampleSuffix);
            _localGalleryFileIndex.Remove(post.SourceId, post.Id);
            preview.SetLocalFile(null);
            preview.SetDownloadState(GalleryDownloadState.None);
        }

        if (scheduled is null || !scheduled.Add(targetStem))
        {
            preview.SetDownloadState(GalleryDownloadState.Done, message: "Duplicate post");
            Interlocked.Increment(ref state.Total);
            Interlocked.Increment(ref state.Skipped);
            ShowPageProgress(page, state, _downloadLanes.Count);
            return;
        }

        Interlocked.Increment(ref state.Total);
        await channel.Writer.WriteAsync(new DownloadWorkItem(preview, page),
            _downloadAllCancellation?.Token ?? CancellationToken.None);
    }

    private async Task RunDownloadWorkerAsync(
        DownloadLane lane,
        ChannelReader<DownloadWorkItem> reader,
        PageDownloadState state,
        Dictionary<string, SemaphoreSlim> gates,
        int laneCount,
        CancellationToken token)
    {
        try
        {
            await foreach (var work in reader.ReadAllAsync(token))
            {
                if (lane.Number > Volatile.Read(ref state.AllowedLanes))
                {
                    lane.SetIdle("slowed down: the site asked to back off");
                    return;
                }

                var sourceId = work.Preview.Post.SourceId;
                if (!gates.TryGetValue(sourceId, out var gate))
                    throw new InvalidOperationException($"No download gate was configured for source '{sourceId}'.");

                await gate.WaitAsync(token);
                try
                {
                    await DownloadLaneItemAsync(lane, work.Preview, -1, work.Page, state, laneCount, token);
                }
                finally
                {
                    gate.Release();
                }
            }
            lane.SetIdle("done");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            lane.SetIdle("paused");
            throw;
        }
    }

    // ---- parallel lanes ----------------------------------------------------------------------------

    // How many lanes one source tolerates at the same time (politeness; adaptive back-off lowers it further).
    private static int LaneLimit(string sourceId) => sourceId.ToLowerInvariant() switch
    {
        "danbooru" => 4,
        "gelbooru" => 3,
        "yandere" => 3,
        "rule34" => 2,
        "e621" => 2,
        "e-hentai" => 1,
        _ => 2
    };

    private static bool IsThrottlingError(string? error) =>
        error is not null &&
        (error.Contains("429", StringComparison.Ordinal) ||
         error.Contains("503", StringComparison.Ordinal) ||
         error.Contains("Too Many Requests", StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns validated image stems already present in the destination folder.</summary>
    private static HashSet<string> FindExistingDownloads(string directory) =>
        new(LocalGalleryFileIndex.Build(directory).OriginalStems, StringComparer.OrdinalIgnoreCase);

    private void ShowPageProgress(int page, PageDownloadState state, int lanes)
    {
        _view.GalleryDownloadAllProgressBar.IsIndeterminate = false;
        var total = Volatile.Read(ref state.Total);
        var completed = state.Completed;
        var downloaded = Volatile.Read(ref state.Downloaded);
        var skipped = Volatile.Read(ref state.Skipped);
        var reduced = Volatile.Read(ref state.Reduced);
        var failed = Volatile.Read(ref state.Failed);
        _view.GalleryDownloadAllProgressBar.Value = total == 0 ? 0 : completed * 100d / total;
        var text = $"Discovered {total:N0} · {completed:N0} completed · {downloaded:N0} new" +
            (skipped > 0 ? $" · {skipped:N0} already on disk" : string.Empty) +
            (reduced > 0 ? $" · {reduced:N0} sample only" : string.Empty) +
            (failed > 0 ? $" · {failed:N0} failed" : string.Empty) +
            $" · {Math.Min(lanes, state.AllowedLanes)} lane(s)";
        _downloadAllViewModel.UpdatePageProgress(
            page, 0, total,
            completed, skipped, reduced, failed);
        _view.GalleryDownloadAllProgressLabel.Text = text;
        _view.GalleryStatusLabel.Text = "Download all · " + text;
    }

    private async Task DownloadLaneItemAsync(
        DownloadLane lane, GalleryPostPreview item, int index, int page, PageDownloadState state, int laneCount,
        CancellationToken token)
    {
        var post = item.Post;
        item.SetDownloadState(GalleryDownloadState.Active, lane.Number);
        if (lane.Number == 1 && index >= 0)
        {
            // Page-based downloads may select a gallery tile; streaming discovery uses lane status instead.
            _view.GalleryResultsList.SelectedIndex = index;
            _view.GalleryResultsList.ScrollIntoView(index);
        }

        var label = $"{lane.Number} · {post.SourceId} #{post.Id}";
        lane.Begin(label);
        var attempts = new Progress<PostDownloadAttempt>(attempt =>
            lane.Title = attempt.Attempt == 1
                ? label
                : $"{label} · attempt {attempt.Attempt}/{attempt.MaxAttempts} · {attempt.PreviousError}");
        var transfer = new Progress<GalleryDownloadProgress>(value =>
        {
            var total = value.TotalBytes.GetValueOrDefault();
            lane.IsIndeterminate = total <= 0;
            if (total > 0)
                lane.Progress = Math.Clamp(value.BytesReceived * 100d / total, 0d, 100d);
            lane.Title = total > 0
                ? $"{label} · {DisplayFormat.Bytes(value.BytesReceived)} / {DisplayFormat.Bytes(total)} · {DisplayFormat.Rate(value.BytesPerSecond)}"
                : $"{label} · {DisplayFormat.Bytes(value.BytesReceived)} · {DisplayFormat.Rate(value.BytesPerSecond)}";
        });

        PostDownloadResult result;
        try
        {
            var provider = _galleryProviders.GetRequired(post.SourceId);
            var destination = _galleryDestination!;
            // Off the UI thread: otherwise every await inside the provider hops through the dispatcher.
            result = await Task.Run(
                () => _postDownloader.DownloadAsync(provider, post, destination, attempts, token, transfer), token);
        }
        catch (OperationCanceledException)
        {
            item.SetDownloadState(GalleryDownloadState.None);
            lane.SetIdle("paused");
            throw;
        }
        catch (Exception ex)
        {
            result = new PostDownloadResult(false, null, 0, ex.Message);
        }

        if (!result.Succeeded)
        {
            Interlocked.Increment(ref state.Failed);
            item.SetDownloadState(GalleryDownloadState.Failed, message: result.Error);
            AppendDownloadFailure(page, post, result.Error);
            await RecordDownloadOutcomeSafelyAsync(post, null, GalleryDownloadOutcomeStatus.Failed, result.Error, CancellationToken.None);
            if (IsThrottlingError(result.Error))
                BackOffLanes(state);
        }
        else if (result.IsReducedQuality)
        {
            Interlocked.Increment(ref state.Reduced);
            const string note = "the original is unavailable (404); a smaller sample was saved instead";
            if (!string.IsNullOrWhiteSpace(result.FilePath) && File.Exists(result.FilePath))
            {
                _localGalleryFileIndex.Add(post.SourceId, post.Id, result.FilePath);
                if (_localGalleryFileIndex.TryGet(post.SourceId, post.Id, out var localFile))
                    item.SetLocalFile(localFile);
            }
            item.SetDownloadState(GalleryDownloadState.ReducedQuality,
                message: "Reduced-size sample saved locally");
            await RecordDownloadOutcomeSafelyAsync(post, result.FilePath,
                GalleryDownloadOutcomeStatus.Reduced, note, CancellationToken.None);
            AppendDownloadFailure(page, post, note);
        }
        else
        {
            Interlocked.Increment(ref state.Downloaded);
            if (!string.IsNullOrWhiteSpace(result.FilePath) && File.Exists(result.FilePath))
            {
                _localGalleryFileIndex.Add(post.SourceId, post.Id, result.FilePath);
                if (_localGalleryFileIndex.TryGet(post.SourceId, post.Id, out var localFile))
                    item.SetLocalFile(localFile);
            }
            item.SetDownloadState(
                result.IsReducedQuality ? GalleryDownloadState.ReducedQuality : GalleryDownloadState.Done,
                message: result.IsReducedQuality ? "Reduced-size sample saved locally" : "Downloaded · local file ready");
            await RecordDownloadOutcomeSafelyAsync(post, result.FilePath,
                GalleryDownloadOutcomeStatus.Success, null, CancellationToken.None);
        }

        lane.Progress = 100;
        lane.IsIndeterminate = false;
        ShowPageProgress(page, state, laneCount);
    }

    private async Task RecordDownloadOutcomeSafelyAsync(
        GalleryPost post, string? path, GalleryDownloadOutcomeStatus status,
        string? error, CancellationToken cancellationToken)
    {
        try
        {
            await _outcomeJournal.RecordAsync(post.SourceId, post.Id, 0,
                status, path, error, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _view.GalleryStatusLabel.Text = $"Outcome journal warning: {ex.Message}";
        }
    }

    // The site pushed back (429/503): retire one lane for the rest of the page, at most once every 5 seconds.
    private static void BackOffLanes(PageDownloadState state)
    {
        var now = Environment.TickCount64;
        if (now - state.LastBackOffTick < 5000)
            return;
        state.LastBackOffTick = now;
        if (state.AllowedLanes > 1)
            state.AllowedLanes--;
    }
}
