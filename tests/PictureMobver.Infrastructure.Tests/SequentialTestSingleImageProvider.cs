using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class SequentialTestSingleImageProvider() : FakeProvider(_ => Task.FromResult("whole-gallery")), IGallerySingleImageProvider
    {
        public Task<string> DownloadSingleImageAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult("single-image");
        }
    }
