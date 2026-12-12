namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// Read-only stream over an HTTP response body that disposes the owning <see cref="HttpResponseMessage"/>
/// together with the body. Shared by every provider that hands response streams to callers.
/// </summary>
internal sealed class ResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
{
    private bool _disposed;

    public const string ImageAccept = "image/avif,image/webp,image/apng,image/*,*/*;q=0.8";

    /// <summary>
    /// GETs <paramref name="uri"/> with headers-only buffering, runs the provider's own response validation and
    /// returns the body wrapped so that disposing it also disposes the response.
    /// </summary>
    public static async Task<Stream> OpenAsync(
        HttpClient client,
        Uri uri,
        Action<HttpRequestMessage> configure,
        Action<HttpResponseMessage> validate,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        configure(request);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            validate(response);
            return new ResponseOwnedStream(await response.Content.ReadAsStreamAsync(cancellationToken), response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>Standard image GET: success status plus a guard against HTML/JSON/XML challenge pages.</summary>
    public static Task<Stream> OpenImageAsync(
        HttpClient client, Uri uri, Uri? referrer, CancellationToken cancellationToken) =>
        OpenAsync(
            client,
            uri,
            request =>
            {
                if (referrer is not null)
                    request.Headers.Referrer = referrer;
                request.Headers.Accept.ParseAdd(ImageAccept);
            },
            response =>
            {
                response.EnsureSuccessStatusCode();
                MediaResponseValidator.EnsureImageContentType(
                    response.Content.Headers.ContentType?.MediaType, uri.Host);
            },
            cancellationToken);

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => inner.Read(buffer);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        inner.ReadAsync(buffer, cancellationToken);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        inner.ReadAsync(buffer, offset, count, cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            inner.Dispose();
            response.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            await inner.DisposeAsync();
            response.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
