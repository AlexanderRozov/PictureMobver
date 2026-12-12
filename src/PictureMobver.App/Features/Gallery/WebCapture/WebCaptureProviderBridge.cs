using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Provider-specific operations needed by the shared capture presenter. The provider keeps
/// its own payload schema and URL rules; the presenter only sees these four operations.
/// </summary>
internal sealed record WebCaptureProviderBridge(
    IGallerySourceProvider Provider,
    Func<string, bool, int> Publish,
    Func<IReadOnlyList<GalleryPost>> DrainPending,
    Func<WebCaptureCounts> ReadCounts);
