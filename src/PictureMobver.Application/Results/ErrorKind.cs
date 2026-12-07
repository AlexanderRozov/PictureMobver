namespace PictureMobver.Application.Results;

public enum ErrorKind
{
    Validation,
    NotFound,
    Conflict,
    Transient,
    RateLimited,
    Storage,
    Rejected,
    Unexpected
}
