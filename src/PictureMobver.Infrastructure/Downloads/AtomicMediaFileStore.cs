using PictureMobver.Application.Gallery;
using System.Security.Cryptography;

namespace PictureMobver.Infrastructure.Downloads;

/// <summary>
/// Writes media to a same-directory temporary file, verifies it, and atomically promotes it.
/// Existing files are never overwritten; identical content is reused and collisions get a new name.
/// </summary>
public sealed class AtomicMediaFileStore : IMediaFileStore
{
    public async Task<string> SaveAtomicallyAsync(
        string requestedPath,
        ReadOnlyMemory<byte> content,
        string expectedSha256,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);
        if (content.IsEmpty)
            throw new InvalidDataException("Cannot save an empty media file.");

        var directory = Path.GetDirectoryName(requestedPath)
            ?? throw new InvalidOperationException("The destination path has no parent directory.");
        Directory.CreateDirectory(directory);
        var stem = Path.GetFileNameWithoutExtension(requestedPath);
        var extension = Path.GetExtension(requestedPath);

        for (var suffix = 0; suffix < 10_000; suffix++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = suffix == 0
                ? requestedPath
                : Path.Combine(directory, $"{stem}_{suffix:000}{extension}");

            if (File.Exists(candidate))
            {
                var info = new FileInfo(candidate);
                if (info.Length == content.Length)
                {
                    await using var existing = new FileStream(
                        candidate, FileMode.Open, FileAccess.Read, FileShare.Read,
                        128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    var existingHash = Convert.ToHexString(
                        await SHA256.HashDataAsync(existing, cancellationToken));
                    if (string.Equals(existingHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
                continue;
            }

            if (Directory.Exists(candidate))
                continue;

            var temporary = candidate + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                await using (var output = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await output.WriteAsync(content, cancellationToken);
                    await output.FlushAsync(cancellationToken);
                    output.Flush(flushToDisk: true);
                }

                var temporaryInfo = new FileInfo(temporary);
                if (temporaryInfo.Length != content.Length)
                    throw new IOException("The temporary media length changed before finalization.");

                await using (var verification = new FileStream(
                    temporary, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var actualHash = Convert.ToHexString(
                        await SHA256.HashDataAsync(verification, cancellationToken));
                    if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The temporary media failed SHA-256 verification.");
                }

                File.Move(temporary, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate))
            {
                // Another writer won the destination race. Keep its file and try a new name.
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        throw new IOException("Could not allocate a collision-safe destination file name.");
    }
}
