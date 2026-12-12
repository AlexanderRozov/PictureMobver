using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.Application.Gallery;

/// <summary>Loads and atomically persists Download All settings and its resumable session.</summary>
public interface IDownloadAllSettingsStore
{
    GalleryDownloadAllSettings Load();
    void Save(GalleryDownloadAllSettings settings);
}
