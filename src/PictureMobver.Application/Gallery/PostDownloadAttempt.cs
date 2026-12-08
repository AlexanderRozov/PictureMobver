namespace PictureMobver.Application.Gallery;

public sealed record PostDownloadAttempt(int Attempt, int MaxAttempts, string? PreviousError);
