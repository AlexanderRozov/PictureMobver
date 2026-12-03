using System.Text;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// X download diagnostics written next to the application's SQLite databases.
/// </summary>
internal static class XWebViewDiagnostics
{
    private static readonly object Sync = new();

    public static void Log(string message, Exception? exception = null)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PictureMobver");
            Directory.CreateDirectory(directory);

            var line = new StringBuilder()
                .Append(DateTimeOffset.Now.ToString("O"))
                .Append(" [")
                .Append(Environment.CurrentManagedThreadId)
                .Append("] ")
                .Append(message);
            if (exception is not null)
                line.Append(" exception=").Append(exception);

            lock (Sync)
                File.AppendAllText(Path.Combine(directory, "x-collection.log"), line.AppendLine().ToString(), Encoding.UTF8);
        }
        catch
        {
            // Diagnostics must never interrupt a download.
        }
    }
}
