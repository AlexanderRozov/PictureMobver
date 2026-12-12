using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.Gallery;

internal enum GalleryViewerLoadResult
{
    Loaded,
    OutOfRange,
    Failed
}

/// <summary>
/// UI adapter for viewer navigation and next-item prefetch scheduling. The window supplies the
/// media-loading and prefetch adapters; navigation rules remain in GalleryViewerNavigator.
/// </summary>
internal sealed class GalleryViewerController
{
    private readonly IReadOnlyList<GalleryPost> _posts;
    private readonly GalleryViewerNavigator _navigator;
    private readonly GalleryViewerState _state;
    private readonly Func<GalleryPost, int, CancellationToken, Task<GalleryViewerLoadResult>> _loadMedia;
    private readonly Action<ViewerPosition?>? _prefetchNext;

    public GalleryViewerController(
        IReadOnlyList<GalleryPost> posts,
        int selectedIndex,
        GalleryViewerState state,
        Func<GalleryPost, int, CancellationToken, Task<GalleryViewerLoadResult>> loadMedia,
        Action<ViewerPosition?>? prefetchNext = null)
    {
        ArgumentNullException.ThrowIfNull(posts);
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _loadMedia = loadMedia ?? throw new ArgumentNullException(nameof(loadMedia));
        _prefetchNext = prefetchNext;
        _posts = posts;
        _navigator = new GalleryViewerNavigator { PostCount = posts.Count, PostIndex = selectedIndex };
        PublishNavigation();
    }

    public GalleryViewerState State => _state;
    public int PostIndex => _navigator.PostIndex;
    public int MediaIndex => _navigator.MediaIndex;
    public GalleryPost? CurrentPost =>
        (uint)_navigator.PostIndex < (uint)_posts.Count
            ? _posts[_navigator.PostIndex]
            : null;
    public ViewerPosition? PeekNext() => _navigator.PeekNext();

    public async Task<bool> LoadCurrentAsync(CancellationToken cancellationToken = default) =>
        await LoadCurrentMediaAsync(cancellationToken) == GalleryViewerLoadResult.Loaded;

    public async Task NavigateNextAsync(CancellationToken cancellationToken = default)
    {
        if (_state.IsLoading || _posts.Count == 0) return;

        switch (_navigator.PlanNext())
        {
            case ViewerStep.NextMedia:
                {
                    var previousMediaIndex = _navigator.MediaIndex;
                    _navigator.MediaIndex++;
                    PublishNavigation();
                    var result = await LoadCurrentMediaAsync(cancellationToken);
                    if (result == GalleryViewerLoadResult.Loaded) return;

                    if (result == GalleryViewerLoadResult.OutOfRange)
                    {
                        _navigator.MarkMediaEnded(previousMediaIndex);
                        if (_navigator.TryMoveToGallery(1))
                            await LoadCurrentMediaAsync(cancellationToken);
                        else
                        {
                            PublishNavigation();
                            await LoadCurrentMediaAsync(cancellationToken);
                        }
                        return;
                    }

                    _navigator.MediaIndex = previousMediaIndex;
                    PublishNavigation();
                    await LoadCurrentMediaAsync(cancellationToken);
                    return;
                }
            case ViewerStep.NextGallery:
                if (_navigator.TryMoveToGallery(1))
                {
                    PublishNavigation();
                    await LoadCurrentMediaAsync(cancellationToken);
                }
                return;
        }
    }

    public async Task NavigatePreviousAsync(CancellationToken cancellationToken = default)
    {
        if (_state.IsLoading || _posts.Count == 0) return;
        switch (_navigator.PlanPrevious())
        {
            case ViewerStep.PreviousMedia:
                _navigator.MediaIndex--;
                PublishNavigation();
                await LoadCurrentMediaAsync(cancellationToken);
                break;
            case ViewerStep.PreviousGallery:
                if (_navigator.TryMoveToGallery(-1))
                {
                    PublishNavigation();
                    await LoadCurrentMediaAsync(cancellationToken);
                }
                break;
        }
    }

    public void SetPosition(int postIndex, int mediaIndex, int? mediaCount)
    {
        _navigator.PostIndex = postIndex;
        _navigator.MediaIndex = mediaIndex;
        _navigator.SetMediaCount(mediaCount);
        PublishNavigation();
    }

    public void SetMediaCount(int? count)
    {
        _navigator.SetMediaCount(count);
        PublishNavigation();
    }

    public void MarkMediaEnded(int lastValidIndex)
    {
        _navigator.MarkMediaEnded(lastValidIndex);
        PublishNavigation();
    }

    public void SetStatus(string status) => _state.Status = status;

    private async Task<GalleryViewerLoadResult> LoadCurrentMediaAsync(CancellationToken cancellationToken)
    {
        var post = CurrentPost;
        if (post is null)
        {
            SetStatus("No gallery post selected.");
            return GalleryViewerLoadResult.Failed;
        }

        _state.IsLoading = true;
        SetStatus($"Loading {post.SourceId} #{post.Id}…");
        try
        {
            var result = await _loadMedia(post, MediaIndex, cancellationToken);
            if (result == GalleryViewerLoadResult.Loaded)
                _prefetchNext?.Invoke(_navigator.PeekNext());

            if (result == GalleryViewerLoadResult.Loaded && _state.Status.StartsWith("Loading ", StringComparison.Ordinal))
                SetStatus("Loaded");
            else if (result == GalleryViewerLoadResult.OutOfRange)
                SetStatus("Image index is outside the gallery.");
            else if (result == GalleryViewerLoadResult.Failed && _state.Status.StartsWith("Loading ", StringComparison.Ordinal))
                SetStatus("Image could not be loaded.");
            return result;
        }
        catch (OperationCanceledException)
        {
            // Cancellation is a control-flow outcome even when the caller's token is not the
            // token that was cancelled (for example, a viewer-owned operation is being stopped).
            SetStatus("Loading cancelled.");
            throw;
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message);
            return GalleryViewerLoadResult.Failed;
        }
        finally
        {
            _state.IsLoading = false;
            PublishNavigation();
        }
    }

    private void PublishNavigation() =>
        _state.UpdateNavigation(
            CurrentPost, _navigator.PostCount, _navigator.PostIndex, _navigator.MediaIndex,
            _navigator.MediaCount, _navigator.MediaCountKnown,
            _navigator.CanGoPrevious, _navigator.CanGoNext);
}
