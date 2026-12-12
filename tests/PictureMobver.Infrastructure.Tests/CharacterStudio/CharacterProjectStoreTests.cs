using PictureMobver.Application.Imaging;
using PictureMobver.Infrastructure.CharacterStudio;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Core.CharacterStudio;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests.CharacterStudio;

public sealed class CharacterProjectStoreTests
{
    [Fact]
    public async Task Create_and_open_round_trips_source_and_manifest()
    {
        var root = CreateTemporaryDirectory();
        var bytes = CreatePng(96, 64);
        try
        {
            var store = new CharacterProjectStore(root, new SkiaImageFilePreviewDecoder());

            var created = await store.CreateAsync("Test character", "reference.png", bytes, 96, 64);
            var opened = await store.OpenAsync(created.Id);

            Assert.NotNull(opened);
            Assert.Equal(created.Id, opened.Id);
            Assert.Equal(1, opened.SchemaVersion);
            Assert.Equal(96, opened.Canvas.Width);
            Assert.Equal(64, opened.Canvas.Height);
            Assert.Equal(created.Source.Sha256, opened.Source.Sha256);
            Assert.Empty(opened.Layers);
            Assert.True(File.Exists(Path.Combine(root, created.Id.ToString("N"), "source", "original.png")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Save_rejects_layer_asset_path_that_escapes_project_directory()
    {
        var root = CreateTemporaryDirectory();
        var bytes = CreatePng(32, 32);
        try
        {
            var store = new CharacterProjectStore(root, new SkiaImageFilePreviewDecoder());
            var project = await store.CreateAsync("Test", "source.png", bytes, 32, 32);
            var outsideAsset = new CharacterAssetReference(
                "../outside.png",
                new string('a', 64),
                10,
                "image/png",
                1,
                1);
            var layer = new CharacterLayer(
                Guid.NewGuid(), "Injected", CharacterLayerRole.Other, 0, true, 1, outsideAsset);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.SaveAsync(project with { Layers = [layer] }));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Create_rejects_invalid_image_bytes()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var store = new CharacterProjectStore(root, new SkiaImageFilePreviewDecoder());

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.CreateAsync("Invalid", "invalid.png", new byte[] { 1, 2, 3, 4 }, 1, 1));

            if (Directory.Exists(root))
                Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Open_returns_null_for_unknown_project()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var store = new CharacterProjectStore(root, new SkiaImageFilePreviewDecoder());

            var result = await store.OpenAsync(Guid.NewGuid());

            Assert.Null(result);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }


    [Fact]
    public async Task Save_updates_project_timestamp_and_round_trips_metadata()
    {
        var root = CreateTemporaryDirectory();
        var bytes = CreatePng(40, 24);
        try
        {
            var store = new CharacterProjectStore(root, new SkiaImageFilePreviewDecoder());
            var created = await store.CreateAsync("Before", "source.png", bytes, 40, 24);

            var saved = await store.SaveAsync(created with { Name = "After" });
            var reopened = await store.OpenAsync(created.Id);

            Assert.Equal("After", saved.Name);
            Assert.True(saved.UpdatedAtUtc >= created.UpdatedAtUtc);
            Assert.NotNull(reopened);
            Assert.Equal("After", reopened.Name);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Open_rejects_source_file_with_changed_content()
    {
        var root = CreateTemporaryDirectory();
        var bytes = CreatePng(40, 24);
        try
        {
            var store = new CharacterProjectStore(root, new SkiaImageFilePreviewDecoder());
            var project = await store.CreateAsync("Hash check", "source.png", bytes, 40, 24);
            var sourcePath = Path.Combine(root, project.Id.ToString("N"), "source", "original.png");
            await File.WriteAllBytesAsync(sourcePath, CreatePng(40, 24, SKColors.Orange));

            await Assert.ThrowsAsync<InvalidDataException>(() => store.OpenAsync(project.Id));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Open_rejects_unknown_manifest_schema_version()
    {
        var root = CreateTemporaryDirectory();
        var bytes = CreatePng(40, 24);
        try
        {
            var store = new CharacterProjectStore(root, new SkiaImageFilePreviewDecoder());
            var project = await store.CreateAsync("Schema", "source.png", bytes, 40, 24);
            var manifestPath = Path.Combine(root, project.Id.ToString("N"), "project.json");
            var manifest = await File.ReadAllTextAsync(manifestPath);
            await File.WriteAllTextAsync(manifestPath, manifest.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99"));

            await Assert.ThrowsAsync<InvalidDataException>(() => store.OpenAsync(project.Id));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"picturemobver-character-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static byte[] CreatePng(int width, int height, SKColor? color = null)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(color ?? SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
