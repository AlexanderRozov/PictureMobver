using PictureMobver.Application.Gallery;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Diagnostics;

namespace PictureMobver.Infrastructure.Downloads;

/// <summary>Owns streamed staging files and collision-safe, verified atomic promotion.</summary>
public sealed class AtomicMediaFileStore : IMediaFileStore
{
    private const int BufferSize = 128 * 1024;
    private static readonly string StageDirectory = Path.Combine(Path.GetTempPath(), "PictureMobver", "staging");
    private readonly ILogger<AtomicMediaFileStore> _logger = PictureMobverLogging.CreateLogger<AtomicMediaFileStore>();

    public async Task<StagedMediaFile> StageAsync(Stream source, string? extension, long maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("The source stream must be readable.", nameof(source));
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        Directory.CreateDirectory(StageDirectory);
        var ext = NormalizeExtension(extension);
        var path = Path.Combine(StageDirectory, Guid.NewGuid().ToString("N") + ext + ".part");
        long length = 0;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[BufferSize];
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    length = checked(length + read);
                    if (length > maxBytes) throw new InvalidDataException("The original image exceeds the configured transfer limit.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
                if (length == 0) throw new EndOfStreamException("The image server returned an empty response.");
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }
            var expectedHash = Convert.ToHexString(hash.GetHashAndReset());
            var (verifiedLength, verifiedHash) = await HashFileAsync(path, cancellationToken);
            if (verifiedLength != length || !string.Equals(verifiedHash, expectedHash, StringComparison.Ordinal))
                throw new InvalidDataException("The staged media failed length or SHA-256 verification.");
            _logger.LogDebug("Viewer media staged and verified. Bytes={Bytes} Sha256={Sha256} Extension={Extension}",
                length, expectedHash, ext);
            return new StagedMediaFile(path, length, expectedHash, ext.TrimStart('.'));
        }
        catch { TryDelete(path); throw; }
    }

    public async Task<string> SaveAtomicallyAsync(string requestedPath, Stream source, long expectedLength,
        string expectedSha256, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedPath);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);
        if (!source.CanRead || !source.CanSeek)
            throw new ArgumentException("Atomic promotion requires a readable, seekable source stream.", nameof(source));
        if (expectedLength <= 0) throw new InvalidDataException("Cannot save an empty media file.");
        var sourceStart = source.Position;
        var directory = Path.GetDirectoryName(requestedPath)
            ?? throw new InvalidOperationException("The destination path has no parent directory.");
        Directory.CreateDirectory(directory);
        var stem = Path.GetFileNameWithoutExtension(requestedPath);
        var extension = Path.GetExtension(requestedPath);

        for (var suffix = 0; suffix < 10_000; suffix++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = suffix == 0 ? requestedPath : Path.Combine(directory, $"{stem}_{suffix:000}{extension}");
            if (File.Exists(candidate))
            {
                var info = new FileInfo(candidate);
                if (info.Length == expectedLength)
                {
                    var (_, existingHash) = await HashFileAsync(candidate, cancellationToken);
                    if (string.Equals(existingHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
                continue;
            }
            if (Directory.Exists(candidate)) continue;

            var temporary = candidate + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                source.Position = sourceStart;
                var (length, hash) = await CopyAndHashAsync(source, temporary, cancellationToken);
                if (length != expectedLength || !string.Equals(hash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The temporary media failed length or SHA-256 verification.");
                File.Move(temporary, candidate, overwrite: false);
                _logger.LogDebug("Verified media atomically saved. Bytes={Bytes} Path={Path}", length, candidate);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate))
            {
                // A competing writer claimed this name. Retry with a collision-safe suffix.
            }
            finally { TryDelete(temporary); }
        }
        throw new IOException("Could not allocate a collision-safe destination file name.");
    }

    public Task DeleteStagedAsync(string stagedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedPath);
        var fullPath = Path.GetFullPath(stagedPath);
        var root = Path.GetFullPath(StageDirectory) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to delete a file outside the PictureMobver staging directory.");
        TryDelete(fullPath);
        return Task.CompletedTask;
    }

    private static async Task<(long Length, string Hash)> CopyAndHashAsync(Stream source, string destination,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long length = 0;
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                length = checked(length + read);
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            await output.FlushAsync(cancellationToken);
            output.Flush(flushToDisk: true);
        }
        return (length, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static async Task<(long Length, string Hash)> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long length = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            length = checked(length + read);
            hash.AppendData(buffer, 0, read);
        }
        return (length, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static string NormalizeExtension(string? extension)
    {
        var value = extension?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!value.StartsWith(".", StringComparison.Ordinal)) value = "." + value;
        return value.Length is >= 2 and <= 12 && value[1..].All(char.IsAsciiLetterOrDigit) ? value : ".bin";
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
