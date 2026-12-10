using System.Net;
using System.Text.RegularExpressions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources.EHentai;

/// <summary>
/// Stateless HTML parsing for e-hentai.org pages (search listing, gallery listing, image page).
/// Keeps the provider free of regular expressions so every pattern can be tested against saved markup.
/// </summary>
internal static class EHentaiHtmlParser
{
    private const RegexOptions IgnoreCaseSingleLine = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static readonly Regex BareNextLink = new(
        @"<a\b[^>]*\bid=[""']unext[""'][^>]*\bhref=[""'](?<url>[^""']+)[""']", IgnoreCaseSingleLine);

    private static readonly Regex NextLinkTag = new(
        @"<a\b(?=[^>]*\bid\s*=\s*[""']unext[""'])(?=[^>]*\bhref\s*=\s*[""'](?<url>[^""']+)[""'])[^>]*>",
        IgnoreCaseSingleLine);

    private static readonly Regex NumericPagerNext = new(
        @"<a\b(?=[^>]*\bhref\s*=\s*[""'](?<url>[^""']+[?&]p=[0-9]+[^""']*)[""'])[^>]*>\s*(?:&gt;|>)\s*</a>",
        IgnoreCaseSingleLine);

    private static readonly Regex ImagePageLink = new(
        @"href\s*=\s*[""'](?<url>(?:(?:https?:)?//[^""']+)?/s/[^""']+)[""']", IgnoreCaseSingleLine);

    private static readonly Regex GalleryLink = new(
        @"href=[""'](?<url>(?:(?:https?:)?//[^""']+)?/g/(?<id>\d+)/(?<token>[^/""']+)/?)[^""']*[""']",
        RegexOptions.IgnoreCase);

    private static readonly Regex GalleryTitle = new(
        @"<div\b[^>]*class=[""'][^""']*\bglink\b[^""']*[""'][^>]*>(?<title>.*?)</div>", IgnoreCaseSingleLine);

    private static readonly Regex ImgTag = new(@"<img\b[^>]*>", IgnoreCaseSingleLine);
    private static readonly Regex AnyTag = new(@"<.*?>", RegexOptions.Compiled);
    private static readonly Regex MainImageTag = new(
        @"<img\b(?=[^>]*\bid\s*=\s*[""']img[""'])[^>]*>", IgnoreCaseSingleLine);

    private static readonly Regex OpenGraphImage = new(
        @"<meta\b(?=[^>]*\bproperty\s*=\s*[""']og:image[""'])(?=[^>]*\bcontent\s*=\s*[""'](?<url>[^""']+)[""'])[^>]*>",
        IgnoreCaseSingleLine);

    private static readonly Regex[] ExpectedCountPatterns =
    [
        // Gallery metadata row: <td class="gdt2">1,118 pages</td>.
        new(@">\s*(?<count>[0-9][0-9,]*)\s+pages?\s*<", RegexOptions.IgnoreCase),
        // Thumbnail summary: <p class="gpc">Showing 1 - 400 of 1,118 images</p>.
        new(@"\bof\s+(?<count>[0-9][0-9,]*)\s+(?:images?|pages?)\b", RegexOptions.IgnoreCase)
    ];

