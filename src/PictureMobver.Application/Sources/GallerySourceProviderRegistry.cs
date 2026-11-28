using PictureMobver.Core.Abstractions;

namespace PictureMobver.Application.Sources;

/// <summary>Registry for remote gallery providers.</summary>
public sealed class GallerySourceProviderRegistry
{
    private readonly IReadOnlyDictionary<string, IGallerySourceProvider> _providers;

    public GallerySourceProviderRegistry(IEnumerable<IGallerySourceProvider> providers)
    {
        var map = new Dictionary<string, IGallerySourceProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            if (!map.TryAdd(provider.SourceId, provider))
                throw new InvalidOperationException($"Gallery source '{provider.SourceId}' is registered more than once.");
        }
        _providers = map;
    }

    public IGallerySourceProvider GetRequired(string sourceId) =>
        _providers.TryGetValue(sourceId, out var provider)
            ? provider
            : throw new KeyNotFoundException($"Gallery source '{sourceId}' is not registered.");

    public IReadOnlyCollection<IGallerySourceProvider> Providers => _providers.Values.ToArray();
}
