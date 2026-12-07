using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Net;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// Shared mapping and media-host validation for the two read-only booru APIs.
/// Their search URL and response contracts remain provider-specific.
/// </summary>
public abstract class SimpleBooruGalleryProviderBase : BooruGalleryProviderBase
{
    private readonly string _allowedHost;

    protected SimpleBooruGalleryProviderBase(
        string sourceId, string displayName, string baseUrl, string allowedHost, HttpClient? client)
        : base(sourceId, displayName, baseUrl, client)
    {
        _allowedHost = allowedHost;
    }

    protected bool IsAllowedMediaUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https" } &&
        (uri.Host.Equals(_allowedHost, StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith("." + _allowedHost, StringComparison.OrdinalIgnoreCase));

    protected Uri? ResolveTrustedMedia(string? value)
    {
        var uri = ResolveMedia(value);
        return IsAllowedMediaUri(uri) ? uri : null;
    }

    protected GalleryPost? MapBooruPost(
        JsonElement item,
        string idField,
        string tagsField,
        string widthField,
        string heightField,
        string extensionField)
    {
        var id = Number(item, idField);
        var originalValue = String(item, "file_url");
        var previewValue = String(item, "preview_url") ??
                           String(item, "preview_file_url") ??
                           String(item, "large_file_url") ??
                           String(item, "sample_url") ??
                           originalValue;
        var original = ResolveTrustedMedia(originalValue);
        var preview = ResolveTrustedMedia(previewValue);
        var media = original ?? preview;
        if (id is null || media is null)
            return null;

        var extension = String(item, extensionField);
        if (string.IsNullOrWhiteSpace(extension))
            extension = Path.GetExtension(media.AbsolutePath);

        var post = CreatePost(
            id,
            media.AbsoluteUri,
            preview?.AbsoluteUri ?? media.AbsoluteUri,
            SplitTags(String(item, tagsField)),
            (int?)Number(item, widthField),
            (int?)Number(item, heightField),
            Number(item, "file_size"),
            String(item, "rating"),
            extension);

        if (post is null)
            return null;

        var sample = ResolveTrustedMedia(String(item, "sample_url"));
        return post with
        {
            IsSample = original is null && preview is not null,
            SampleUrl = sample?.AbsoluteUri
        };
    }

    protected void EnsureTrustedMediaUri(Uri mediaUri)
    {
        if (!IsAllowedMediaUri(mediaUri))
            throw new InvalidOperationException(
                $"Media URL host '{mediaUri.Host}' is not allowed for source '{SourceId}'.");
    }

    public override Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        EnsureTrustedMediaUri(mediaUri);
        return base.OpenReadAsync(mediaUri, cancellationToken);
    }

    public override Task<GalleryMediaResponse> OpenDownloadAsync(
        Uri mediaUri, long offset, string? entityTag, DateTimeOffset? lastModified,
        CancellationToken cancellationToken = default)
    {
        EnsureTrustedMediaUri(mediaUri);
        return base.OpenDownloadAsync(mediaUri, offset, entityTag, lastModified, cancellationToken);
    }

    protected static bool TryGetArray(JsonElement root, out JsonElement posts)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            posts = root;
            return true;
        }

        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("post", out posts) &&
            posts.ValueKind == JsonValueKind.Array)
            return true;

        posts = default;
        return false;
    }

    protected static string BuildTagQuery(string tags) => Uri.EscapeDataString(tags.Trim());
}

/// <summary>Konachan Moebooru JSON API adapter.</summary>
public sealed class KonachanGalleryProvider : SimpleBooruGalleryProviderBase
{
    private const int MaximumPageSize = 100;

    public KonachanGalleryProvider(HttpClient? client = null, string baseUrl = "https://konachan.com")
        : base("konachan", "Konachan", baseUrl, new Uri(baseUrl).Host, client)
    {
    }

    public override async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, MaximumPageSize);
        var url = $"post.json?limit={limit}&page={page}&tags={BuildTagQuery(request.Tags ?? string.Empty)}";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (!TryGetArray(document.RootElement, out var posts))
            throw new InvalidDataException("Konachan returned an unexpected post list response.");

        var rawCount = posts.GetArrayLength();
        var results = posts.EnumerateArray()
            .Select(item => MapBooruPost(item, "id", "tags", "width", "height", "file_ext"))
            .Where(post => post is not null)
            .Cast<GalleryPost>()
            .ToArray();

        return new GallerySearchPage(results, page, rawCount >= limit);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Trim().Length < 2)
            return [];

        var url = $"tag.json?limit=12&name={Uri.EscapeDataString(prefix.Trim())}";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        return document.RootElement.EnumerateArray()
            .Select(item => String(item, "name"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray()!;
    }
}

/// <summary>Safebooru read-only Gelbooru 0.2 DAPI adapter.</summary>
public sealed class SafebooruGalleryProvider : SimpleBooruGalleryProviderBase
{
    private const int MaximumPageSize = 1000;

    public SafebooruGalleryProvider(HttpClient? client = null, string baseUrl = "https://safebooru.org")
        : base("safebooru", "Safebooru", baseUrl, new Uri(baseUrl).Host, client)
    {
    }

    public override async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, MaximumPageSize);
        // Safebooru's DAPI pid is zero-based, unlike the page number exposed by the application.
        var pid = page - 1;
        var url = $"index.php?page=dapi&s=post&q=index&json=1&limit={limit}&pid={pid}&tags={BuildTagQuery(request.Tags ?? string.Empty)}";
        using var document = await GetJsonAsync(url, cancellationToken);
        var root = document.RootElement;

        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("success", out var success) &&
            success.ValueKind == JsonValueKind.False)
        {
            var message = String(root, "message") ?? "Safebooru search API reported failure.";
            throw new InvalidDataException(message);
        }

        if (root.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(root.GetString()))
            return new GallerySearchPage([], page, false);

        if (!TryGetArray(root, out var posts))
        {
            // The DAPI may return an empty response for an empty page.
            if (root.ValueKind == JsonValueKind.Null || root.ValueKind == JsonValueKind.Undefined)
                return new GallerySearchPage([], page, false);
            throw new InvalidDataException("Safebooru returned an unexpected DAPI post list response.");
        }

        var rawCount = posts.GetArrayLength();
        var results = posts.EnumerateArray()
            .Select(item => MapBooruPost(item, "id", "tags", "width", "height", "image"))
            .Where(post => post is not null)
            .Cast<GalleryPost>()
            .ToArray();

        return new GallerySearchPage(results, page, rawCount >= limit);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Trim().Length < 2)
            return [];

        var pattern = Uri.EscapeDataString(prefix.Trim() + "%");
        var url = $"index.php?page=dapi&s=tag&q=index&json=1&limit=12&name_pattern={pattern}&orderby=count&order=DESC";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (!TryGetArray(document.RootElement, out var tags))
            return [];

        return tags.EnumerateArray()
            .Select(item => String(item, "name"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray()!;
    }
}
