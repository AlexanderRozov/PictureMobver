namespace PictureMobver.Application.Results;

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
