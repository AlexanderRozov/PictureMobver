using System.Net;

namespace PictureMobver.Infrastructure.CharacterStudio;

/// <summary>A classified failure returned by the ComfyUI transport adapter.</summary>
public sealed class ComfyUiException : Exception
{
    public ComfyUiException(ComfyUiFailureKind kind, string message, HttpStatusCode? statusCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        StatusCode = statusCode;
    }

    public ComfyUiFailureKind Kind { get; }
    public HttpStatusCode? StatusCode { get; }
}
