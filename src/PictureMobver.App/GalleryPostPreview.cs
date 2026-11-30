using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

// UI-only wrapper keeps Avalonia Bitmap types out of the Core and Infrastructure layers.
public sealed class GalleryPostPreview : INotifyPropertyChanged, IDisposable
{
    private Bitmap? _thumbnail;

    public event PropertyChangedEventHandler? PropertyChanged;

    public GalleryPost Post { get; }
    public string DisplayTitle => Post.DisplayTitle;
    public string TagText => Post.TagText;

    public Bitmap? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail?.Dispose();
            _thumbnail = value;
            OnPropertyChanged();
        }
    }

    public GalleryPostPreview(GalleryPost post) => Post = post;

    public void Dispose()
    {
        _thumbnail?.Dispose();
        _thumbnail = null;
        OnPropertyChanged(nameof(Thumbnail));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
