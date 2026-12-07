namespace PictureMobver.App;

internal sealed record GallerySourceOption(string Id, string Name)
{
    public override string ToString() => Name;
}
