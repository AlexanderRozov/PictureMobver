namespace PictureMobver.Infrastructure.Tests;

internal sealed class CancelAfterFirstChunkStream : Stream
{
    private readonly Memory<byte> _chunk;
    private readonly CancellationTokenSource _cancellation;
    private bool _firstRead = true;

    public CancelAfterFirstChunkStream(Memory<byte> chunk, CancellationTokenSource cancellation)
    {
        _chunk = chunk;
        _cancellation = cancellation;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_firstRead)
        {
            _firstRead = false;
            var copyLength = Math.Min(count, _chunk.Length);
            _chunk.Span.Slice(0, copyLength).CopyTo(buffer.AsSpan(offset));
            _cancellation.Cancel();
            return copyLength;
        }
        return 0;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (_firstRead)
        {
            _firstRead = false;
            var copyLength = Math.Min(count, _chunk.Length);
            _chunk.Span.Slice(0, copyLength).CopyTo(buffer.AsSpan(offset));
            _cancellation.Cancel();
            return copyLength;
        }
        await Task.Delay(100, cancellationToken);
        return 0;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
