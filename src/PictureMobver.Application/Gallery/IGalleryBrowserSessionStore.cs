namespace PictureMobver.Application.Gallery;

/// <summary>Persistence port for the gallery browser's resumable UI/workflow state.</summary>
public interface IGalleryBrowserSessionStore
{
    GalleryBrowserSessionState Load();
    void Save(GalleryBrowserSessionState state);
}
