namespace PictureMobver.App.Gallery;

internal sealed record GallerySourceOption(string Id, string Name)
{
    public override string ToString() => Name;
}
