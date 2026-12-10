namespace PictureMobver.Application.Gallery;

/// <summary>Creates empty or filesystem-populated local gallery file indexes.</summary>
public interface ILocalGalleryFileIndexFactory
{
    ILocalGalleryFileIndex CreateEmpty();
    ILocalGalleryFileIndex Build(string directory);
}
