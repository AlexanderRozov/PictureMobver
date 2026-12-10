using System.ComponentModel;
using System.Runtime.CompilerServices;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.Gallery;

/// <summary>View-facing state for the full-size gallery viewer. Contains no workflow or I/O.</summary>
internal sealed class GalleryViewerState : INotifyPropertyChanged
{
    private GalleryPost? _currentPost;
    private int _postCount;
    private int _postIndex;
    private int _mediaIndex;
    private int _mediaCount = 1;
    private bool _mediaCountKnown = true;
    private bool _isLoading;
    private string _status = string.Empty;
    private bool _canGoPrevious;
    private bool _canGoNext;

    public event PropertyChangedEventHandler? PropertyChanged;

    public GalleryPost? CurrentPost { get => _currentPost; private set => SetField(ref _currentPost, value); }
    public int PostCount { get => _postCount; private set => SetField(ref _postCount, value); }
    public int PostIndex { get => _postIndex; private set => SetField(ref _postIndex, value); }
    public int MediaIndex { get => _mediaIndex; private set => SetField(ref _mediaIndex, value); }
    public int MediaCount { get => _mediaCount; private set => SetField(ref _mediaCount, value); }
    public bool MediaCountKnown { get => _mediaCountKnown; private set => SetField(ref _mediaCountKnown, value); }
    public bool IsLoading { get => _isLoading; internal set => SetField(ref _isLoading, value); }
    public string Status { get => _status; internal set => SetField(ref _status, value ?? string.Empty); }
    public bool CanGoPrevious { get => _canGoPrevious; private set => SetField(ref _canGoPrevious, value); }
    public bool CanGoNext { get => _canGoNext; private set => SetField(ref _canGoNext, value); }

    internal void UpdateNavigation(
        GalleryPost? currentPost, int postCount, int postIndex, int mediaIndex,
        int mediaCount, bool mediaCountKnown, bool canGoPrevious, bool canGoNext)
    {
        CurrentPost = currentPost;
        PostCount = postCount;
        PostIndex = postIndex;
        MediaIndex = mediaIndex;
        MediaCount = mediaCount;
        MediaCountKnown = mediaCountKnown;
        CanGoPrevious = canGoPrevious;
        CanGoNext = canGoNext;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}
