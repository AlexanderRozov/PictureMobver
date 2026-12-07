using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>Rule34.xxx uses the same Gelbooru 0.2 DAPI contract.</summary>
public sealed class Rule34GalleryProvider(HttpClient? client = null)
    : GelbooruGalleryProvider("rule34", "Rule34.xxx", "https://api.rule34.xxx", client)
{
    public string? ApiKey { get; private set; }
    public string? UserId { get; private set; }
    public bool HasCredentials => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(UserId);

    public void SetCredentials(string? apiKey, string? userId)
    {
        ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        UserId = string.IsNullOrWhiteSpace(userId) ? null : userId.Trim();
    }

    protected override string AddApiCredentials(string relativeUrl)
    {
        if (!HasCredentials)
            throw new InvalidOperationException("Rule34 requires an API key and user ID. Configure them in Gallery settings.");
        var separator = relativeUrl.Contains("?", StringComparison.Ordinal) ? "&" : "?";
        return relativeUrl + separator + "api_key=" + Uri.EscapeDataString(ApiKey!) +
            "&user_id=" + Uri.EscapeDataString(UserId!);
    }

    public override async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        if (!HasCredentials)
            throw new InvalidOperationException("Rule34 API credentials are missing. Open Gallery settings and enter your API key and user ID.");

        try
        {
            return await base.SearchAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new HttpRequestException(
                $"Rule34 rejected the API credentials (HTTP {(int)ex.StatusCode!.Value}). Verify the API key and user ID in Gallery → Source settings.",
                ex, ex.StatusCode);
        }
    }

    public override Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        if (!HasCredentials) return Task.FromResult<IReadOnlyList<string>>([]);
        return base.SuggestTagsAsync(prefix, cancellationToken);
    }

    protected override string HtmlSearchBaseUrl => "https://rule34.xxx/";
    protected override bool AllowHtmlFallbackForAuthentication => false;

    protected override void ConfigureRequest(HttpRequestMessage request)
    {
        request.Headers.Referrer = new Uri("https://rule34.xxx/");
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124.0.0.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/xml, */*;q=0.8");
    }
}
