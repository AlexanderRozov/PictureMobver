using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;
using System.Net;
using System.Text;
using Xunit;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class WallhavenTestHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(responseFactory(request));
}
