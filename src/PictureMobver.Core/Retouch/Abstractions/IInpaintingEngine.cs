using PictureMobver.Core.Retouch.Models;

namespace PictureMobver.Core.Retouch.Abstractions;

public interface IInpaintingEngine
{
    Task<RetouchResult> ProcessAsync(
        RetouchRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);
}
