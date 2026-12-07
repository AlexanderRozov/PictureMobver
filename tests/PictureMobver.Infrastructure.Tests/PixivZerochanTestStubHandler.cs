using PictureMobver.Infrastructure.Sources;
using System.Net;
using System.Text;
using Xunit;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class PixivZerochanTestStubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
