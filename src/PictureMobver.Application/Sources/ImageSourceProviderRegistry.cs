using PictureMobver.Core.Abstractions;

namespace PictureMobver.Application.Sources;

/// <summary>Composition-time registry for pluggable image providers.</summary>
public sealed class ImageSourceProviderRegistry
{
    private readonly IReadOnlyDictionary<string, IImageSourceProvider> _providers;

    public ImageSourceProviderRegistry(IEnumerable<IImageSourceProvider> providers)
    {
        var map = new Dictionary<string, IImageSourceProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            if (!map.TryAdd(provider.ProviderId, provider))
                throw new InvalidOperationException($"Image provider '{provider.ProviderId}' is registered more than once.");
        }
        _providers = map;
    }

    public IImageSourceProvider GetRequired(string providerId) =>
        _providers.TryGetValue(providerId, out var provider)
            ? provider
            : throw new KeyNotFoundException($"Image provider '{providerId}' is not registered.");

    public IReadOnlyCollection<string> ProviderIds => _providers.Keys.ToArray();
}
