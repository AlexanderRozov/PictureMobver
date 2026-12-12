using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PictureMobver.App.Lane;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PictureMobver.App.Gallery;

// UI-only wrapper keeps Avalonia Bitmap types out of the Core and Infrastructure layers.
public sealed class GalleryPostPreview : INotifyPropertyChanged, IDisposable
{
    private Bitmap? _thumbnail;
    private bool _thumbnailFailed;
    private bool _thumbnailLoaded;
    private bool _isSelected;
    private GalleryDownloadState _downloadState;
    private int _lane;
    private string? _downloadMessage;
    private IReadOnlyList<string> _localTags = [];

    private static readonly IBrush NormalBorder = new SolidColorBrush(Color.Parse("#303640"));
    private static readonly IBrush DoneBorder = new SolidColorBrush(Color.Parse("#3FB950"));
    private static readonly IBrush ReducedBorder = new SolidColorBrush(Color.Parse("#F5A623"));
    private static readonly IBrush FailedBorder = new SolidColorBrush(Color.Parse("#E5484D"));

    public event PropertyChangedEventHandler? PropertyChanged;

    public GalleryPost Post { get; }
    public int DiscoveryPage { get; }
    public string? LocalFilePath { get; private set; }
    public bool LocalFileIsSample { get; private set; }
    public bool HasLocalFile => !string.IsNullOrWhiteSpace(LocalFilePath);
    public string LocalFileLabel => LocalFileIsSample ? "LOCAL SAMPLE" : "LOCAL";
    public string DisplayTitle => string.IsNullOrWhiteSpace(Post.SourceAuthor)
        ? Post.DisplayTitle
        : $"{Post.SourceAuthor} · {Post.SourceId} #{Post.Id}";

    public string TagText => string.IsNullOrWhiteSpace(Post.SourceText)
        ? Post.TagText
        : Post.SourceText.Length > 140
            ? Post.SourceText[..140] + "…"
            : Post.SourceText;

    /// <summary>Local, user-managed tags loaded from the Media Library.</summary>
    public IReadOnlyList<string> LocalTags => _localTags;
    public bool HasLocalTags => _localTags.Count > 0;
    public string LocalTagText => _localTags.Count == 0 ? string.Empty : $"local: {string.Join(", ", _localTags)}";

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
    /// <summary>True after a thumbnail has been fetched successfully, even if its decoded bitmap was LRU-evicted.</summary>
    public bool ThumbnailLoaded
    {
        get => _thumbnailLoaded;
        set => _thumbnailLoaded = value;
    }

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

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public GalleryDownloadState DownloadState => _downloadState;
    public bool DownloadFailed => _downloadState == GalleryDownloadState.Failed;

    public void SetLocalFile(LocalGalleryFile? file)
    {
        LocalFilePath = file?.Path;
        LocalFileIsSample = file?.IsSample == true;
        OnPropertyChanged(nameof(LocalFilePath));
        OnPropertyChanged(nameof(LocalFileIsSample));
        OnPropertyChanged(nameof(HasLocalFile));
        OnPropertyChanged(nameof(LocalFileLabel));
    }

    public void SetLocalTags(IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var normalized = tags
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (_localTags.SequenceEqual(normalized, StringComparer.OrdinalIgnoreCase))
            return;
        _localTags = normalized;
        OnPropertyChanged(nameof(LocalTags));
        OnPropertyChanged(nameof(HasLocalTags));
        OnPropertyChanged(nameof(LocalTagText));
    }

    /// <summary>Sets the tile state: lane colour while downloading, green done, orange sample-only, red failed.</summary>
    public void SetDownloadState(GalleryDownloadState state, int lane = 0, string? message = null)
    {
        _downloadState = state;
        _lane = state == GalleryDownloadState.Active ? lane : 0;
        _downloadMessage = message;
        OnPropertyChanged(nameof(DownloadState));
        OnPropertyChanged(nameof(DownloadFailed));
        OnPropertyChanged(nameof(HasLane));
        OnPropertyChanged(nameof(LaneText));
        OnPropertyChanged(nameof(LaneBrush));
        OnPropertyChanged(nameof(TileBorderBrush));
        OnPropertyChanged(nameof(TileBorderThickness));
        OnPropertyChanged(nameof(TileToolTip));
    }

    public bool HasLane => _downloadState == GalleryDownloadState.Active && _lane > 0;
    public string LaneText => _lane.ToString();
    public IBrush LaneBrush => DownloadLane.BrushFor(_lane);

    public IBrush TileBorderBrush => _downloadState switch
    {
        GalleryDownloadState.Active => DownloadLane.BrushFor(_lane),
        GalleryDownloadState.Done => DoneBorder,
        GalleryDownloadState.ReducedQuality => ReducedBorder,
        GalleryDownloadState.Failed => FailedBorder,
        _ => NormalBorder
    };

    public Thickness TileBorderThickness => _downloadState == GalleryDownloadState.None ? new Thickness(1) : new Thickness(2);

    public string TileToolTip => _downloadState switch
    {
        GalleryDownloadState.Failed when !string.IsNullOrWhiteSpace(_downloadMessage) => $"{DisplayTitle}\nNot downloaded: {_downloadMessage}",
        GalleryDownloadState.ReducedQuality => $"{DisplayTitle}\nReduced quality: {_downloadMessage}",
        GalleryDownloadState.Done when !string.IsNullOrWhiteSpace(_downloadMessage) => $"{DisplayTitle}\n{_downloadMessage}",
        _ => DisplayTitle
    };

    public GalleryPostPreview(GalleryPost post, int discoveryPage = 1)
    {
        Post = post;
        DiscoveryPage = Math.Max(1, discoveryPage);
    }

    /// <summary>Releases decoded pixels while keeping the gallery post and cached source bytes.</summary>
    public void ReleaseThumbnail()
    {
        if (_thumbnail is null) return;
        _thumbnail.Dispose();
        _thumbnail = null;
        OnPropertyChanged(nameof(Thumbnail));
        if (_thumbnailFailed)
        {
            _thumbnailFailed = false;
            OnPropertyChanged(nameof(ThumbnailFailed));
        }
    }

    public void Dispose() => ReleaseThumbnail();

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
