using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources.ProvidersBase;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources.Yandere;

/// <summary>yande.re (Moebooru API) gallery provider.</summary>
public sealed class YandereGalleryProvider(HttpClient? client = null)
    : MoebooruGalleryProviderBase("yandere", "yande.re", "https://yande.re", client)
{
    // yande.re passes the tag expression through unchanged, tolerates an empty body and uses the
    // mapped post count to decide whether another page exists.
    protected override string EscapeTagQuery(string tags) => Uri.EscapeDataString(tags);

    protected override bool AllowEmptyResponse => true;

    // yande.re only accepts a bare JSON array; a wrapped object is not a valid page.
    protected override bool TryReadPostArray(JsonElement root, out JsonElement posts)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            posts = root;
            return true;
        }

        posts = default;
        return false;
    }

    protected override bool HasMore(int rawCount, int mappedCount, int limit) => mappedCount == limit;

    protected override string? BuildSuggestionQuery(string prefix) =>
        string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2 ? null : prefix + "*";

    protected override GalleryPost? MapPost(JsonElement item) =>
        CreatePost(Number(item, "id"), String(item, "file_url"),
            String(item, "preview_url") ?? String(item, "sample_url"),
            SplitTags(String(item, "tags")),
            (int?)Number(item, "width"), (int?)Number(item, "height"),
            Number(item, "file_size"), String(item, "rating"), String(item, "file_ext"));
}
