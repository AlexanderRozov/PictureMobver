using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Diagnostics;

namespace PictureMobver.Infrastructure.Downloads;

/// <summary>
/// Shared, provider-agnostic resumable file transfer. A stable .part file and an atomically
/// replaced sidecar checkpoint survive process termination. Resume is attempted only when
/// the server supplied a validator (ETag or Last-Modified) and confirms the requested range.
/// </summary>
public sealed class ResumableMediaTransferService
{
    private readonly ILogger<ResumableMediaTransferService> _logger = PictureMobverLogging.CreateLogger<ResumableMediaTransferService>();
    private const int BufferSize = 256 * 1024;
    private const long CheckpointIntervalBytes = 4L * 1024 * 1024;

    public sealed record Checkpoint(
        string SourceId,
        long PostId,
        string Url,
        string? EntityTag,
        DateTimeOffset? LastModified,
        long? TotalLength);

    public async Task<string> DownloadAsync(
        IResumableGalleryDownloadProvider provider,
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destinationDirectory);
        var fileName = Path.GetFileName(provider.GetDownloadFileName(post));
        if (string.IsNullOrWhiteSpace(fileName))
            throw new InvalidDataException("The provider returned an invalid media file name.");

        var destination = Path.Combine(destinationDirectory, fileName);
        if (File.Exists(destination)) return destination;

        var partPath = destination + ".part";
        var checkpointPath = partPath + ".json";
        var mediaUri = new Uri(post.FileUrl, UriKind.Absolute);
        var checkpoint = await ReadCheckpointAsync(checkpointPath, cancellationToken);
        var offset = 0L;
        _logger.LogDebug("Media transfer started. Source={SourceId} PostId={PostId}", post.SourceId, post.Id);

        if (File.Exists(partPath))
        {
            var actualLength = new FileInfo(partPath).Length;
            var canResume = actualLength > 0 &&
                checkpoint is not null &&
                checkpoint.SourceId == post.SourceId &&
                checkpoint.PostId == post.Id &&
                string.Equals(checkpoint.Url, mediaUri.AbsoluteUri, StringComparison.Ordinal) &&
                (!string.IsNullOrWhiteSpace(checkpoint.EntityTag) || checkpoint.LastModified.HasValue);

            if (canResume)
            {
                offset = actualLength;
                _logger.LogInformation("Resuming partial media transfer. Source={SourceId} PostId={PostId} ExistingBytes={Bytes}",
                    post.SourceId, post.Id, offset);
            }
            else
                DeletePartial(partPath, checkpointPath);
        }
        else
        {
            TryDelete(checkpointPath);
        }

        var restartedAfterRangeRejection = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var response = await provider.OpenDownloadAsync(
                mediaUri,
                offset,
                offset > 0 ? checkpoint?.EntityTag : null,
                offset > 0 ? checkpoint?.LastModified : null,
                cancellationToken);

            if (response.StatusCode == (int)HttpStatusCode.NotFound || response.StatusCode == (int)HttpStatusCode.Gone)
                throw new GalleryHttpException(
                    $"Media not found: {mediaUri}", (HttpStatusCode)response.StatusCode,
                    response.RetryAfterDelay, response.RetryAfterDate);

            if (offset > 0 && response.StatusCode == (int)HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                if (checkpoint?.TotalLength == offset && ValidatorsMatch(checkpoint, response))
                    return await FinalizeAsync(partPath, checkpointPath, destination, offset, cancellationToken);

                if (restartedAfterRangeRejection)
                    throw new InvalidDataException("The media server rejected the byte range twice.");
                DeletePartial(partPath, checkpointPath);
                checkpoint = null;
                offset = 0;
                restartedAfterRangeRejection = true;
                continue;
            }

            var append = offset > 0 &&
                response.StatusCode == (int)HttpStatusCode.PartialContent &&
                response.RangeStart == offset &&
                ValidatorsMatch(checkpoint!, response);

            if (offset > 0 && !append)
            {
                // A 200 response to Range means the server ignored the range. Never append
                // a full response to a partial file; restart safely from byte zero.
                if (response.StatusCode == (int)HttpStatusCode.PartialContent)
                {
                    // A partial response with a wrong start or changed validator cannot be
                    // safely treated as a full file. Discard it and request byte zero.
                    if (restartedAfterRangeRejection)
                        throw new InvalidDataException("The media server returned an invalid byte range twice.");
                    DeletePartial(partPath, checkpointPath);
                    checkpoint = null;
                    offset = 0;
                    restartedAfterRangeRejection = true;
                    continue;
                }

                if (response.StatusCode >= 400)
                    throw new GalleryHttpException(
                        $"Media range request failed with HTTP {response.StatusCode}.",
                        (HttpStatusCode)response.StatusCode, response.RetryAfterDelay, response.RetryAfterDate);
                if (response.StatusCode != (int)HttpStatusCode.OK)
                    throw new HttpRequestException($"Unexpected HTTP status {response.StatusCode} for media range.");

                if (restartedAfterRangeRejection)
                    throw new InvalidDataException("The media server did not honor the requested byte range.");
                DeletePartial(partPath, checkpointPath);
                checkpoint = null;
                offset = 0;
                restartedAfterRangeRejection = true;
                // A 200 response already contains the full file, so consume this response
                // as a fresh transfer instead of issuing a duplicate request.
                append = false;
            }
            else if (offset == 0 && response.StatusCode != (int)HttpStatusCode.OK)
            {
                if (response.StatusCode >= 400)
                    throw new GalleryHttpException(
                        $"Media request failed with HTTP {response.StatusCode}.",
                        (HttpStatusCode)response.StatusCode, response.RetryAfterDelay, response.RetryAfterDate);
                throw new InvalidDataException($"Unexpected HTTP status {response.StatusCode} for a full media request.");
            }

