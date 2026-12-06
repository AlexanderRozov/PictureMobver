using PictureMobver.Infrastructure.Downloads;
using System.Security.Cryptography;

namespace PictureMobver.Infrastructure.Tests;

public sealed class AtomicMediaFileStoreTests
{
    [Fact]
    public async Task Streams_to_a_stage_file_and_verifies_incremental_hash()
    {
        var store = new AtomicMediaFileStore();
        var payload = new byte[12 * 1024 * 1024];
        new Random(17).NextBytes(payload);
        await using var source = new MemoryStream(payload, writable: false);
        var staged = await store.StageAsync(source, ".jpg", payload.Length);
        try
        {
            Assert.True(File.Exists(staged.Path));
            Assert.EndsWith(".part", staged.Path, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(payload.LongLength, staged.ByteLength);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), staged.Sha256);
            Assert.Equal(payload, await File.ReadAllBytesAsync(staged.Path));
        }
        finally { await store.DeleteStagedAsync(staged.Path); }
    }

    [Fact]
    public async Task Deletes_partial_stage_when_source_stream_is_interrupted()
    {
        var store = new AtomicMediaFileStore();
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver", "staging");
        var before = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.part").ToHashSet() : new HashSet<string>();
        await using var source = new FaultAfterBytesStream(8);
        await Assert.ThrowsAsync<IOException>(() => store.StageAsync(source, ".jpg", 1024));
        var after = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.part").ToHashSet() : new HashSet<string>();
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Deletes_partial_stage_when_cancelled()
    {
        var store = new AtomicMediaFileStore();
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver", "staging");
        var before = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.part").ToHashSet() : new HashSet<string>();
        using var cancellation = new CancellationTokenSource();
        await using var source = new CancellingStream(cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.StageAsync(source, ".png", 1024, cancellation.Token));
        var after = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.part").ToHashSet() : new HashSet<string>();
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Promotes_verified_stream_atomically_without_overwriting_existing_content()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-Atomic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new AtomicMediaFileStore();
            var destination = Path.Combine(directory, "danbooru_42.jpg");
            var bytes = new byte[] { 1, 2, 3, 4, 5 };
            await File.WriteAllBytesAsync(destination, [9, 9, 9]);
            await using var source = new MemoryStream(bytes, writable: false);
            var saved = await store.SaveAtomicallyAsync(destination, source, bytes.Length,
                Convert.ToHexString(SHA256.HashData(bytes)));
            Assert.Equal(Path.Combine(directory, "danbooru_42_001.jpg"), saved);
            Assert.Equal(new byte[] { 9, 9, 9 }, await File.ReadAllBytesAsync(destination));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(saved));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.part"));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Reuses_existing_file_only_when_length_and_hash_match()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-AtomicReuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new AtomicMediaFileStore();
            var destination = Path.Combine(directory, "danbooru_43.jpg");
            var bytes = new byte[] { 4, 3, 2, 1 };
            await File.WriteAllBytesAsync(destination, bytes);
            await using var source = new MemoryStream(bytes, writable: false);
            var saved = await store.SaveAtomicallyAsync(destination, source, bytes.Length,
                Convert.ToHexString(SHA256.HashData(bytes)));
            Assert.Equal(destination, saved);
            Assert.Single(Directory.EnumerateFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Rejects_stream_that_does_not_match_expected_hash()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-AtomicInvalid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new AtomicMediaFileStore();
            var destination = Path.Combine(directory, "danbooru_44.jpg");
            await using var source = new MemoryStream([1, 2, 3], writable: false);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.SaveAtomicallyAsync(destination, source, 3, "00"));
            Assert.Empty(Directory.EnumerateFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class FaultAfterBytesStream(int allowedBytes) : Stream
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

    private sealed class CancellingStream(CancellationTokenSource cancellation) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            await Task.Delay(Timeout.Infinite, cancellation.Token);
            return 0;
        }
    }
}
