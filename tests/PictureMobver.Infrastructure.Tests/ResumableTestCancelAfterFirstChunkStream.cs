using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Net;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class ResumableTestCancelAfterFirstChunkStream(ReadOnlyMemory<byte> firstChunk, CancellationTokenSource cancellation)
        : Stream
    {
        private bool _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => firstChunk.Length;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sent)
            {
                _sent = true;
                var count = Math.Min(buffer.Length, firstChunk.Length);
                firstChunk[..count].CopyTo(buffer);
                return ValueTask.FromResult(count);
            }

            cancellation.Cancel();
            return ValueTask.FromCanceled<int>(cancellationToken);
        }
    }
