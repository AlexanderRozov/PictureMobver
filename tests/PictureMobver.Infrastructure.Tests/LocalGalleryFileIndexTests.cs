using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using Xunit;

namespace PictureMobver.Infrastructure.Tests;

public sealed class LocalGalleryFileIndexTests
{
    private static readonly byte[] PngHeader =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [Fact]
    public void Build_PrefersOriginalOverSampleAndExposesStableStem()
    {
        var directory = CreateTempDirectory();
        try
        {
            var original = Path.Combine(directory, "danbooru_42.png");
            var sample = Path.Combine(directory, $"danbooru_42{GalleryFileNaming.SampleSuffix}.png");
            File.WriteAllBytes(original, PngHeader);
            File.WriteAllBytes(sample, PngHeader);

            var index = LocalGalleryFileIndex.Build(directory);

            Assert.True(index.TryGet("danbooru", 42, out var file));
            Assert.Equal(original, file.Path);
            Assert.False(file.IsSample);
            Assert.Contains("danbooru_42", index.OriginalStems);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Build_IgnoresUnsupportedAndInvalidImageFiles()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "danbooru_1.txt"), "not an image");
            File.WriteAllBytes(Path.Combine(directory, "danbooru_2.png"), [1, 2, 3, 4]);

            var index = LocalGalleryFileIndex.Build(directory);

            Assert.Equal(0, index.Count);
            Assert.False(index.TryGet("danbooru", 1, out _));
            Assert.False(index.TryGet("danbooru", 2, out _));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PictureMobver-LocalIndex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
