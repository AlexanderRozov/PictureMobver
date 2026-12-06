namespace PictureMobver.Application.Gallery;

/// <summary>Persists already-fetched media without exposing filesystem policy to the UI.</summary>
public interface IMediaFileStore
{
    Task<string> SaveAtomicallyAsync(
        string requestedPath,
        ReadOnlyMemory<byte> content,
        string expectedSha256,
        CancellationToken cancellationToken = default);
}
