using System.Net;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests;

/// <summary>
/// Opt-in live tests against the real Danbooru service.
/// Enable with PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1.
/// </summary>
public sealed class DanbooruLiveIntegrationTests
{
    private const string EnableVariable = "PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    [LiveGalleryFact]
    public async Task LiveApi_ConnectsAndReturnsPostsForKnownTag()
    {

        using var client = CreateClient();
        using var provider = new DanbooruGalleryProvider(client);
        using var timeout = new CancellationTokenSource(Timeout);

        var page = await provider.SearchAsync(new GallerySearchRequest("blue_hair", Page: 1, PageSize: 5), timeout.Token);

        Assert.NotEmpty(page.Posts);
        Assert.All(page.Posts, post =>
        {
            Assert.Equal("danbooru", post.SourceId);
            Assert.True(post.Id > 0);
            Assert.Contains("blue_hair", post.Tags, StringComparer.OrdinalIgnoreCase);
            Assert.True(Uri.TryCreate(post.PreviewUrl, UriKind.Absolute, out var preview));
            Assert.Equal(Uri.UriSchemeHttps, preview!.Scheme);
            Assert.True(Uri.TryCreate(post.FileUrl, UriKind.Absolute, out var original));
            Assert.Equal(Uri.UriSchemeHttps, original!.Scheme);
        });
    }

    [LiveGalleryFact]
    public async Task LiveApi_TagAutocompleteReturnsMatchingTags()
    {

        using var provider = CreateProvider();
        using var timeout = new CancellationTokenSource(Timeout);

        var tags = await provider.SuggestTagsAsync("blue_h", timeout.Token);

        Assert.NotEmpty(tags);
        Assert.All(tags, tag => Assert.StartsWith("blue_h", tag, StringComparison.OrdinalIgnoreCase));
    }

    [LiveGalleryFact]
    public async Task LiveApi_CanOpenPreviewAndDownloadOriginal()
    {
        using var client = CreateClient();
        using var provider = new DanbooruGalleryProvider(client);
        using var timeout = new CancellationTokenSource(Timeout);
        var page = await provider.SearchAsync(new GallerySearchRequest("blue_hair", PageSize: 5), timeout.Token);
        var post = page.Posts.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.PreviewUrl) &&
                                                 !string.IsNullOrWhiteSpace(x.FileUrl));
        Assert.NotNull(post);

        using (var preview = await provider.OpenReadAsync(new Uri(post.PreviewUrl), timeout.Token))
        {
            Assert.True(preview.CanRead);
            var prefix = new byte[32];
            var bytesRead = await preview.ReadAsync(prefix.AsMemory(), timeout.Token);
            Assert.True(bytesRead > 0, "Preview endpoint returned an empty body.");
            Assert.True(IsRecognizedImage(prefix.AsSpan(0, bytesRead)),
                "Preview response does not look like a supported image (PNG/JPEG/GIF/WebP/AVIF).");
        }

        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver.LiveGalleryTests", Guid.NewGuid().ToString("N"));
        try
        {
            var downloadedPath = await provider.DownloadAsync(post, directory, timeout.Token);
            Assert.True(File.Exists(downloadedPath));
            Assert.True(new FileInfo(downloadedPath).Length > 0);
            Assert.Equal($"danbooru_{post.Id}{post.FileExtension}", Path.GetFileName(downloadedPath));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.All
        };
        var client = new HttpClient(handler) { Timeout = Timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PictureMobver/0.1 (live integration tests)");
        return client;
    }



    private static bool IsRecognizedImage(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return true;
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return true;
        if (bytes.Length >= 6 && (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8))) return true;
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8)) return true;
        return bytes.Length >= 12 && bytes.Slice(4, 4).SequenceEqual("ftyp"u8) &&
               (bytes.Slice(8, 4).SequenceEqual("avif"u8) || bytes.Slice(8, 4).SequenceEqual("avis"u8));
    }
}


public sealed class LiveGalleryFactAttribute : FactAttribute
{
    public LiveGalleryFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS"), "1", StringComparison.Ordinal))
            Skip = "Set PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1 to run real network integration tests against Danbooru.";
    }
}
