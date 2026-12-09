namespace PictureMobver.Core.Media;

public interface IMediaSearchRepository
{
    Task<IReadOnlyList<MediaSearchResult>> SearchAsync(
        MediaSearchQuery query,
        CancellationToken cancellationToken = default);

    Task<long> CountAsync(
        MediaSearchQuery query,
        CancellationToken cancellationToken = default);
}