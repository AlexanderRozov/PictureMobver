using PictureMobver.Application.Gallery;
using System.Security.Cryptography;
using System.Text;
using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>Filesystem-backed SHA-256 implementation for gallery download integrity checks.</summary>
public sealed class GalleryFileHashService : IGalleryFileHashService
{
    public async Task<Result<string>> ComputeSha256Async(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            var hash = Directory.Exists(path)
                ? await ComputeDirectoryHashAsync(path, cancellationToken)
                : await ComputeFileHashAsync(path, cancellationToken);
            return Result<string>.Success(hash);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Result<string>.Failure(
                Error.Storage("gallery.file_hash.storage", exception.Message));
        }
    }

    private static async Task<string> ComputeDirectoryHashAsync(
        string path,
        CancellationToken cancellationToken)
    {
        using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                     .OrderBy(x => Path.GetRelativePath(path, x), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = Encoding.UTF8.GetBytes(Path.GetRelativePath(path, file));
            aggregate.AppendData(relativePath);
            aggregate.AppendData(new byte[] { 0 });
            await using var fileStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await fileStream.ReadAsync(buffer, cancellationToken)) > 0)
                aggregate.AppendData(buffer.AsSpan(0, read));
        }

        return Convert.ToHexString(aggregate.GetHashAndReset());
    }

    private static async Task<string> ComputeFileHashAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }
}