            var startOffset = append ? offset : 0L;
            var totalLength = response.TotalLength ??
                (response.ContentLength.HasValue ? startOffset + response.ContentLength.Value : post.IsSample ? null : post.FileSize);
            var currentCheckpoint = new Checkpoint(
                post.SourceId, post.Id, mediaUri.AbsoluteUri,
                response.EntityTag, response.LastModified, totalLength);

            // Persist the validator before the first body byte. This also covers a hard
            // process termination before the first periodic 4 MiB checkpoint.
            await WriteCheckpointAsync(checkpointPath, currentCheckpoint, cancellationToken);
            var mode = append ? FileMode.Append : FileMode.Create;
            await using (var target = new FileStream(partPath, mode, FileAccess.Write, FileShare.Read,
                BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[BufferSize];
                var received = startOffset;
                var lastCheckpoint = received;
                var started = System.Diagnostics.Stopwatch.StartNew();
                progress?.Report(new GalleryDownloadProgress(startOffset, totalLength, 0, post.SourceId, post.Id));
                int read;
                try
                {
                    while ((read = await response.Content.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        received += read;
                        if (received - lastCheckpoint >= CheckpointIntervalBytes)
                        {
                            await target.FlushAsync(cancellationToken);
                            target.Flush(flushToDisk: true);
                            await WriteCheckpointAsync(checkpointPath, currentCheckpoint, cancellationToken);
                            lastCheckpoint = received;
                        }

                        progress?.Report(new GalleryDownloadProgress(
                            received, totalLength,
                            received / Math.Max(started.Elapsed.TotalSeconds, 0.001),
                            post.SourceId, post.Id));
                    }

                    await target.FlushAsync(cancellationToken);
                    target.Flush(flushToDisk: true);
                    await WriteCheckpointAsync(checkpointPath, currentCheckpoint, cancellationToken);
                }
                catch
                {
                    // Flush the bytes already received before the worker releases the item.
                    await target.FlushAsync(CancellationToken.None);
                    target.Flush(flushToDisk: true);
                    if (target.Length > 0 && HasValidator(currentCheckpoint))
                        await WriteCheckpointAsync(checkpointPath, currentCheckpoint, CancellationToken.None);
                    throw;
                }

                var actualLength = target.Length;
                if (actualLength == 0)
                    throw new InvalidDataException("The media server returned an empty file.");
                if (totalLength is > 0 && actualLength != totalLength)
                    throw new IOException($"Incomplete media transfer: received {actualLength:N0} of {totalLength:N0} bytes.");

                cancellationToken.ThrowIfCancellationRequested();
                target.Close();
                var finalPath = await FinalizeAsync(partPath, checkpointPath, destination, actualLength, cancellationToken);
                progress?.Report(new GalleryDownloadProgress(actualLength, totalLength ?? actualLength,
                    actualLength / Math.Max(started.Elapsed.TotalSeconds, 0.001),
                    post.SourceId, post.Id, true));
                _logger.LogInformation("Media transfer completed. Source={SourceId} PostId={PostId} Bytes={Bytes} ElapsedMs={ElapsedMs:F0}",
                    post.SourceId, post.Id, actualLength, started.Elapsed.TotalMilliseconds);
                return finalPath;
            }
        }
    }

    private static bool ValidatorsMatch(Checkpoint checkpoint, GalleryMediaResponse response)
    {
        if (IsStrongEntityTag(checkpoint.EntityTag))
            return string.Equals(checkpoint.EntityTag, response.EntityTag, StringComparison.Ordinal);
        return checkpoint.LastModified.HasValue && checkpoint.LastModified == response.LastModified;
    }

    private static bool HasValidator(Checkpoint checkpoint) =>
        IsStrongEntityTag(checkpoint.EntityTag) || checkpoint.LastModified.HasValue;

    private static bool IsStrongEntityTag(string? entityTag) =>
        !string.IsNullOrWhiteSpace(entityTag) &&
        !entityTag.StartsWith("W/", StringComparison.OrdinalIgnoreCase);

    private static Task<string> FinalizeAsync(
        string partPath, string checkpointPath, string destination, long length,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(partPath) || new FileInfo(partPath).Length != length)
            throw new InvalidDataException("The partial file changed before finalization.");
        if (File.Exists(destination))
            File.Delete(partPath);
        else
            File.Move(partPath, destination);
        TryDelete(checkpointPath);
        return Task.FromResult(destination);
    }

    private static async Task<Checkpoint?> ReadCheckpointAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await JsonSerializer.DeserializeAsync(
                stream, ResumableMediaTransferJsonContext.Default.Checkpoint, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            TryDelete(path);
            return null;
        }
    }

    private static async Task WriteCheckpointAsync(string path, Checkpoint checkpoint, CancellationToken cancellationToken)
    {
        // A unique temporary name prevents collisions if the same post is accidentally
        // scheduled by more than one lane. The final sidecar is still replaced atomically.
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await JsonSerializer.SerializeAsync(
                    stream, checkpoint, ResumableMediaTransferJsonContext.Default.Checkpoint, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static void DeletePartial(string partPath, string checkpointPath)
    {
        TryDelete(partPath);
        TryDelete(checkpointPath);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}


[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ResumableMediaTransferService.Checkpoint))]
internal sealed partial class ResumableMediaTransferJsonContext : JsonSerializerContext { }
