namespace PictureMobver.Infrastructure.Sources.Pinterest;

/// <summary>
/// URI builder for the official Pinterest partner Pins search endpoint.
/// This is intentionally not called by PinterestGalleryProvider until the app has Beta endpoint access.
/// </summary>
internal static class PinterestTextSearchPrototype
{
    private static readonly Uri ApiBaseUri = new("https://api.pinterest.com/v5/");
    private static readonly HashSet<string> SupportedCountries =
        new(StringComparer.OrdinalIgnoreCase) { "AU", "CA", "GB", "IE", "NZ", "US" };

    public static Uri BuildUri(
        string term,
        string countryCode,
        int limit = 50,
        string? bookmark = null,
        string? locale = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(term);
        ArgumentException.ThrowIfNullOrWhiteSpace(countryCode);
        var country = countryCode.Trim().ToUpperInvariant();
        if (!SupportedCountries.Contains(country))
            throw new ArgumentException("Pinterest partner Pins search requires a supported country code (AU, CA, GB, IE, NZ or US).", nameof(countryCode));
        if (limit is < 1 or > 50)
            throw new ArgumentOutOfRangeException(nameof(limit), "Pinterest partner Pins search supports 1–50 results per request.");
        if (bookmark?.Length > 4096)
            throw new ArgumentOutOfRangeException(nameof(bookmark));

        var parameters = new List<KeyValuePair<string, string>>
        {
            new("term", term.Trim()),
            new("country_code", country),
            new("limit", limit.ToString(System.Globalization.CultureInfo.InvariantCulture))
        };
        if (!string.IsNullOrWhiteSpace(bookmark))
            parameters.Add(new("bookmark", bookmark));
        if (!string.IsNullOrWhiteSpace(locale))
            parameters.Add(new("locale", locale.Trim()));

        var query = string.Join("&", parameters.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        return new Uri(ApiBaseUri, "search/partner/pins?" + query);
    }
}
