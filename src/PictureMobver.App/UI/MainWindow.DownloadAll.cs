using Avalonia.Controls;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace PictureMobver.App;

/// <summary>Persisted UI state for "Download all": the download folder (asked once) and the running session.</summary>
internal sealed class GalleryDownloadAllSettings
{
    public string? Destination { get; set; }
    public string? Rule34ApiKey { get; set; }
    public string? Rule34UserId { get; set; }
    public int Lanes { get; set; } = 3;
    public List<string> DownloadExtensions { get; set; } = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff"];
    public List<string> IgnoredExtensions { get; set; } = [];
    public GalleryDownloadAllSession? Session { get; set; }
}

internal sealed class GalleryDownloadAllSession
{
    public bool Active { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? AdvancedQuery { get; set; }
    public List<string> SourceIds { get; set; } = [];
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GalleryDownloadAllSettings))]
internal sealed partial class GalleryDownloadAllJsonContext : JsonSerializerContext { }

/// <summary>
/// "Download all" attaches bounded download workers to the live gallery discovery stream. Posts are
/// queued as search pages arrive; thumbnail acquisition runs independently. A bounded channel applies
/// backpressure, while per-source gates, retries and resumable checkpoints protect the remote services
/// and local files. Resume restarts discovery from the beginning and skips completed outputs.
/// </summary>
public sealed partial class MainWindow
{
    private const int DownloadAllPageAttempts = 5;

    private static readonly string DownloadAllSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PictureMobver", "gallery-download-all.json");

    private readonly SequentialPostDownloader _postDownloader = new();
    private GalleryDownloadAllSettings _downloadAllSettings = new();
    private CancellationTokenSource? _downloadAllCancellation;
    private bool _downloadAllRunning;
    private bool _downloadAllNavigating;
    private bool _stopDownloadAllRequested;
    private readonly ObservableCollection<DownloadLane> _downloadLanes = [];
    private const int MaxDownloadLanes = 4;
    private const int DownloadAllChannelCapacity = 500;
    private Channel<DownloadWorkItem>? _downloadAllDiscoveryChannel;
    private PageDownloadState? _downloadAllPipelineState;
    private HashSet<string>? _downloadAllExistingTargets;
    private HashSet<string>? _downloadAllScheduledTargets;
    private int _downloadAllPageLimit;
    private int _downloadAllImageLimit;
    private bool _downloadAllStartingDiscovery;
    private bool _downloadAllDiscoveryFailed;
    private bool _downloadAllSearchCancellationRequested;
    private bool _downloadAllSeedingExistingPosts;

    private sealed record DownloadWorkItem(GalleryPostPreview Preview, int Page);

    private enum NextPageResult { Loaded, End, Failed }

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

        _downloadAllSettings.DownloadExtensions ??= [".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff"];
        _downloadAllSettings.IgnoredExtensions ??= [];

