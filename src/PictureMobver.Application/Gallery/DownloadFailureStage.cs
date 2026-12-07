using System.Net;
using System.Runtime.ExceptionServices;
using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery;

public enum DownloadFailureStage
{
    Unknown,
    Transport,
    Validation,
    LocalStorage
}
