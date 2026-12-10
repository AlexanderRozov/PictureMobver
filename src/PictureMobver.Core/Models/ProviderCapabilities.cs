namespace PictureMobver.Core.Models;

/// <summary>Provider-neutral feature and filter metadata for source selection and host capabilities.</summary>
public sealed record ProviderCapabilities(
    bool SupportsSearch,
    bool SupportsTagSuggestions,
    bool SupportsPagination,
    bool SupportsAuthentication,
    bool SupportsCollections,
    bool SupportsMultipleMedia,
    bool SupportsResumableDownloads,
    bool SupportsOriginalMedia,
    IReadOnlyList<string> SupportedFilters,
    bool SupportsSingleImageDownload = false,
    bool SupportsArchiveCompletion = false)
{
    /// <summary>
    /// Conservative defaults for providers that have not yet declared their complete feature set.
    /// Existing implementations remain source-compatible while being migrated incrementally.
    /// </summary>
    public static ProviderCapabilities Legacy { get; } = new(
        SupportsSearch: true,
        SupportsTagSuggestions: false,
        SupportsPagination: true,
        SupportsAuthentication: false,
        SupportsCollections: false,
        SupportsMultipleMedia: false,
        SupportsResumableDownloads: false,
        SupportsOriginalMedia: true,
        SupportedFilters: Array.Empty<string>(),
        SupportsSingleImageDownload: false,
        SupportsArchiveCompletion: false);
}
