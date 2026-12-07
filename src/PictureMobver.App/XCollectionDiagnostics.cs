using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Diagnostics;

namespace PictureMobver.App;

/// <summary>Compatibility facade for X collection events; all output uses the shared logger.</summary>
internal static class XCollectionDiagnostics
{
    private static readonly ILogger Logger = PictureMobverLogging.CreateLogger("PictureMobver.XCollection");

    public static void Log(string message, Exception? exception = null)
    {
        if (exception is null)
            Logger.LogInformation("{Event}", message);
        else
            Logger.LogError(exception, "{Event}", message);
    }
}
