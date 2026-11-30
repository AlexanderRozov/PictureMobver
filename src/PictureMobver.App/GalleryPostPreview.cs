using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

// UI-only wrapper keeps Avalonia Bitmap types out of the Core and Infrastructure layers.
public sealed class GalleryPostPreview : INotifyPropertyChanged, IDisposable
{
    private Bitmap? _thumbnail;
    private bool _thumbnailFailed;
    private bool _downloadFailed;
    private string? _downloadError;

    private static readonly IBrush NormalBorder = new SolidColorBrush(Color.Parse("#303640"));
    private static readonly IBrush FailedBorder = new SolidColorBrush(Color.Parse("#E5484D"));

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

    /// <summary>True once the preview could not be loaded after all attempts.</summary>
    public bool ThumbnailFailed
    {
        get => _thumbnailFailed;
        set
        {
            if (_thumbnailFailed == value) return;
            _thumbnailFailed = value;
            OnPropertyChanged();
        }
    }

    /// <summary>True when the original could not be downloaded after all attempts (shown as a red frame).</summary>
    public bool DownloadFailed
    {
        get => _downloadFailed;
        set
        {
            if (_downloadFailed == value) return;
            _downloadFailed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TileBorderBrush));
            OnPropertyChanged(nameof(TileBorderThickness));
            OnPropertyChanged(nameof(TileToolTip));
        }
    }

    public string? DownloadError
    {
        get => _downloadError;
        set
        {
            if (_downloadError == value) return;
            _downloadError = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TileToolTip));
        }
    }

    public IBrush TileBorderBrush => _downloadFailed ? FailedBorder : NormalBorder;
    public Thickness TileBorderThickness => _downloadFailed ? new Thickness(2) : new Thickness(1);
    public string TileToolTip => _downloadFailed && !string.IsNullOrWhiteSpace(_downloadError)
        ? $"{DisplayTitle}\nNot downloaded: {_downloadError}"
        : DisplayTitle;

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
