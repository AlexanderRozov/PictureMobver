using PictureMobver.Core.Models;
using PictureMobver.Core.Services;

namespace PictureMobver.Core.Tests;

public sealed class ImagePageBufferTests
{
    [Fact]
    public async Task LoadsConsecutivePagesWithoutRestartingSource()
    {
        await using var buffer = new ImagePageBuffer(CreateAssets(40), pageSize: 16);

        Assert.Equal(16, await buffer.LoadNextPageAsync());
        Assert.Equal(16, await buffer.LoadNextPageAsync());
        Assert.Equal(8, await buffer.LoadNextPageAsync());
        Assert.Equal(0, await buffer.LoadNextPageAsync());
        Assert.True(buffer.IsCompleted);
        Assert.Equal(40, buffer.Items.Count);
        Assert.Equal("asset-39", buffer.Items[^1].Id);
    }

    private static async IAsyncEnumerable<ImageAsset> CreateAssets(int count)
    {
        for (var index = 0; index < count; index++)
        {
            yield return new ImageAsset($"asset-{index}", "test", $"asset-{index}.png", "image/png", 10, DateTimeOffset.UtcNow);
            await Task.Yield();
        }
    }
}
