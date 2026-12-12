using System.Net;

namespace PictureMobver.Infrastructure.Tests.CharacterStudio;

/// <summary>Response content that advertises a large length without allocating a large body.</summary>
public sealed class OversizedHttpContent(long contentLength) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        Task.CompletedTask;

    protected override bool TryComputeLength(out long length)
    {
        length = contentLength;
        return true;
    }
}
