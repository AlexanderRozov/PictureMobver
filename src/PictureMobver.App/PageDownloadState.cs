namespace PictureMobver.App;

internal sealed class PageDownloadState
{
    public int Cursor = -1;
    public int AllowedLanes;
    public long LastBackOffTick;
    public int Total;
    public int Downloaded;
    public int Skipped;
    public int Reduced;
    public int Failed;
    public int Completed =>
        Volatile.Read(ref Downloaded) + Volatile.Read(ref Skipped) +
        Volatile.Read(ref Reduced) + Volatile.Read(ref Failed);
}
