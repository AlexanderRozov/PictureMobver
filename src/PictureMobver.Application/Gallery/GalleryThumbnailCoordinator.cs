using PictureMobver.Core.Models;
using System.Threading.Channels;

namespace PictureMobver.Application.Gallery;

public sealed record GalleryThumbnailBatchResult(
    int Succeeded,
    int Failed,
    int Settled,
    bool WasCancelled);

/// <summary>
/// Executes bounded, retryable thumbnail batches without depending on UI controls or bitmap types.
/// The host supplies loading and presentation callbacks for each gallery post.
/// </summary>
public sealed class GalleryThumbnailCoordinator
{
    private const int MaximumAttempts = 3;

    public async Task<GalleryThumbnailBatchResult> LoadAsync<T>(
        IReadOnlyList<GalleryPost> posts,
        int concurrency,
        Func<GalleryPost, CancellationToken, Task<T>> loadAsync,
        Func<GalleryPost, T, CancellationToken, Task> onLoadedAsync,
        Func<GalleryPost, Exception, CancellationToken, Task> onFailedAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(posts);
        ArgumentNullException.ThrowIfNull(loadAsync);
        ArgumentNullException.ThrowIfNull(onLoadedAsync);
        ArgumentNullException.ThrowIfNull(onFailedAsync);
        if (posts.Count == 0)
            return new GalleryThumbnailBatchResult(0, 0, 0, cancellationToken.IsCancellationRequested);

        concurrency = Math.Clamp(concurrency, 1, 8);
        var channel = Channel.CreateBounded<GalleryPost>(
            new BoundedChannelOptions(concurrency * 2)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleWriter = true,
                SingleReader = false
            });

        var succeeded = 0;
        var failed = 0;

        async Task ProduceAsync()
        {
            try
            {
                foreach (var post in posts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await channel.Writer.WriteAsync(post, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }

        async Task ConsumeAsync()
        {
            try
            {
                await foreach (var post in channel.Reader.ReadAllAsync(cancellationToken))
                {
                    T? value = default;
                    Exception? lastError = null;
                    var loaded = false;

                    for (var attempt = 1; attempt <= MaximumAttempts; attempt++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            value = await loadAsync(post, cancellationToken);
                            loaded = true;
                            break;
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception exception)
                        {
                            lastError = exception;
                            if (attempt < MaximumAttempts)
                                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancellationToken);
                        }
                    }

                    if (loaded)
                    {
                        await onLoadedAsync(post, value!, cancellationToken);
                        Interlocked.Increment(ref succeeded);
                    }
                    else
                    {
                        await onFailedAsync(
                            post,
                            lastError ?? new InvalidDataException("Thumbnail could not be loaded."),
                            cancellationToken);
                        Interlocked.Increment(ref failed);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        var producer = ProduceAsync();
        var consumers = Enumerable.Range(0, concurrency).Select(_ => ConsumeAsync()).ToArray();
        await Task.WhenAll(consumers.Append(producer));

        return new GalleryThumbnailBatchResult(
            Volatile.Read(ref succeeded),
            Volatile.Read(ref failed),
            Volatile.Read(ref succeeded) + Volatile.Read(ref failed),
            cancellationToken.IsCancellationRequested);
    }
}
