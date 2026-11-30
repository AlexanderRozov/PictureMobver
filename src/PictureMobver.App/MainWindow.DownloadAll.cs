using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

/// <summary>Persisted UI state for "Download all": the download folder (asked once) and the running session.</summary>
internal sealed class GalleryDownloadAllSettings
{
    public string? Destination { get; set; }
    public string? Rule34ApiKey { get; set; }
    public string? Rule34UserId { get; set; }
    public int Lanes { get; set; } = 3;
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
/// "Download all": walks the search result page by page and uses bounded per-source lanes. Each post is
/// retried independently; Booru/Danbooru providers use the shared resumable transfer engine. A pause or
/// process restart reopens the saved page, skips completed outputs and resumes validated partial files.
/// Per page it first waits for ~90% of previews, then opens the next page.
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

        if (!string.IsNullOrWhiteSpace(_downloadAllSettings.Destination))
        {
            _galleryDestination = _downloadAllSettings.Destination;
            GalleryDestinationButton.Content = Path.GetFileName(
                _galleryDestination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        _rule34Provider.SetCredentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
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
            $"Parallel downloads: {(int)GalleryDownloadLanesSlider.Value} (each lane has its own selector and progress bar; applies from the next page)";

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

    private async Task ShowGallerySettingsAsync()
    {
        var dialog = new Window
        {
            Title = "Gallery source settings",
            Width = 560,
            Height = 330,
            MinWidth = 500,
            CanResize = false,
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
        _downloadAllSettings.Rule34ApiKey = string.IsNullOrWhiteSpace(apiKey.Text) ? null : apiKey.Text.Trim();
        _downloadAllSettings.Rule34UserId = string.IsNullOrWhiteSpace(userId.Text) ? null : userId.Text.Trim();
        _rule34Provider.SetCredentials(_downloadAllSettings.Rule34ApiKey, _downloadAllSettings.Rule34UserId);
        SaveDownloadAllSettings();
        GalleryStatusLabel.Text = _rule34Provider.HasCredentials
            ? "Rule34 API credentials saved"
            : "Rule34 credentials cleared · Rule34 search is disabled until credentials are entered";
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

    private async Task RestoreDownloadAllSessionAsync(GalleryDownloadAllSession session)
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

        _galleryPage = Math.Max(1, session.Page);
        await SearchGalleryAsync(false, 1);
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
        _downloadAllCancellation?.Cancel();
        GalleryStatusLabel.Text = "Pausing Download all… current file will be retried or skipped on resume.";
    }

    private void StopDownloadAll()
    {
        if (_downloadAllRunning)
        {
            _stopDownloadAllRequested = true;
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
        if (_gallerySearchInProgress)
        {
            GalleryStatusLabel.Text = "Wait until all gallery pages are loaded before starting Download all";
            return;
        }

        // The folder is chosen once and remembered between runs.
        if (!await EnsureGalleryDestinationAsync()) return;

        if (_downloadAllSettings.Session is { Active: true } saved &&
            (_galleryPosts.Count == 0 || (IsSameSearch(saved) && _galleryPage != saved.Page)))
            await RestoreDownloadAllSessionAsync(saved);

        if (_galleryPosts.Count == 0)
        {
            GalleryStatusLabel.Text = "Run a search first, then press Download all";
            return;
        }

        _downloadAllCancellation = new CancellationTokenSource();
        var token = _downloadAllCancellation.Token;
        _downloadAllRunning = true;
        _stopDownloadAllRequested = false;
        GalleryDownloadAllProgressBar.IsIndeterminate = false;
        GalleryDownloadAllProgressBar.Value = 0;
        GalleryDownloadAllProgressLabel.Text = "Preparing sequential download…";
        UpdateDownloadAllButton();

        _ = int.TryParse(GalleryDownloadPageLimitInput.Text, out var pageLimit);
        _ = int.TryParse(GalleryDownloadImageLimitInput.Text, out var imageLimit);
        var completedPages = 0;
        var attemptedTotal = 0;
        var downloadedTotal = 0;
        var failedTotal = 0;
        var skippedTotal = 0;
        var reducedTotal = 0;
        var finished = false;
        string Totals() => $"{downloadedTotal:N0} downloaded" +
            (skippedTotal > 0 ? $" · {skippedTotal:N0} already on disk" : string.Empty) +
            (reducedTotal > 0 ? $" · {reducedTotal:N0} sample only" : string.Empty) +
            $" · {failedTotal:N0} failed";
        try
        {
            while (!token.IsCancellationRequested)
            {
                var page = _galleryPage;
                var items = _galleryPosts.ToArray();
                _downloadAllSettings.Session = CaptureDownloadAllSession(active: true);
                SaveDownloadAllSettings();

                await WaitForPreviewsAsync(items, token);

                if (imageLimit > 0)
                {
                    var remaining = imageLimit - attemptedTotal;
                    if (remaining <= 0) { finished = true; break; }
                    if (items.Length > remaining) items = items[..remaining];
                }

                var pageResult = await DownloadPageAsync(items, page, token);
                attemptedTotal += items.Length;
                downloadedTotal += pageResult.Downloaded;
                skippedTotal += pageResult.Skipped;
                reducedTotal += pageResult.Reduced;
                failedTotal += pageResult.Failed;

                completedPages++;
                GalleryDownloadAllProgressLabel.Text =
                    $"Page {page} completed · {Totals()} · {attemptedTotal:N0} images";
                GalleryDownloadAllProgressBar.Value = 100;
                if (!_galleryHasMore || (pageLimit > 0 && completedPages >= pageLimit) ||
                    (imageLimit > 0 && attemptedTotal >= imageLimit))
                {
                    finished = true;
                    break;
                }

                GalleryStatusLabel.Text = $"Download all · page {page} done · opening page {page + 1}…";
                var next = await GoToNextPageAsync(page, token);
                if (next == NextPageResult.End) { finished = true; break; }
                if (next == NextPageResult.Failed)
                {
                    GalleryStatusLabel.Text = $"Could not open page {page + 1} after {DownloadAllPageAttempts} attempts. Progress is saved; press Resume download all.";
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { GalleryStatusLabel.Text = $"Download all failed: {ex.Message}"; }
        finally
        {
            _downloadAllRunning = false;
            _downloadAllCancellation?.Dispose();
            _downloadAllCancellation = null;
            GalleryDownloadAllProgressBar.IsIndeterminate = false;
            _downloadAllSettings.Session = finished || _stopDownloadAllRequested
                ? null
                : CaptureDownloadAllSession(active: true);
            SaveDownloadAllSettings();
            UpdateDownloadAllButton();
            if (finished)
            {
                GalleryDownloadAllProgressLabel.Text =
                    $"Finished · {Totals()} · {completedPages:N0} pages";
                GalleryStatusLabel.Text = $"Download all finished · {downloadedTotal} downloaded" +
                    (failedTotal > 0 ? $" · {failedTotal} not downloaded (see download-all-failed.log)" : string.Empty);
            }
            else if (_stopDownloadAllRequested)
            {
                GalleryDownloadAllProgressLabel.Text = $"Stopped · {downloadedTotal:N0} downloaded · session cleared";
                GalleryDownloadAllProgressBar.Value = 0;
                GalleryStatusLabel.Text = "Download all stopped · saved files are kept";
            }
            else if (token.IsCancellationRequested)
            {
                GalleryDownloadAllProgressLabel.Text =
                    $"Paused on page {_galleryPage} · {Totals()}";
                GalleryStatusLabel.Text = $"Download all paused on page {_galleryPage} · {downloadedTotal} downloaded" +
                    (failedTotal > 0 ? $" · {failedTotal} not downloaded" : string.Empty) +
                    ". Press Resume download all to continue.";
            }
        }
    }

    /// <summary>
    /// Waits until every preview has either been fetched successfully or reached its final
    /// failed state. Do not test Thumbnail here: the decoded Bitmap is intentionally evicted
    /// by the LRU cache and is not required by the download pipeline.
    /// </summary>
    private async Task WaitForPreviewsAsync(IReadOnlyList<GalleryPostPreview> items, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var loaded = items.Count(x => x.ThumbnailLoaded);
            var failed = items.Count(x => x.ThumbnailFailed && !x.ThumbnailLoaded);
            var settled = loaded + failed;
            var pending = Math.Max(0, items.Count - settled);

            GalleryStatusLabel.Text = $"Preparing downloads · previews {settled}/{items.Count} ready";
            GalleryDownloadAllProgressBar.IsIndeterminate = false;
            GalleryDownloadAllProgressBar.Value = items.Count == 0 ? 100 : settled * 100d / items.Count;
            GalleryDownloadAllProgressLabel.Text =
                $"Waiting for previews · {loaded} fetched · {failed} unavailable · {pending} pending";

            if (pending == 0) return;
            await Task.Delay(250, token);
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
        public int Completed => Downloaded + Skipped + Reduced + Failed;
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

    /// <summary>Names of files already in the folder ("danbooru_123"), read once per page without any network.</summary>
    private static HashSet<string> FindExistingDownloads(string directory)
    {
        var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                stems.Add(Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return stems;
    }

    private void ShowPageProgress(int page, PageDownloadState state, int lanes)
    {
        GalleryDownloadAllProgressBar.IsIndeterminate = false;
        GalleryDownloadAllProgressBar.Value = state.Total == 0 ? 0 : state.Completed * 100d / state.Total;
        var text = $"Page {page} · {state.Completed}/{state.Total} · {state.Downloaded} new" +
            (state.Skipped > 0 ? $" · {state.Skipped} already on disk" : string.Empty) +
            (state.Reduced > 0 ? $" · {state.Reduced} sample only" : string.Empty) +
            (state.Failed > 0 ? $" · {state.Failed} failed" : string.Empty) +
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
            if (existing.Contains(postStem) ||
                existing.Contains(postStem + GalleryFileNaming.SampleSuffix) ||
                !scheduledTargets.Add(targetStem))
            {
                items[i].SetDownloadState(GalleryDownloadState.Done,
                    message: existing.Contains(postStem) || existing.Contains(postStem + GalleryFileNaming.SampleSuffix)
                        ? "Already downloaded"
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
        if (lane.Number == 1)
        {
            // Only lane 1 drives the real selection (and thus the large preview); the others use tile markers.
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
            state.Failed++;
            item.SetDownloadState(GalleryDownloadState.Failed, message: result.Error);
            AppendDownloadFailure(page, post, result.Error);
            if (IsThrottlingError(result.Error)) BackOffLanes(state);
        }
        else if (result.IsReducedQuality)
        {
            state.Reduced++;
            const string note = "the original is unavailable (404); a smaller sample was saved instead";
            item.SetDownloadState(GalleryDownloadState.ReducedQuality, message: note);
            AppendDownloadFailure(page, post, note);
        }
        else
        {
            state.Downloaded++;
            item.SetDownloadState(GalleryDownloadState.Done);
        }

        lane.Progress = 100;
        lane.IsIndeterminate = false;
        ShowPageProgress(page, state, laneCount);
    }

    // The site pushed back (429/503): retire one lane for the rest of the page, at most once every 5 seconds.
    private static void BackOffLanes(PageDownloadState state)
    {
        var now = Environment.TickCount64;
        if (now - state.LastBackOffTick < 5000) return;
        state.LastBackOffTick = now;
        if (state.AllowedLanes > 1) state.AllowedLanes--;
    }

    private async Task<NextPageResult> GoToNextPageAsync(int currentPage, CancellationToken token)
    {
        for (var attempt = 1; attempt <= DownloadAllPageAttempts && !token.IsCancellationRequested; attempt++)
        {
            var before = _galleryPosts.FirstOrDefault();
            _downloadAllNavigating = true;
            try
            {
                _galleryPage = currentPage + 1;
                await SearchGalleryAsync(false, currentPage);
            }
            finally { _downloadAllNavigating = false; }

            if (_galleryPage == currentPage + 1)
            {
                if (_galleryPosts.Count == 0) return NextPageResult.End;
                if (!ReferenceEquals(before, _galleryPosts.FirstOrDefault())) return NextPageResult.Loaded;
            }

            // The search is slow or failed: wait a little longer each time and try again.
            _galleryPage = currentPage;
            await Task.Delay(TimeSpan.FromSeconds(2 * attempt), token);
        }

        return NextPageResult.Failed;
    }
}
