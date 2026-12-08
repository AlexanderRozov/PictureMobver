using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ApplicationResultTests
{
    [Fact]
    public void GenericSuccess_ContainsValueAndNoError()
    {
        var result = Result<int>.Success(42);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(42, result.Value);
        Assert.Null(result.Error);
    }

    [Fact]
    public void GenericFailure_ContainsErrorAndNoValue()
    {
        var error = Error.NotFound("gallery.post.missing", "The gallery post no longer exists.");

        var result = Result<string>.Failure(error);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Null(result.Value);
        Assert.Same(error, result.Error);
    }

    [Fact]
    public void GenericFailure_RejectsNullError()
    {
        Assert.Throws<ArgumentNullException>(() => Result<string>.Failure(null!));
    }

    [Fact]
    public void OperationSuccess_HasNoError()
    {
        var result = OperationResult.Success();

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Null(result.Error);
    }

    [Fact]
    public void OperationFailure_ContainsError()
    {
        var error = Error.Storage("file.write.denied", "The destination cannot be written.");

        var result = OperationResult.Failure(error);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Same(error, result.Error);
    }

    [Fact]
    public void OperationFailure_RejectsNullError()
    {
        Assert.Throws<ArgumentNullException>(() => OperationResult.Failure(null!));
    }
}
