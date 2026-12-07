using PictureMobver.Infrastructure.Downloads;
using System.Security.Cryptography;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class AtomicStoreFaultAfterBytesStream(int allowedBytes) : Stream
    {
        private int _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => allowedBytes;
        public override long Position { get => _sent; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent >= allowedBytes) throw new IOException("Simulated interrupted transfer.");
            var count = Math.Min(buffer.Length, allowedBytes - _sent);
            buffer.Span[..count].Fill(0x5A);
            _sent += count;
            return ValueTask.FromResult(count);
        }
    }
