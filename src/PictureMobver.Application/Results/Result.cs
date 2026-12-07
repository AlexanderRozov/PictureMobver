namespace PictureMobver.Application.Results;

/// <summary>
/// Represents either a successful value or an expected application failure.
/// Cancellation is deliberately not represented here: cancellation requested by a caller
/// continues to propagate through OperationCanceledException.
/// </summary>
public sealed class Result<T>
{
    private Result(bool isSuccess, T? value, Error? error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public T? Value { get; }
    public Error? Error { get; }

    public static Result<T> Success(T value) =>
        new(true, value, null);

    public static Result<T> Failure(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(false, default, error);
    }
}

/// <summary>Non-generic result for operations that do not return a value.</summary>
public sealed class OperationResult
{
    private OperationResult(bool isSuccess, Error? error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public Error? Error { get; }

    public static OperationResult Success() =>
        new(true, null);

    public static OperationResult Failure(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(false, error);
    }
}
