namespace PictureMobver.Application.Results;

/// <summary>Describes an expected application-level failure without requiring an exception.</summary>
public sealed record Error(
    string Code,
    string Message,
    ErrorKind Kind = ErrorKind.Unexpected)
{
    public static Error Validation(string code, string message) =>
        new(code, message, ErrorKind.Validation);

    public static Error NotFound(string code, string message) =>
        new(code, message, ErrorKind.NotFound);

    public static Error Conflict(string code, string message) =>
        new(code, message, ErrorKind.Conflict);

    public static Error Transient(string code, string message) =>
        new(code, message, ErrorKind.Transient);

    public static Error RateLimited(string code, string message) =>
        new(code, message, ErrorKind.RateLimited);

    public static Error Storage(string code, string message) =>
        new(code, message, ErrorKind.Storage);
}

/// <summary>Broad, provider-neutral classification for expected application failures.</summary>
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
