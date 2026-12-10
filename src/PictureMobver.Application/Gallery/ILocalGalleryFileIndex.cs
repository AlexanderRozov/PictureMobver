namespace PictureMobver.Application.Gallery;

/// <summary>Read-only and incremental operations over the selected gallery destination's local files.</summary>
public interface ILocalGalleryFileIndex
{
    int Count { get; }
    IReadOnlyCollection<string> Stems { get; }
    IReadOnlyCollection<string> OriginalStems { get; }
    bool TryGet(string sourceId, long postId, out LocalGalleryFile file);
    void Remove(string sourceId, long postId);
    void Add(string sourceId, long postId, string path);
}
