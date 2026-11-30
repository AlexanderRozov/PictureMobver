using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

/// <summary>Persisted UI state for "Download all": the download folder (asked once) and the running session.</summary>
internal sealed class GalleryDownloadAllSettings
{
    public string? Destination { get; set; }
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
/// "Download all": walks the search result page by page and downloads image after image, strictly one at a
/// time (no queue, no slots). Per image: up to 5 attempts one second apart, then on to the next image; an
/// image that still failed gets a red frame and a line in download-all-failed.log. Per page it first waits
/// for ~90% of the previews, then opens the next page. A rerun skips files that are already on disk.
/// </summary>
public sealed partial class MainWindow
{
    private const double DownloadAllPreviewFraction = 0.9;
    private const int DownloadAllPageAttempts = 5;
    private static readonly TimeSpan DownloadAllPreviewTimeout = TimeSpan.FromSeconds(90);

    private static readonly string DownloadAllSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PictureMobver", "gallery-download-all.json");

    private readonly SequentialPostDownloader _postDownloader = new();
    private GalleryDownloadAllSettings _downloadAllSettings = new();
    private CancellationTokenSource? _downloadAllCancellation;
    private bool _downloadAllRunning;
    private bool _downloadAllNavigating;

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

        UpdateDownloadAllButton();
        if (_downloadAllSettings.Session is { Active: true } session)
            GalleryStatusLabel.Text = $"An unfinished Download all was found (page {session.Page}). Press Resume download all to continue.";
    }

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

    private GalleryDownloadAllSession CaptureDownloadAllSession(bool active) => new()
    {
        Active = active,
        Tags = [.. _gallerySelectedTags],
        AdvancedQuery = GallerySearchBox.Text?.Trim(),
        SourceIds = [.. _selectedGallerySourceIds],
        Page = _galleryPage,
        PageSize = (int)GalleryPageSizeSlider.Value
    };

    private void UpdateDownloadAllButton() =>
        GalleryDownloadAllPagesButton.Content = _downloadAllRunning
            ? "Stop download all"
            : _downloadAllSettings.Session is { Active: true } session
                ? $"Resume download all · page {session.Page}"
                : "Download all";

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
            StopDownloadAll();
            return;
        }

        await RunDownloadAllAsync();
    }

    private void StopDownloadAll()
    {
        _downloadAllCancellation?.Cancel();
        GalleryStatusLabel.Text = "Stopping… progress is saved, press Resume download all to continue.";
    }

    private async Task RunDownloadAllAsync()
    {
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
        UpdateDownloadAllButton();

        _ = int.TryParse(GalleryDownloadPageLimitInput.Text, out var pageLimit);
        _ = int.TryParse(GalleryDownloadImageLimitInput.Text, out var imageLimit);
        var completedPages = 0;
        var attemptedTotal = 0;
        var downloadedTotal = 0;
        var failedTotal = 0;
        var finished = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var page = _galleryPage;
                var items = _galleryPosts.ToArray();
                _downloadAllSettings.Session = CaptureDownloadAllSession(active: true);
                SaveDownloadAllSettings();

                await WaitForPreviewsAsync(items, page, token);

                if (imageLimit > 0)
                {
                    var remaining = imageLimit - attemptedTotal;
                    if (remaining <= 0) { finished = true; break; }
                    if (items.Length > remaining) items = items[..remaining];
                }

                var (downloaded, failed) = await DownloadPageAsync(items, page, token);
                attemptedTotal += items.Length;
                downloadedTotal += downloaded;
                failedTotal += failed;

                completedPages++;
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
            _downloadAllSettings.Session = finished ? null : CaptureDownloadAllSession(active: true);
            SaveDownloadAllSettings();
            UpdateDownloadAllButton();
            if (finished)
                GalleryStatusLabel.Text = $"Download all finished · {downloadedTotal} downloaded" +
                    (failedTotal > 0 ? $" · {failedTotal} not downloaded (see download-all-failed.log)" : string.Empty);
            else if (token.IsCancellationRequested)
                GalleryStatusLabel.Text = $"Download all stopped on page {_galleryPage} · {downloadedTotal} downloaded" +
                    (failedTotal > 0 ? $" · {failedTotal} not downloaded" : string.Empty) +
                    ". Press Resume download all to continue.";
        }
    }

    /// <summary>Waits until about 90% of the page's previews are loaded (or every preview has settled).</summary>
    private async Task WaitForPreviewsAsync(IReadOnlyList<GalleryPostPreview> items, int page, CancellationToken token)
    {
        var deadline = DateTime.UtcNow + DownloadAllPreviewTimeout;
        var required = (int)Math.Ceiling(items.Count * DownloadAllPreviewFraction);
        while (!token.IsCancellationRequested)
        {
            var loaded = items.Count(x => x.Thumbnail is not null);
            var failed = items.Count(x => x.ThumbnailFailed);
            GalleryStatusLabel.Text = $"Download all · page {page} · previews {loaded}/{items.Count} loaded" +
                (failed > 0 ? $" · {failed} failed" : string.Empty);
            if (loaded >= required || loaded + failed >= items.Count || DateTime.UtcNow >= deadline) return;
            await Task.Delay(250, token);
        }
    }

    /// <summary>One image after another: select it, download it (5 attempts), mark it red if it failed.</summary>
    private async Task<(int Downloaded, int Failed)> DownloadPageAsync(
        GalleryPostPreview[] items, int page, CancellationToken token)
    {
        var downloaded = 0;
        var failed = 0;
        for (var i = 0; i < items.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[i];
            GalleryResultsList.SelectedIndex = i;
            GalleryResultsList.ScrollIntoView(i);

            var label = $"Download all · page {page} · image {i + 1}/{items.Length} · {item.Post.SourceId} #{item.Post.Id}";
            GalleryStatusLabel.Text = label;
            var attempts = new Progress<PostDownloadAttempt>(attempt =>
                GalleryStatusLabel.Text = attempt.Attempt == 1
                    ? label
                    : $"{label} · attempt {attempt.Attempt}/{attempt.MaxAttempts} · {attempt.PreviousError}");

            var result = await _postDownloader.DownloadAsync(
                _galleryProviders.GetRequired(item.Post.SourceId), item.Post, _galleryDestination!, attempts, token);

            item.DownloadFailed = !result.Succeeded;
            item.DownloadError = result.Error;
            if (result.Succeeded)
            {
                downloaded++;
            }
            else
            {
                failed++;
                AppendDownloadFailure(page, item.Post, result.Error);
            }
        }

        return (downloaded, failed);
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
