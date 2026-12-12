using System.Net;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// Creates the pooled <see cref="HttpClient"/> instances used by gallery providers. Every source
/// keeps its own connection budget and timeout, but the handler configuration lives here once.
/// </summary>
internal static class GalleryHttpClientFactory
{
    public static HttpClient Create(int maxConnectionsPerServer, TimeSpan timeout, bool allowAutoRedirect = true) =>
        new(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = maxConnectionsPerServer,
            AllowAutoRedirect = allowAutoRedirect,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
        })
        {
            Timeout = timeout,
        };

    /// <summary>Adds the project User-Agent unless the caller supplied a client that already has one.</summary>
    public static void EnsureUserAgent(HttpClient client, string userAgent)
    {
        if (client.DefaultRequestHeaders.UserAgent.Count == 0)
            client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }
}
