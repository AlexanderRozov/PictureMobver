using System.Net;
using System.Net.Http.Headers;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class GalleryHttpPipelineStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}
