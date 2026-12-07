using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery;

public sealed record PostDownloadAttempt(int Attempt, int MaxAttempts, string? PreviousError);