    /// <summary>Resolves a site-relative or absolute URL and rejects anything outside the site over https.</summary>
    public static Uri ResolveSitePage(Uri baseUri, string value)
    {
        var uri = new Uri(baseUri, value);
        if (uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals(baseUri.Host, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("E-Hentai returned an unexpected gallery page URL.");
        return uri;
    }

    public static bool IsBandwidthLimitPage(string html)
    {
        var normalized = WebUtility.HtmlDecode(html);
        return normalized.Contains("509 bandwidth limit", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("bandwidth limit exceeded", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("exceeded your bandwidth", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("temporarily unavailable due to bandwidth", StringComparison.OrdinalIgnoreCase);
    }

    public static int? ParseExpectedImageCount(string html)
    {
        foreach (var pattern in ExpectedCountPatterns)
        {
            var match = pattern.Match(html);
            if (!match.Success) continue;
            if (int.TryParse(match.Groups["count"].Value,
                    System.Globalization.NumberStyles.AllowThousands,
                    System.Globalization.CultureInfo.InvariantCulture, out var count) && count > 0)
                return count;
        }
        return null;
    }

    public static IEnumerable<string> ExtractImagePageUrls(Uri baseUri, string html)
    {
        foreach (Match match in ImagePageLink.Matches(html))
            yield return ResolveSitePage(baseUri, WebUtility.HtmlDecode(match.Groups["url"].Value)).AbsoluteUri;
    }

    /// <summary>Search listing cursor: the explicit "Next" anchor (id="unext"), resolved against the site root.</summary>
    public static string? GetSearchNextUrl(Uri baseUri, string html)
    {
        var match = BareNextLink.Match(html);
        return match.Success
            ? ResolveSitePage(baseUri, WebUtility.HtmlDecode(match.Groups["url"].Value)).AbsoluteUri
            : null;
    }

    public static bool HasSearchNextPage(string html) =>
        Regex.IsMatch(html, @"<a\b[^>]*\bid=[""']unext[""'][^>]*\bhref=[""']", IgnoreCaseSingleLine);

    /// <summary>
    /// Next gallery listing page: an explicit id="unext" anchor, otherwise the right arrow of the numeric
    /// pager (table.ptt). A relative href is resolved against the page that contained it.
    /// </summary>
    public static string? GetNextGalleryPageUrl(Uri baseUri, string html, string? currentPageUrl = null)
    {
        var match = NextLinkTag.Match(html);
        if (!match.Success) match = NumericPagerNext.Match(html);
        if (!match.Success) return null;

        var rawUrl = WebUtility.HtmlDecode(match.Groups["url"].Value);
        if (currentPageUrl is not null)
            rawUrl = new Uri(new Uri(currentPageUrl, UriKind.Absolute), rawUrl).AbsoluteUri;
        return ResolveSitePage(baseUri, rawUrl).AbsoluteUri;
    }

    /// <summary>Raw image URL candidates from an image page (/s/...): img#img attributes, then og:image.</summary>
    public static IReadOnlyList<string> ExtractImageCandidates(string imageHtml)
    {
        var candidates = new List<string>();
        var imageTag = MainImageTag.Match(imageHtml);
        if (imageTag.Success)
        {
            // img#img src is the real image; lazy-load attributes are fallbacks only.
            foreach (var attribute in new[] { "src", "srcset", "data-src" })
            {
                var match = Regex.Match(imageTag.Value,
                    $@"(?<![\w-]){attribute}\s*=\s*[""'](?<value>[^""']+)[""']", RegexOptions.IgnoreCase);
                if (!match.Success) continue;

                var value = WebUtility.HtmlDecode(match.Groups["value"].Value).Trim();
                if (attribute == "srcset")
                    value = value.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(item => item.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
                        .FirstOrDefault(item => !string.IsNullOrWhiteSpace(item)) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(value)) candidates.Add(value);
            }
        }

        var og = OpenGraphImage.Match(imageHtml);
        if (og.Success) candidates.Add(WebUtility.HtmlDecode(og.Groups["url"].Value).Trim());
        return candidates;
    }

    /// <summary>Keeps only external https image hosts; drops site pages (/s/, /g/) and the site itself.</summary>
    public static IReadOnlyList<Uri> FilterImageCandidates(
        Uri baseUri, string imagePageUrl, IEnumerable<string> candidates)
    {
        var resolved = new List<Uri>();
        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(new Uri(imagePageUrl), candidate, out var mediaUri)) continue;
            if (mediaUri.Scheme != Uri.UriSchemeHttps ||
                mediaUri.Host.Equals(baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
                mediaUri.AbsolutePath.Contains("/s/", StringComparison.OrdinalIgnoreCase) ||
                mediaUri.AbsolutePath.Contains("/g/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!resolved.Any(existing => existing == mediaUri)) resolved.Add(mediaUri);
        }
        return resolved;
    }

    /// <summary>Gallery rows of a search listing page. <paramref name="resolveMedia"/> maps a thumbnail URL to an absolute one.</summary>
    public static List<GalleryPost> ParseSearchResults(
        string sourceId, Uri baseUri, string html, Func<string, Uri?> resolveMedia)
    {
        var results = new List<GalleryPost>();
        foreach (Match match in GalleryLink.Matches(html))
        {
            if (!long.TryParse(match.Groups["id"].Value, out var id)) continue;

            var rowStart = html.LastIndexOf("<tr", match.Index, StringComparison.OrdinalIgnoreCase);
            var rowEnd = html.IndexOf("</tr>", match.Index, StringComparison.OrdinalIgnoreCase);
            var row = rowStart >= 0 && rowEnd > rowStart ? html.Substring(rowStart, rowEnd + 5 - rowStart) : match.Value;
            var galleryUrl = ResolveSitePage(baseUri, WebUtility.HtmlDecode(match.Groups["url"].Value)).AbsoluteUri;

            var titleMatch = GalleryTitle.Match(row);
            var title = WebUtility.HtmlDecode(AnyTag.Replace(titleMatch.Groups["title"].Value, string.Empty)).Trim();
            if (string.IsNullOrWhiteSpace(title)) title = $"Gallery {id}";

            var preview = FindThumbnail(row, resolveMedia);

            // A gallery URL is an HTML document, never a thumbnail: leave PreviewUrl empty when there is
            // none; the viewer resolves the real image through /g/ -> /s/ -> image CDN.
            results.Add(new GalleryPost(sourceId, id, preview ?? string.Empty, galleryUrl,
                [title], null, null, null, "gallery", ".html"));
        }
        return results;
    }

    private static string? FindThumbnail(string row, Func<string, Uri?> resolveMedia)
    {
        var imageTag = ImgTag.Match(row);
        if (!imageTag.Success) return null;
        foreach (var attribute in new[] { "data-src", "src" })
        {
            var attributeMatch = Regex.Match(imageTag.Value,
                $@"(?<![\w-]){attribute}\s*=\s*[""'](?<url>[^""']+)[""']", RegexOptions.IgnoreCase);
            if (!attributeMatch.Success) continue;
            var candidate = WebUtility.HtmlDecode(attributeMatch.Groups["url"].Value).Trim();
            if (candidate.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("blank.gif", StringComparison.OrdinalIgnoreCase))
                continue;
            var resolved = resolveMedia(candidate)?.AbsoluteUri;
            if (resolved is not null) return resolved;
        }
        return null;
    }
}
