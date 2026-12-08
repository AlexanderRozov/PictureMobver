using System.ComponentModel;
using System.Runtime.CompilerServices;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

public enum GalleryViewerLoadResult
{
    Loaded,
    OutOfRange,
    Failed
}

/// <summary>
/// UI-independent state and navigation commands for the full-size gallery viewer.
/// The host supplies only the media-loading operation; navigation policy stays here.
/// </summary>
public sealed class GalleryViewerViewModel : INotifyPropertyChanged
{
    private readonly IReadOnlyList<GalleryPost> _posts;
    private readonly GalleryViewerNavigator _navigator;
    private readonly Func<GalleryPost, int, CancellationToken, Task<GalleryViewerLoadResult>> _loadMedia;
    private bool _isLoading;
    private string _status = string.Empty;

    public GalleryViewerViewModel(
        IReadOnlyList<GalleryPost> posts,
        int selectedIndex,
        Func<GalleryPost, int, CancellationToken, Task<GalleryViewerLoadResult>> loadMedia)
    {
        ArgumentNullException.ThrowIfNull(posts);
        ArgumentNullException.ThrowIfNull(loadMedia);
        _posts = posts;
        _loadMedia = loadMedia;
        _navigator = new GalleryViewerNavigator
        {
            PostCount = posts.Count,
            PostIndex = selectedIndex
        };

        PreviousCommand = new AsyncCommand(NavigatePreviousAsync, () => CanGoPrevious && !IsLoading);
        NextCommand = new AsyncCommand(NavigateNextAsync, () => CanGoNext && !IsLoading);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AsyncCommand PreviousCommand { get; }
    public AsyncCommand NextCommand { get; }

    public GalleryPost? CurrentPost =>
        _posts.Count > 0 && (uint)_navigator.PostIndex < (uint)_posts.Count
            ? _posts[_navigator.PostIndex]
            : null;

    public int PostCount => _navigator.PostCount;
    public int PostIndex => _navigator.PostIndex;
    public int MediaIndex => _navigator.MediaIndex;
    public int MediaCount => _navigator.MediaCount;
    public bool MediaCountKnown => _navigator.MediaCountKnown;
    public bool CanGoPrevious => _navigator.CanGoPrevious;
    public bool CanGoNext => _navigator.CanGoNext;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (_isLoading == value) return;
            _isLoading = value;
            OnPropertyChanged();
            RefreshCommands();
        }
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (_status == value) return;
            _status = value;
            OnPropertyChanged();
        }
    }

    public async Task<bool> LoadCurrentAsync(CancellationToken cancellationToken = default) =>
        await LoadCurrentMediaAsync(cancellationToken) == GalleryViewerLoadResult.Loaded;

    public async Task NavigateNextAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading || _posts.Count == 0) return;

        switch (_navigator.PlanNext())
        {
            case ViewerStep.NextMedia:
            {
                var previousMediaIndex = _navigator.MediaIndex;
                _navigator.MediaIndex++;
                NotifyNavigationChanged();
                var result = await LoadCurrentMediaAsync(cancellationToken);
                if (result == GalleryViewerLoadResult.Loaded) return;

                if (result == GalleryViewerLoadResult.OutOfRange)
                {
                    _navigator.MarkMediaEnded(previousMediaIndex);
                    if (_navigator.TryMoveToGallery(1))
                        await LoadCurrentMediaAsync(cancellationToken);
                    else
                    {
                        NotifyNavigationChanged();
                        await LoadCurrentMediaAsync(cancellationToken);
                    }
                    return;
                }

                _navigator.MediaIndex = previousMediaIndex;
                NotifyNavigationChanged();
                await LoadCurrentMediaAsync(cancellationToken);
                return;
            }
            case ViewerStep.NextGallery:
                if (_navigator.TryMoveToGallery(1))
                {
                    NotifyNavigationChanged();
                    await LoadCurrentMediaAsync(cancellationToken);
                }
                return;
        }
    }

    public async Task NavigatePreviousAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading || _posts.Count == 0) return;

        switch (_navigator.PlanPrevious())
        {
            case ViewerStep.PreviousMedia:
                _navigator.MediaIndex--;
                NotifyNavigationChanged();
                await LoadCurrentMediaAsync(cancellationToken);
                break;
            case ViewerStep.PreviousGallery:
                if (_navigator.TryMoveToGallery(-1))
                {
                    NotifyNavigationChanged();
                    await LoadCurrentMediaAsync(cancellationToken);
                }
                break;
        }
    }

    public void SetPostIndex(int index)
    {
        _navigator.PostIndex = index;
        NotifyNavigationChanged();
    }

    public void SetMediaIndex(int index)
    {
        _navigator.MediaIndex = index;
        OnPropertyChanged(nameof(MediaIndex));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        RefreshCommands();
    }

    public void SetMediaCount(int? count)
    {
        _navigator.SetMediaCount(count);
        OnPropertyChanged(nameof(MediaCount));
        OnPropertyChanged(nameof(MediaCountKnown));
        OnPropertyChanged(nameof(CanGoNext));
        RefreshCommands();
    }

    public void MarkMediaEnded(int lastValidIndex)
    {
        _navigator.MarkMediaEnded(lastValidIndex);
        OnPropertyChanged(nameof(MediaCount));
        OnPropertyChanged(nameof(MediaCountKnown));
        OnPropertyChanged(nameof(MediaIndex));
        OnPropertyChanged(nameof(CanGoNext));
        RefreshCommands();
    }

    public ViewerPosition? PeekNext() => _navigator.PeekNext();

    public void SetStatus(string status) => Status = status ?? string.Empty;

    private async Task<GalleryViewerLoadResult> LoadCurrentMediaAsync(CancellationToken cancellationToken)
    {
        var post = CurrentPost;
        if (post is null)
        {
            SetStatus("No gallery post selected.");
            return GalleryViewerLoadResult.Failed;
        }

        IsLoading = true;
        Status = $"Loading {post.SourceId} #{post.Id}…";
        try
        {
            var result = await _loadMedia(post, MediaIndex, cancellationToken);
            if (result == GalleryViewerLoadResult.Loaded && Status.StartsWith("Loading ", StringComparison.Ordinal))
                Status = "Loaded";
            else if (result == GalleryViewerLoadResult.OutOfRange)
                Status = "Image index is outside the gallery.";
            else if (result == GalleryViewerLoadResult.Failed && Status.StartsWith("Loading ", StringComparison.Ordinal))
                Status = "Image could not be loaded.";
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = "Loading cancelled.";
            throw;
        }
        catch (Exception ex)
        {
            Status = ex.Message;
            return GalleryViewerLoadResult.Failed;
        }
        finally
        {
            IsLoading = false;
            NotifyNavigationChanged();
        }
    }

    private void NotifyNavigationChanged()
    {
        OnPropertyChanged(nameof(CurrentPost));
        OnPropertyChanged(nameof(PostIndex));
        OnPropertyChanged(nameof(MediaIndex));
        OnPropertyChanged(nameof(MediaCount));
        OnPropertyChanged(nameof(MediaCountKnown));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