        if (!string.IsNullOrWhiteSpace(_downloadAllSettings.Destination))
        {
            _galleryDestination = _downloadAllSettings.Destination;
            GalleryDestinationButton.Content = Path.GetFileName(
                _galleryDestination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        _desktopComposition.Rule34Provider.SetCredentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
        GalleryDownloadLanesList.ItemsSource = _downloadLanes;
        GalleryDownloadLanesSlider.Value = Math.Clamp(_downloadAllSettings.Lanes, 1, MaxDownloadLanes);
        UpdateDownloadLanesLabel();
        GalleryDownloadLanesSlider.ValueChanged += (_, _) =>
        {
            UpdateDownloadLanesLabel();
            _downloadAllSettings.Lanes = (int)GalleryDownloadLanesSlider.Value;
            SaveDownloadAllSettings();
        };
        UpdateDownloadAllButton();
        if (_downloadAllSettings.Session is { Active: true } session)
            GalleryStatusLabel.Text = $"An unfinished Download all was found (page {session.Page}). Press Resume download all to continue.";
    }

    private void UpdateDownloadLanesLabel() =>
        GalleryDownloadLanesLabel.Text =
            $"Parallel downloads: {(int)GalleryDownloadLanesSlider.Value} (each lane has its own selector and progress bar)";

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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void PersistGalleryDestination(string path)
    {
        _downloadAllSettings.Destination = path;
        SaveDownloadAllSettings();
    }

    private static string NormalizeExtension(string? value)
    {
        var extension = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (extension.Length == 0) return string.Empty;
        return extension.StartsWith('.') ? extension : "." + extension;
    }

    private bool IsDownloadExtensionAllowed(GalleryPost post)
    {
        var extension = NormalizeExtension(post.FileExtension);
        if (extension.Length == 0) return false;
        if (_downloadAllSettings.IgnoredExtensions.Any(value =>
                NormalizeExtension(value).Equals(extension, StringComparison.OrdinalIgnoreCase)))
            return false;
        return _downloadAllSettings.DownloadExtensions.Any(value =>
            NormalizeExtension(value).Equals(extension, StringComparison.OrdinalIgnoreCase));
    }

    private async Task ShowGallerySettingsAsync()
    {
        var dialog = new Window
        {
            Title = "Gallery source settings",
            Width = 560,
            Height = 820,
            MinWidth = 540,
            MinHeight = 650,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#1C1F25")),
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#E8EAF0"))
        };

        var content = new StackPanel { Margin = new Avalonia.Thickness(18), Spacing = 10 };
        content.Children.Add(new TextBlock { Text = "Rule34.xxx API credentials", FontSize = 17, FontWeight = Avalonia.Media.FontWeight.Bold });
        content.Children.Add(new TextBlock
        {
            Text = "Rule34 made API credentials mandatory in August 2025. Create an account and generate the key in Account → Options → API Access Credentials.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#AAB0BC")),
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
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#9299A6")),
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
        var pixivSession = new TextBox { Watermark = _providerSettingsStore.Current.PixivSessionId is null ? "PHPSESSID (optional)" : "Session configured · leave blank to keep", PasswordChar = '●', MinHeight = 36 };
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
        var zerochanUserName = new TextBox { Text = _providerSettingsStore.Current.ZerochanUserName, Watermark = "Zerochan username", MinHeight = 36 };
        content.Children.Add(zerochanUserName);

        content.Children.Add(new TextBlock { Text = "DOWNLOAD EXTENSIONS", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold, Margin = new Avalonia.Thickness(0, 10, 0, 0) });
        content.Children.Add(new TextBlock { Text = "Download is enabled only for checked extensions. Ignore takes priority if both are checked.", FontSize = 10, Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#9299A6")), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var extensionRows = new List<(string Extension, CheckBox Download, CheckBox Ignore)>();
        var extensionPanel = new StackPanel { Spacing = 3 };
        void AddExtensionRow(string extension)
        {
            extension = NormalizeExtension(extension);
            if (extension.Length < 2 || extension.Length > 16 ||
                extension.Skip(1).Any(ch => !char.IsLetterOrDigit(ch)) ||
                extensionRows.Any(row => row.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase)))
                return;
            var download = new CheckBox { Content = "Download", IsChecked = _downloadAllSettings.DownloadExtensions.Any(x => NormalizeExtension(x) == extension), MinWidth = 105 };
            var ignore = new CheckBox { Content = "Ignore", IsChecked = _downloadAllSettings.IgnoredExtensions.Any(x => NormalizeExtension(x) == extension), MinWidth = 90 };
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
                     .Concat(new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff" })
                     .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
            AddExtensionRow(extension);
        var addExtensionRow = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        var customExtension = new TextBox { Watermark = ".jxl or heic", Width = 150, MinHeight = 32 };
        var addExtension = new Button { Content = "Add extension" };
        addExtension.Click += (_, _) =>
        {
            var value = NormalizeExtension(customExtension.Text);
            var before = extensionRows.Count;
            AddExtensionRow(value);
            if (extensionRows.Count > before)
            {
                customExtension.Text = string.Empty;
            }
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
        dialog.Content = content;

        if (!await dialog.ShowDialog<bool>(this)) return;
        var pixivSessionValue = clearPixivSession.IsChecked == true
            ? null
            : string.IsNullOrWhiteSpace(pixivSession.Text)
                ? _providerSettingsStore.Current.PixivSessionId
                : pixivSession.Text.Trim();
        var zerochanNameValue = string.IsNullOrWhiteSpace(zerochanUserName.Text) ? "PictureMobver" : zerochanUserName.Text.Trim();
        try
        {
            _providerSettingsStore.Save(pixivSessionValue, zerochanNameValue);
            _desktopComposition.PixivProvider.SetSessionId(pixivSessionValue);
            _desktopComposition.ZerochanProvider.SetUserName(zerochanNameValue);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
                                   System.Security.Cryptography.CryptographicException or PlatformNotSupportedException)
        {
            GalleryStatusLabel.Text = $"Provider settings were not saved: {ex.Message}";
            return;
        }

        _downloadAllSettings.Rule34ApiKey = string.IsNullOrWhiteSpace(apiKey.Text) ? null : apiKey.Text.Trim();
        _downloadAllSettings.Rule34UserId = string.IsNullOrWhiteSpace(userId.Text) ? null : userId.Text.Trim();
        _downloadAllSettings.DownloadExtensions = extensionRows.Where(row => row.Download.IsChecked == true).Select(row => row.Extension).ToList();
        _downloadAllSettings.IgnoredExtensions = extensionRows.Where(row => row.Ignore.IsChecked == true).Select(row => row.Extension).ToList();
        _desktopComposition.Rule34Provider.SetCredentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
        SaveDownloadAllSettings();
        GalleryStatusLabel.Text = "Pixiv and Zerochan settings saved; provider configuration updated.";
    }

    private GalleryDownloadAllSession CaptureDownloadAllSession(bool active) => new()
    {
        Active = active,
        Tags = [.. _gallerySelectedTags],
        AdvancedQuery = GallerySearchBox.Text?.Trim(),
        SourceIds = [.. _selectedGallerySourceIds],
        Page = _galleryPage,
        PageSize = (int)GalleryPageSizeSlider.Value
    };

    private void UpdateDownloadAllButton()
    {
        GalleryDownloadAllPagesButton.Content = _downloadAllRunning
            ? "Pause download all"
            : _downloadAllSettings.Session is { Active: true } session
                ? $"Resume download all · page {session.Page}"
                : "Download all";
        GalleryDownloadAllStopButton.IsEnabled = _downloadAllRunning ||
            _downloadAllSettings.Session is { Active: true };
    }

    private void AppendDownloadFailure(int page, GalleryPost post, string? error)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{post.SourceId}\t#{post.Id}\tpage {page}\t{post.FileUrl}\t{error}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(_galleryDestination!, "download-all-failed.log"), line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---- session restore ---------------------------------------------------------------------------

    private bool IsSameSearch(GalleryDownloadAllSession session) =>
        session.Tags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(_gallerySelectedTags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase) &&
        string.Equals(session.AdvancedQuery ?? string.Empty, GallerySearchBox.Text?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
        session.SourceIds.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(_selectedGallerySourceIds);

    private Task RestoreDownloadAllSessionAsync(GalleryDownloadAllSession session)
    {
        _gallerySelectedTags.Clear();
        _gallerySelectedTags.AddRange(session.Tags);
        RenderGallerySelectedTags();
        GallerySearchBox.Text = session.AdvancedQuery;
        GalleryPageSizeSlider.Value = Math.Clamp(session.PageSize, GalleryPageSizeSlider.Minimum, GalleryPageSizeSlider.Maximum);

        _selectedGallerySourceIds.Clear();
        foreach (var id in session.SourceIds) _selectedGallerySourceIds.Add(id);
        foreach (var box in GallerySourceSelectors.Children.OfType<CheckBox>())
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
            PauseDownloadAll();
            return;
        }

        await RunDownloadAllAsync();
    }

    private void PauseDownloadAll()
    {
        if (!_downloadAllRunning) return;
        _downloadAllSearchCancellationRequested = true;
        _downloadAllCancellation?.Cancel();
        GalleryStatusLabel.Text = "Pausing Download all… current file will be retried or skipped on resume.";
    }

    private void StopDownloadAll()
    {
        if (_downloadAllRunning)
        {
            _stopDownloadAllRequested = true;
            _downloadAllSearchCancellationRequested = true;
            _downloadAllCancellation?.Cancel();
            GalleryStatusLabel.Text = "Stopping Download all…";
            return;
        }

        _downloadAllSettings.Session = null;
        SaveDownloadAllSettings();
        UpdateDownloadAllButton();
        GalleryDownloadAllProgressLabel.Text = "Download all session stopped";
        GalleryDownloadAllProgressBar.Value = 0;
        GalleryStatusLabel.Text = "Download all session cleared";
    }

    private async Task RunDownloadAllAsync()
    {
        if (_galleryDownloadRunning)
        {
            GalleryStatusLabel.Text = "Pause the persistent queue before starting Download all";
            return;
        }
        if (_gallerySearchInProgress && _downloadAllSettings.Session is { Active: true })
        {
            GalleryStatusLabel.Text = "The previous discovery request is still finishing after pause. Resume when the search settles.";
            return;
        }

        if (_selectedGallerySourceIds.Contains("x") && GetSelectedGalleryProviders().Count > 1)
        {
            GalleryStatusLabel.Text = "Select X by itself; X profile URLs cannot be combined with booru tag searches.";
            return;
        }
        if (_selectedGallerySourceIds.Contains("x") && string.IsNullOrWhiteSpace(GallerySearchBox.Text))
        {
            GalleryStatusLabel.Text = "For X, paste a profile URL or @handle into the Advanced query field.";
            return;
        }

        if (!await EnsureGalleryDestinationAsync()) return;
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
            GalleryStatusLabel.Text = "Run a search first, then press Download all";
            return;
        }

        _ = int.TryParse(GalleryDownloadPageLimitInput.Text, out _downloadAllPageLimit);
        _ = int.TryParse(GalleryDownloadImageLimitInput.Text, out _downloadAllImageLimit);
        _downloadAllPageLimit = Math.Max(0, _downloadAllPageLimit);
        _downloadAllImageLimit = Math.Max(0, _downloadAllImageLimit);

        _downloadAllCancellation = new CancellationTokenSource();
        var token = _downloadAllCancellation.Token;
        _downloadAllRunning = true;
        _stopDownloadAllRequested = false;
        _downloadAllDiscoveryFailed = false;
        _downloadAllSearchCancellationRequested = false;
        _galleryPage = 1;
        var activeSession = CaptureDownloadAllSession(active: true);
        activeSession.Page = 1;
        _downloadAllSettings.Session = activeSession;
        SaveDownloadAllSettings();
        GalleryDownloadAllProgressBar.IsIndeterminate = false;
        GalleryDownloadAllProgressBar.Value = 0;
        GalleryDownloadAllProgressLabel.Text = "Starting downloads while discovery continues…";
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
        var configured = Math.Clamp((int)GalleryDownloadLanesSlider.Value, 1, MaxDownloadLanes);
        var laneCount = Math.Max(1, Math.Min(configured, selectedSourceIds.Select(LaneLimit).DefaultIfEmpty(1).Max()));
        state.AllowedLanes = laneCount;

        _downloadLanes.Clear();
        for (var number = 1; number <= laneCount; number++) _downloadLanes.Add(new DownloadLane(number));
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
                finally { _downloadAllSeedingExistingPosts = false; }
            }

            if (restartDiscovery)
            {
                _downloadAllStartingDiscovery = true;
                try { _ = SearchGalleryAsync(true); }
                finally { _downloadAllStartingDiscovery = false; }
            }
            else if (!_gallerySearchInProgress)
                channel.Writer.TryComplete();

            await Task.WhenAll(workers);
            completed = !token.IsCancellationRequested && !_downloadAllDiscoveryFailed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            GalleryStatusLabel.Text = $"Download all failed: {ex.Message}";
            channel.Writer.TryComplete(ex);
        }
        finally
        {
            channel.Writer.TryComplete();
            foreach (var gate in gates.Values) gate.Dispose();
            foreach (var lane in _downloadLanes) lane.SetIdle();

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
            GalleryDownloadAllProgressBar.IsIndeterminate = false;
            if (completed || _stopDownloadAllRequested)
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
                GalleryDownloadAllProgressLabel.Text = $"Finished · {totals} · {attemptedTotal:N0} discovered";
                GalleryDownloadAllProgressBar.Value = 100;
                GalleryStatusLabel.Text = $"Download all finished · {downloadedTotal:N0} downloaded" +
                    (failedTotal > 0 ? $" · {failedTotal:N0} not downloaded (see download-all-failed.log)" : string.Empty);
            }
            else if (_stopDownloadAllRequested)
            {
                GalleryDownloadAllProgressLabel.Text = $"Stopped · {downloadedTotal:N0} downloaded · session cleared";
                GalleryDownloadAllProgressBar.Value = 0;
                GalleryStatusLabel.Text = "Download all stopped · saved files are kept";
            }
            else if (token.IsCancellationRequested)
            {
                GalleryDownloadAllProgressLabel.Text = $"Paused · {totals}";
                GalleryStatusLabel.Text = $"Download all paused · {downloadedTotal:N0} downloaded. Resume will rediscover from the beginning and skip completed files.";
            }
            else if (_downloadAllDiscoveryFailed)
            {
                GalleryDownloadAllProgressLabel.Text = $"Paused after discovery error · {totals}";
                GalleryStatusLabel.Text = "Gallery discovery failed during Download all. Progress is saved; resume will retry discovery from the beginning.";
            }
        }
    }

    private async Task QueueDiscoveredDownloadAsync(GalleryPostPreview preview, int page)
    {
        var channel = _downloadAllDiscoveryChannel;
        var state = _downloadAllPipelineState;
        if (channel is null || state is null) return;
        if (_downloadAllPageLimit > 0 && page > _downloadAllPageLimit) return;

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
                finally { gate.Release(); }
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

    private sealed record PageDownloadResult(int Downloaded, int Skipped, int Reduced, int Failed);

    private sealed class PageDownloadState
    {
        public int Cursor = -1;
        public int AllowedLanes;
        public long LastBackOffTick;
        public int Total;
        public int Downloaded;
        public int Skipped;
        public int Reduced;
        public int Failed;
        public int Completed =>
            Volatile.Read(ref Downloaded) + Volatile.Read(ref Skipped) +
            Volatile.Read(ref Reduced) + Volatile.Read(ref Failed);
    }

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
        GalleryDownloadAllProgressBar.IsIndeterminate = false;
        var total = Volatile.Read(ref state.Total);
        var completed = state.Completed;
        var downloaded = Volatile.Read(ref state.Downloaded);
        var skipped = Volatile.Read(ref state.Skipped);
        var reduced = Volatile.Read(ref state.Reduced);
        var failed = Volatile.Read(ref state.Failed);
        GalleryDownloadAllProgressBar.Value = total == 0 ? 0 : completed * 100d / total;
        var text = $"Discovered {total:N0} · {completed:N0} completed · {downloaded:N0} new" +
            (skipped > 0 ? $" · {skipped:N0} already on disk" : string.Empty) +
            (reduced > 0 ? $" · {reduced:N0} sample only" : string.Empty) +
            (failed > 0 ? $" · {failed:N0} failed" : string.Empty) +
            $" · {Math.Min(lanes, state.AllowedLanes)} lane(s)";
        GalleryDownloadAllProgressLabel.Text = text;
        GalleryStatusLabel.Text = "Download all · " + text;
    }

    /// <summary>
    /// Downloads one page with several lanes. Every lane takes the next free image in page order, so the page
    /// is still covered front to back; the page is a barrier: the caller only turns to the next page after
    /// every lane has finished, which keeps page navigation exactly as it was.
    /// </summary>
    private async Task<PageDownloadResult> DownloadPageAsync(GalleryPostPreview[] items, int page, CancellationToken token)
    {
        var destination = _galleryDestination!;
        var existing = await Task.Run(() => FindExistingDownloads(destination), token);
        var state = new PageDownloadState { Total = items.Length };
        var pending = new List<int>(items.Length);
        var scheduledTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Length; i++)
        {
            var post = items[i].Post;
            var postStem = $"{post.SourceId}_{post.Id}";
            var targetStem = postStem + (post.IsSample ? GalleryFileNaming.SampleSuffix : string.Empty);
            var localFileExists = items[i].LocalFilePath is { } localPath && File.Exists(localPath);
            var alreadyOnDisk = localFileExists &&
                (existing.Contains(postStem) || existing.Contains(postStem + GalleryFileNaming.SampleSuffix));
            if (alreadyOnDisk || !scheduledTargets.Add(targetStem))
            {
                var isExistingFile = alreadyOnDisk;
                items[i].SetDownloadState(
                    isExistingFile && items[i].LocalFileIsSample
                        ? GalleryDownloadState.ReducedQuality
                        : GalleryDownloadState.Done,
                    message: isExistingFile
                        ? items[i].LocalFileIsSample
                            ? "Local sample file · original is not present"
                            : "Already downloaded · using local file"
                        : "Duplicate post in this page");
                state.Skipped++;
            }
            else
            {
                pending.Add(i);
            }
        }

        if (pending.Count == 0)
        {
            _downloadLanes.Clear();
            ShowPageProgress(page, state, 0);
            return new PageDownloadResult(0, state.Skipped, 0, 0);
        }

        var gates = items.Select(x => x.Post.SourceId).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(id => id, id => new SemaphoreSlim(LaneLimit(id)), StringComparer.OrdinalIgnoreCase);
        var configured = Math.Clamp((int)GalleryDownloadLanesSlider.Value, 1, MaxDownloadLanes);
        var laneCount = Math.Max(1, Math.Min(Math.Min(configured, pending.Count), gates.Keys.Select(LaneLimit).Max()));
        state.AllowedLanes = laneCount;

        _downloadLanes.Clear();
        for (var number = 1; number <= laneCount; number++) _downloadLanes.Add(new DownloadLane(number));
        ShowPageProgress(page, state, laneCount);

        try
        {
            await Task.WhenAll(_downloadLanes.ToArray()
                .Select(lane => RunDownloadLaneAsync(lane, items, pending, page, state, gates, laneCount, token)));
        }
        finally
        {
            foreach (var gate in gates.Values) gate.Dispose();
            foreach (var lane in _downloadLanes) lane.SetIdle();
        }

        return new PageDownloadResult(state.Downloaded, state.Skipped, state.Reduced, state.Failed);
    }

