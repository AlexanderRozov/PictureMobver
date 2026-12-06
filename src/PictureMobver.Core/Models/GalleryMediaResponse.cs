namespace PictureMobver.Core.Models;

/// <summary>
/// Provider-neutral response metadata for a media transfer. The provider owns and disposes
/// the underlying HTTP response when this object is disposed.
/// </summary>
public sealed class GalleryMediaResponse : IAsyncDisposable
{
    private readonly Func<ValueTask> _dispose;

    public GalleryMediaResponse(
        Stream content,
        int statusCode,
        long? contentLength,
        long? rangeStart,
        long? totalLength,
        string? entityTag,
        DateTimeOffset? lastModified,
        Func<ValueTask> dispose,
        TimeSpan? retryAfterDelay = null,
        DateTimeOffset? retryAfterDate = null)
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
        StatusCode = statusCode;
        ContentLength = contentLength;
        RangeStart = rangeStart;
        TotalLength = totalLength;
        EntityTag = entityTag;
        LastModified = lastModified;
        RetryAfterDelay = retryAfterDelay;
        RetryAfterDate = retryAfterDate;
        _dispose = dispose ?? throw new ArgumentNullException(nameof(dispose));
    }

    public Stream Content { get; }
    public int StatusCode { get; }
    public long? ContentLength { get; }
    public long? RangeStart { get; }
    public long? TotalLength { get; }
    public string? EntityTag { get; }
    public DateTimeOffset? LastModified { get; }
    public TimeSpan? RetryAfterDelay { get; }
    public DateTimeOffset? RetryAfterDate { get; }

    public ValueTask DisposeAsync() => _dispose();
}
