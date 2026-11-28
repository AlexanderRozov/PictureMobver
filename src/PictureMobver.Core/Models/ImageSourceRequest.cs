namespace PictureMobver.Core.Models;

public sealed record ImageSourceRequest(
    string SourceId,
    string Location,
    bool Recursive = true,
    IReadOnlySet<string>? Extensions = null);
