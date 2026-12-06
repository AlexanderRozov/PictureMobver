namespace PictureMobver.Application.Gallery;

/// <summary>Streams media into an isolated stage file and atomically promotes verified files.</summary>
public interface IMediaFileStore
{
    Task<StagedMediaFile> StageAsync(Stream source, string? extension, long maxBytes,
        CancellationToken cancellationToken = default);
    Task<string> SaveAtomicallyAsync(string requestedPath, Stream source, long expectedLength,
        string expectedSha256, CancellationToken cancellationToken = default);
    Task DeleteStagedAsync(string stagedPath);
}
