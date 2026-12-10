using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources.ProvidersBase;
using System.Net;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources.Gelboru;

/// <summary>Gelbooru 0.2 DAPI provider with JSON/XML response compatibility.</summary>
public class GelbooruGalleryProvider : BooruGalleryProviderBase
{
    public GelbooruGalleryProvider(HttpClient? client = null)
        : this("gelbooru", "Gelbooru", "https://gelbooru.com", client) { }

    protected GelbooruGalleryProvider(string sourceId, string displayName, string baseUrl, HttpClient? client)
        : base(sourceId, displayName, baseUrl, client)
    {
    }

    protected override void ConfigureRequest(HttpRequestMessage request)
    {
        request.Headers.Referrer = BaseUri;
        request.Headers.TryAddWithoutValidation("Cookie", "fringeBenefits=yup");
    }

    protected virtual string HtmlSearchBaseUrl => BaseUri.AbsoluteUri;
    protected virtual bool AllowHtmlFallbackForAuthentication => true;
    protected virtual string AddApiCredentials(string relativeUrl) => relativeUrl;

    protected string BuildPostSearchUrl(GallerySearchRequest request, bool json)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 100);
        var tags = (request.Tags ?? string.Empty)
            .Replace("order:", "sort:", StringComparison.OrdinalIgnoreCase);
        if (tags.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(x => x.StartsWith("fav:", StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException("Gelbooru DAPI cannot search favorites; use a normal tag query.");
        var url = $"index.php?page=dapi&s=post&q=index&limit={limit}&pid={page - 1}&tags={Uri.EscapeDataString(tags)}";
        return AddApiCredentials(json ? url + "&json=1" : url);
    }

    public override async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var jsonUrl = BuildPostSearchUrl(request, json: true);
        try
        {
            using var json = await GetJsonAsync(jsonUrl, cancellationToken);
            return GelbooruResponseParser.ParseJsonPosts(json.RootElement, page, request.PageSize, ResolveMedia, CreatePost);
        }
        catch (JsonException)
        {
            // Some older mirrors still expose the DAPI XML representation. If the response
            // is a challenge page rather than XML, fall back to the public HTML listing.
            try
            {
                return GelbooruResponseParser.ParseXmlPosts(await GetTextAsync(BuildPostSearchUrl(request, json: false), cancellationToken), page, request.PageSize, ResolveMedia, CreatePost);
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException)
            {
                return await SearchHtmlAsync(request, page, cancellationToken);
            }
            catch (HttpRequestException ex) when (
                AllowHtmlFallbackForAuthentication &&
                (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                return await SearchHtmlAsync(request, page, cancellationToken);
            }
        }
        catch (InvalidDataException)
        {
            return await SearchHtmlAsync(request, page, cancellationToken);
        }
        catch (HttpRequestException ex) when (
            AllowHtmlFallbackForAuthentication &&
            (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
        {
            // Some Gelbooru deployments allow public HTML search when DAPI authentication is unavailable.
            return await SearchHtmlAsync(request, page, cancellationToken);
        }
        // Do not fan out to XML and HTML endpoints after 429/5xx/network errors:
        // retrying the same search against multiple endpoints amplifies load.

    }

    private async Task<GallerySearchPage> SearchHtmlAsync(
        GallerySearchRequest request, int page, CancellationToken cancellationToken)
    {
        const int htmlPageSize = 42;
        var tags = (request.Tags ?? string.Empty).Replace("order:", "sort:", StringComparison.OrdinalIgnoreCase);
        var offset = (page - 1) * htmlPageSize;
        var htmlUrl = new Uri(new Uri(HtmlSearchBaseUrl),
            $"index.php?page=post&s=list&tags={Uri.EscapeDataString(tags)}&pid={offset}").AbsoluteUri;
        var html = System.Net.WebUtility.HtmlDecode(await GetTextAsync(htmlUrl, cancellationToken));
        return GelbooruResponseParser.ParseHtmlSearch(html, page, offset, ResolveMedia, CreatePost);
    }

    public override async Task<string> DownloadResumableAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.DownloadResumableAsync(post, destinationDirectory, progress, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            var candidates = await ResolveOriginalMediaUrlsAsync(post, cancellationToken);
            HttpRequestException lastNotFound = ex;
            foreach (var candidate in candidates)
            {
                var correctedPost = post with
                {
                    FileUrl = candidate.AbsoluteUri,
                    FileExtension = Path.GetExtension(candidate.AbsolutePath) is { Length: > 1 } extension
                        ? extension : post.FileExtension
                };
                try
                {
                    return await base.DownloadResumableAsync(correctedPost, destinationDirectory, progress, cancellationToken);
                }
                catch (HttpRequestException retryError) when (retryError.StatusCode == HttpStatusCode.NotFound)
                {
                    lastNotFound = retryError;
                }
            }

            if (!string.IsNullOrWhiteSpace(post.SampleUrl) &&
                Uri.TryCreate(post.SampleUrl, UriKind.Absolute, out var sampleUri) &&
                sampleUri.Scheme == Uri.UriSchemeHttps &&
                !string.Equals(sampleUri.AbsoluteUri, post.FileUrl, StringComparison.OrdinalIgnoreCase))
            {
                var samplePost = post with
                {
                    FileUrl = sampleUri.AbsoluteUri,
                    FileExtension = Path.GetExtension(sampleUri.AbsolutePath) is { Length: > 1 } sampleExtension
                        ? sampleExtension : post.FileExtension,
                    IsSample = true
                };
                try
                {
                    return await base.DownloadResumableAsync(samplePost, destinationDirectory, progress, cancellationToken);
                }
                catch (HttpRequestException sampleError) when (sampleError.StatusCode == HttpStatusCode.NotFound)
                {
                    lastNotFound = sampleError;
                }
            }
            throw new HttpRequestException(
                $"Gelbooru post #{post.Id}: indexed original, alternate URLs and sample returned 404. URL: {post.FileUrl}",
                lastNotFound, HttpStatusCode.NotFound);
        }
    }

    public override async Task<string> DownloadWithProgressAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.DownloadWithProgressAsync(post, destinationDirectory, progress, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            var candidates = await ResolveOriginalMediaUrlsAsync(post, cancellationToken);
            HttpRequestException lastNotFound = ex;
            foreach (var candidate in candidates)
            {
                var correctedPost = post with
                {
                    FileUrl = candidate.AbsoluteUri,
                    FileExtension = Path.GetExtension(candidate.AbsolutePath) is { Length: > 1 } extension
                        ? extension
                        : post.FileExtension
                };
                try
                {
                    return await base.DownloadWithProgressAsync(correctedPost, destinationDirectory, progress, cancellationToken);
                }
                catch (HttpRequestException retryError) when (retryError.StatusCode == HttpStatusCode.NotFound)
                {
                    lastNotFound = retryError;
                }
            }

            if (!string.IsNullOrWhiteSpace(post.SampleUrl) &&
                Uri.TryCreate(post.SampleUrl, UriKind.Absolute, out var sampleUri) &&
                sampleUri.Scheme == Uri.UriSchemeHttps &&
                !string.Equals(sampleUri.AbsoluteUri, post.FileUrl, StringComparison.OrdinalIgnoreCase))
            {
                var samplePost = post with
                {
                    FileUrl = sampleUri.AbsoluteUri,
                    FileExtension = Path.GetExtension(sampleUri.AbsolutePath) is { Length: > 1 } sampleExtension
                        ? sampleExtension
                        : post.FileExtension,
                    IsSample = true
                };
                try
                {
                    return await base.DownloadWithProgressAsync(samplePost, destinationDirectory, progress, cancellationToken);
                }
                catch (HttpRequestException sampleError) when (sampleError.StatusCode == HttpStatusCode.NotFound)
                {
                    lastNotFound = sampleError;
                }
            }

            throw new HttpRequestException(
                $"Gelbooru post #{post.Id}: the indexed original, post-page candidates and sample returned 404. Indexed URL: {post.FileUrl}",
                lastNotFound, HttpStatusCode.NotFound);
        }
    }

    /// <summary>Returns alternative original-media URLs discovered on the post page after the indexed URL fails.</summary>
    public override async Task<IReadOnlyList<Uri>> ResolveOriginalMediaUrlsAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        string detailHtml;
        try
        {
            detailHtml = await GetTextAsync(
                $"index.php?page=post&s=view&id={post.Id}", cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        return GelbooruResponseParser.ExtractOriginalMediaUrls(BaseUri, post, detailHtml);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2) return [];
        var url = AddApiCredentials($"index.php?page=dapi&s=tag&q=index&json=1&limit=12&name_pattern={Uri.EscapeDataString(prefix + "%")}&orderby=count&order=DESC");
        try
        {
            using var json = await GetJsonAsync(url, cancellationToken);
            var root = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement :
                json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("tag", out var tags) ? tags : default;
            if (root.ValueKind != JsonValueKind.Array) return [];
            return root.EnumerateArray().Select(x => String(x, "name"))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray()!;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return [];
        }
    }
}
