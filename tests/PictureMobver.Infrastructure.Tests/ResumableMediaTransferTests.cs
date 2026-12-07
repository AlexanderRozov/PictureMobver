using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Net;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ResumableMediaTransferTests
{
    [Fact]
    public async Task ResumesFromLastPersistedByteWhenRangeAndValidatorMatch()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-Resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var payload = Encoding.UTF8.GetBytes("0123456789abcdef");
            using var cancellation = new CancellationTokenSource();
            var provider = new ResumableTestFakeProvider(payload, cancellation);
            var service = new ResumableMediaTransferService();
            var post = new GalleryPost("fake", 42, "https://example.test/preview.jpg",
                "https://example.test/file.bin", [], 16, 1, payload.Length, "s", ".bin");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.DownloadAsync(provider, post, directory, null, cancellation.Token));

            var finalPath = await service.DownloadAsync(provider, post, directory, null, CancellationToken.None);

            Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
            Assert.Equal(new long[] { 0, 4 }, provider.RequestOffsets);
            Assert.False(File.Exists(finalPath + ".part"));
            Assert.False(File.Exists(finalPath + ".part.json"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestartsFromZeroWhenServerIgnoresRangeInsteadOfAppendingFullBody()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-RangeFallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var payload = Encoding.UTF8.GetBytes("0123456789abcdef");
            using var cancellation = new CancellationTokenSource();
            var provider = new ResumableTestFakeProvider(payload, cancellation, ignoreRange: true);
            var service = new ResumableMediaTransferService();
            var post = new GalleryPost("fake", 43, "https://example.test/preview.jpg",
                "https://example.test/file.bin", [], 16, 1, payload.Length, "s", ".bin");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.DownloadAsync(provider, post, directory, null, cancellation.Token));

            var finalPath = await service.DownloadAsync(provider, post, directory, null, CancellationToken.None);

            Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
            Assert.Equal(new long[] { 0, 4 }, provider.RequestOffsets);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    

    
}
