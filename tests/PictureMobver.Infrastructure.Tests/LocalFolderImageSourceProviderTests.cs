using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests;

public sealed class LocalFolderImageSourceProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"PictureMobver-source-{Guid.NewGuid():N}");

    [Fact]
    public async Task EnumeratesSupportedImagesAndSkipsOtherFiles()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "one.png"), "png");
        File.WriteAllText(Path.Combine(_root, "two.webp"), "webp");
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "text");

        var provider = new LocalFolderImageSourceProvider();
        var request = new ImageSourceRequest("local:test", _root);
        var found = new List<string>();
        await foreach (var asset in provider.EnumerateAsync(request))
            found.Add(asset.DisplayName);

        Assert.Equal(2, found.Count);
        Assert.Contains("one.png", found);
        Assert.Contains("two.webp", found);
    }


    [Fact]
    public async Task EnumeratesCommonJpegAndBitmapExtensionsCaseInsensitively()
    {
        Directory.CreateDirectory(_root);
        foreach (var file in new[] { "a.JPG", "b.jpeg", "c.jfif", "d.jpe", "e.bmp", "f.dib", "g.ico", "h.wbmp" })
            File.WriteAllBytes(Path.Combine(_root, file), [0x00]);

        var provider = new LocalFolderImageSourceProvider();
        var request = new ImageSourceRequest("local:test", _root);
        var found = new List<string>();
        await foreach (var asset in provider.EnumerateAsync(request))
            found.Add(asset.DisplayName);

        Assert.Equal(8, found.Count);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
