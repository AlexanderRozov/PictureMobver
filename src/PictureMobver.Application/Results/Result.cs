namespace PictureMobver.Application.Results;

/// <summary>Represents the result of an operation that may succeed with a value or fail with an error.</summary>
public sealed record Result<T>(T? Value, Error? Error)
{
    public bool IsSuccess => Error == null;
    public bool IsFailure => Error != null;

    public static Result<T> Success(T value) => new(value, null);

    public static Result<T> Failure(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(default, error);
    }

    public TResult Match<TResult>(
        Func<T, TResult> onSuccess,
        Func<Error, TResult> onFailure) =>
        IsSuccess ? onSuccess(Value!) : onFailure(Error!);

    public Task<TResult> MatchAsync<TResult>(
        Func<T, Task<TResult>> onSuccess,
        Func<Error, Task<TResult>> onFailure) =>
        IsSuccess ? onSuccess(Value!) : onFailure(Error!);
}