    private async Task RunDownloadLaneAsync(
        DownloadLane lane, GalleryPostPreview[] items, List<int> pending, int page, PageDownloadState state,
        Dictionary<string, SemaphoreSlim> gates, int laneCount, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (lane.Number > Volatile.Read(ref state.AllowedLanes))
            {
                lane.SetIdle("slowed down: the site asked to back off");
                return;
            }

            var next = Interlocked.Increment(ref state.Cursor);
            if (next >= pending.Count)
            {
                lane.SetIdle("done");
                return;
            }

            var index = pending[next];
            var gate = gates[items[index].Post.SourceId];
            await gate.WaitAsync(token);
            try { await DownloadLaneItemAsync(lane, items[index], index, page, state, laneCount, token); }
            finally { gate.Release(); }
        }

        token.ThrowIfCancellationRequested();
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
            GalleryResultsList.SelectedIndex = index;
            GalleryResultsList.ScrollIntoView(index);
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
            if (total > 0) lane.Progress = Math.Clamp(value.BytesReceived * 100d / total, 0d, 100d);
            lane.Title = total > 0
                ? $"{label} · {FormatByteCount(value.BytesReceived)} / {FormatByteCount(total)} · {FormatTransferRate(value.BytesPerSecond)}"
                : $"{label} · {FormatByteCount(value.BytesReceived)} · {FormatTransferRate(value.BytesPerSecond)}";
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
            if (IsThrottlingError(result.Error)) BackOffLanes(state);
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
            await _galleryOutcomeJournal.RecordAsync(post.SourceId, post.Id, 0,
                status, path, error, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            GalleryStatusLabel.Text = $"Outcome journal warning: {ex.Message}";
        }
    }

    // The site pushed back (429/503): retire one lane for the rest of the page, at most once every 5 seconds.
    private static void BackOffLanes(PageDownloadState state)
    {
        var now = Environment.TickCount64;
        if (now - state.LastBackOffTick < 5000) return;
        state.LastBackOffTick = now;
        if (state.AllowedLanes > 1) state.AllowedLanes--;
    }

}
