using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Diagnostics;

namespace PictureMobver.Infrastructure.Sources;

internal sealed record WallhavenQuery(
    string SearchText,
    string Categories,
    string Purity,
    bool RequiresApiKey,
    string Sorting,
    string Order,
    string? TopRange,
    string? MinimumResolution,
    string? Resolutions,
    string? Ratios,
    string? Color,
    string? Seed)
{
    private static readonly HashSet<string> AllowedSorts = new(StringComparer.OrdinalIgnoreCase)
    {
        "date_added", "relevance", "random", "views", "favorites", "toplist"
    };

    private static readonly HashSet<string> AllowedTopRanges = new(StringComparer.OrdinalIgnoreCase)
    {
        "1d", "3d", "1w", "1M", "3M", "6M", "1y"
    };

    public static WallhavenQuery Parse(string query)
    {
        var search = new List<string>();
        var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var purity = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "safe" };
        var sorting = "date_added";
        var order = "desc";
        string? topRange = null, minimumResolution = null, resolutions = null, ratios = null, color = null, seed = null;

        foreach (var token in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = token.IndexOf(':');
            if (separator <= 0)
            {
                search.Add(token);
                continue;
            }

            var key = token[..separator].ToLowerInvariant();
            var value = token[(separator + 1)..];
            switch (key)
            {
                case "rating":
                case "purity":
                    if (value.Equals("safe", StringComparison.OrdinalIgnoreCase) ||
                        value.Equals("sfw", StringComparison.OrdinalIgnoreCase))
                        purity.Add("safe");
                    else if (value.Equals("sketchy", StringComparison.OrdinalIgnoreCase))
                        purity.Add("sketchy");
                    else if (value.Equals("nsfw", StringComparison.OrdinalIgnoreCase))
                        purity.Add("nsfw");
                    else if (value.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        purity.Add("sketchy");
                        purity.Add("nsfw");
                    }
                    else
                        search.Add(token);
                    break;
                case "category":
                    if (value.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        categories.Add("general"); categories.Add("anime"); categories.Add("people");
                    }
                    else if (value.Equals("general", StringComparison.OrdinalIgnoreCase) ||
                             value.Equals("anime", StringComparison.OrdinalIgnoreCase) ||
                             value.Equals("people", StringComparison.OrdinalIgnoreCase))
                        categories.Add(value.ToLowerInvariant());
                    else
                        search.Add(token);
                    break;
                case "sort":
                case "sorting":
                    if (AllowedSorts.Contains(value)) sorting = value.ToLowerInvariant();
                    else search.Add(token);
                    break;
                case "order":
                    if (value.Equals("asc", StringComparison.OrdinalIgnoreCase) ||
                        value.Equals("desc", StringComparison.OrdinalIgnoreCase))
                        order = value.ToLowerInvariant();
                    else search.Add(token);
                    break;
                case "toprange":
                case "toplist_range":
                    if (AllowedTopRanges.Contains(value)) topRange = value;
                    else search.Add(token);
                    break;
                case "atleast":
                    if (IsResolution(value)) minimumResolution = value;
                    else search.Add(token);
                    break;
                case "resolution":
                case "resolutions":
                    if (IsResolution(value)) resolutions = value;
                    else search.Add(token);
                    break;
                case "ratio":
                case "ratios":
                    if (IsRatio(value)) ratios = value;
                    else search.Add(token);
                    break;
                case "color":
                case "colors":
                    var normalizedColor = value.TrimStart('#');
                    if (normalizedColor.Length == 6 && normalizedColor.All(Uri.IsHexDigit))
                        color = normalizedColor.ToLowerInvariant();
                    else
                        search.Add(token);
                    break;
                case "seed":
                    if (value.Length == 6 && value.All(char.IsLetterOrDigit)) seed = value;
                    else search.Add(token);
                    break;
                default:
                    search.Add(token);
                    break;
            }
        }

        var categoryFlags = categories.Count == 0 ? "111" :
            (categories.Contains("general") ? "1" : "0") +
            (categories.Contains("anime") ? "1" : "0") +
            (categories.Contains("people") ? "1" : "0");
        var purityFlags =
            (purity.Contains("safe") ? "1" : "0") +
            (purity.Contains("sketchy") ? "1" : "0") +
            (purity.Contains("nsfw") ? "1" : "0");
        return new WallhavenQuery(
            string.Join(' ', search), categoryFlags, purityFlags,
            purity.Contains("sketchy") || purity.Contains("nsfw"),
            sorting, order, topRange, minimumResolution, resolutions, ratios, color, seed);
    }

    private static bool IsResolution(string value)
    {
        var parts = value.Split('x', StringSplitOptions.TrimEntries);
        return parts.Length == 2 &&
               int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width) && width > 0 &&
               int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height) && height > 0;
    }

    private static bool IsRatio(string value)
    {
        var parts = value.Split('x', StringSplitOptions.TrimEntries);
        return parts.Length == 2 &&
               int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width) && width > 0 &&
               int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height) && height > 0;
    }
}
