namespace PictureMobver.App;

internal sealed record PageDownloadResult(int Downloaded, int Skipped, int Reduced, int Failed);
