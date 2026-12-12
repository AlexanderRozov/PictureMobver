using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryThumbnailPipelineStateTests
{
    [Fact]
    public void BatchAndRestore_AreMutuallyExclusive()
    {
        using var state = new GalleryThumbnailPipelineState();

        Assert.True(state.TryBeginBatch(out var generation, out _));
        Assert.True(state.IsBatchLoading);
        Assert.False(state.TryBeginRestore(out _, out _));

        state.EndBatch(generation);

        Assert.True(state.TryBeginRestore(out var restoreGeneration, out _));
        Assert.False(state.TryBeginBatch(out _, out _));
        state.EndRestore(restoreGeneration);
        Assert.False(state.IsRestoreLoading);
    }

    [Fact]
    public void Restart_CancelsPreviousGenerationAndResetsLifecycle()
    {
        using var state = new GalleryThumbnailPipelineState();
        Assert.True(state.TryBeginBatch(out var oldGeneration, out var oldToken));

        var newGeneration = state.Restart();

        Assert.True(oldToken.IsCancellationRequested);
        Assert.True(newGeneration > oldGeneration);
        Assert.False(state.IsBatchLoading);
        Assert.False(state.IsRestoreLoading);
        Assert.False(state.IsSuppressed);
        Assert.True(state.TryBeginBatch(out var activeGeneration, out _));
        Assert.Equal(newGeneration, activeGeneration);
    }

    [Fact]
    public void Suppress_CancelsCurrentGenerationAndPreventsNewWork()
    {
        using var state = new GalleryThumbnailPipelineState();
        Assert.True(state.TryBeginBatch(out _, out var token));

        state.Suppress();

        Assert.True(token.IsCancellationRequested);
        Assert.True(state.IsSuppressed);
        Assert.False(state.TryBeginRestore(out _, out _));
        Assert.False(state.TryBeginBatch(out _, out _));
    }

    [Fact]
    public void EndingOldGeneration_DoesNotClearNewGenerationState()
    {
        using var state = new GalleryThumbnailPipelineState();
        Assert.True(state.TryBeginBatch(out var oldGeneration, out _));
        var newGeneration = state.Restart();
        Assert.True(state.TryBeginRestore(out var activeGeneration, out _));

        state.EndBatch(oldGeneration);

        Assert.Equal(newGeneration, activeGeneration);
        Assert.True(state.IsRestoreLoading);
    }

    [Fact]
    public void Dispose_PreventsStartingNewWork()
    {
        var state = new GalleryThumbnailPipelineState();
        state.Dispose();

        Assert.False(state.TryBeginBatch(out _, out _));
        Assert.False(state.TryBeginRestore(out _, out _));
        Assert.Throws<ObjectDisposedException>(() => state.Restart());
    }

    [Fact]
    public void Cancel_IsIdempotentAndPreventsStartingUntilRestart()
    {
        using var state = new GalleryThumbnailPipelineState();
        var token = state.Token;

        state.Cancel();
        state.Cancel();

        Assert.True(token.IsCancellationRequested);
        Assert.False(state.TryBeginBatch(out _, out _));

        state.Restart();
        Assert.True(state.TryBeginBatch(out _, out _));
    }
}
