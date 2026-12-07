using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Net;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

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
            (root.TryGetProperty("post", out posts) || root.TryGetProperty("tag", out posts)) &&
            posts.ValueKind == JsonValueKind.Array)
            return true;

        posts = default;
        return false;
    }

    protected static string BuildTagQuery(string tags) => Uri.EscapeDataString(tags.Trim());
}

/// <summary>Konachan Moebooru JSON API adapter.</summary>
