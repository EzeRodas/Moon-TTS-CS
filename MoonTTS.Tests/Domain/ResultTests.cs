using MoonTTS.Domain.Common;
using Xunit;

namespace MoonTTS.Tests.Domain;

/* File Structure:
        - ResultTests (Class)
            - Success_WithoutArguments_SetsIsSuccessAndClearsErrors()
            - Failure_WithMessageOnly_SetsIsFailureAndMessage()
            - Failure_WithMessageAndException_SetsBothProperties()
            - Failure_WithExceptionOnly_UsesExceptionMessage()
            - DefaultStruct_Result_IsFailureWithNullDetails()
            - GenericSuccess_WithValue_SetsValueAndIsSuccess()
            - GenericFailure_WithMessageOnly_SetsDefaultValueAndMessage()
            - GenericFailure_WithMessageAndException_SetsDefaultValueAndBothErrors()
            - GenericFailure_WithExceptionOnly_SetsDefaultValueAndExceptionMessage()
            - GenericImplicitConversion_FromValue_CreatesSuccessfulResult()
            - DefaultStruct_GenericResult_IsFailureWithDefaultValueAndNullDetails()
*/

/* Unit tests for Result and Result<T> factory methods, implicit conversion, and default struct state */
public sealed class ResultTests
{
    /* Verifies Result.Success() initializes a successful result with no error details */
    [Fact]
    public void Success_WithoutArguments_SetsIsSuccessAndClearsErrors()
    {
        // Arrange & Act
        Result result = Result.Success();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Null(result.ErrorMessage);
        Assert.Null(result.Exception);
    }

    /* Verifies Result.Failure(string) sets failure state with the provided message and null exception */
    [Fact]
    public void Failure_WithMessageOnly_SetsIsFailureAndMessage()
    {
        // Arrange
        string error = "Engine initialization failed.";

        // Act
        Result result = Result.Failure(error);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal(error, result.ErrorMessage);
        Assert.Null(result.Exception);
    }

    /* Verifies Result.Failure(string, Exception) preserves both the custom message and exception */
    [Fact]
    public void Failure_WithMessageAndException_SetsBothProperties()
    {
        // Arrange
        string error = "Synthesis timed out.";
        var exception = new TimeoutException("Inner timeout");

        // Act
        Result result = Result.Failure(error, exception);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal(error, result.ErrorMessage);
        Assert.Same(exception, result.Exception);
    }

    /* Verifies Result.Failure(Exception) populates ErrorMessage from exception.Message */
    [Fact]
    public void Failure_WithExceptionOnly_UsesExceptionMessage()
    {
        // Arrange
        var exception = new InvalidOperationException("Device unavailable");

        // Act
        Result result = Result.Failure(exception);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal("Device unavailable", result.ErrorMessage);
        Assert.Same(exception, result.Exception);
    }

    /* Verifies default(Result) represents a failed state with null message and exception */
    [Fact]
    public void DefaultStruct_Result_IsFailureWithNullDetails()
    {
        // Arrange
        Result result = default;

        // Act
        bool isSuccess = result.IsSuccess;
        bool isFailure = result.IsFailure;

        // Assert
        Assert.False(isSuccess);
        Assert.True(isFailure);
        Assert.Null(result.ErrorMessage);
        Assert.Null(result.Exception);
    }

    /* Verifies Result<T>.Success(value) stores the typed value with no error details */
    [Fact]
    public void GenericSuccess_WithValue_SetsValueAndIsSuccess()
    {
        // Arrange
        int expected = 42;

        // Act
        Result<int> result = Result<int>.Success(expected);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(expected, result.Value);
        Assert.Null(result.ErrorMessage);
        Assert.Null(result.Exception);
    }

    /* Verifies Result<T>.Failure(string) sets default(T) and the error message */
    [Fact]
    public void GenericFailure_WithMessageOnly_SetsDefaultValueAndMessage()
    {
        // Arrange
        string error = "Model not found.";

        // Act
        Result<string> result = Result<string>.Failure(error);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Null(result.Value);
        Assert.Equal(error, result.ErrorMessage);
        Assert.Null(result.Exception);
    }

    /* Verifies Result<T>.Failure(string, Exception) sets default(T), message, and exception */
    [Fact]
    public void GenericFailure_WithMessageAndException_SetsDefaultValueAndBothErrors()
    {
        // Arrange
        string error = "Failed to load configuration.";
        var exception = new IOException("Disk read error");

        // Act
        Result<int> result = Result<int>.Failure(error, exception);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal(0, result.Value);
        Assert.Equal(error, result.ErrorMessage);
        Assert.Same(exception, result.Exception);
    }

    /* Verifies Result<T>.Failure(Exception) sets default(T) and copies exception.Message */
    [Fact]
    public void GenericFailure_WithExceptionOnly_SetsDefaultValueAndExceptionMessage()
    {
        // Arrange
        var exception = new ArgumentOutOfRangeException("speed", "Speed out of bounds");

        // Act
        Result<string> result = Result<string>.Failure(exception);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Null(result.Value);
        Assert.Equal(exception.Message, result.ErrorMessage);
        Assert.Same(exception, result.Exception);
    }

    /* Verifies implicit conversion from T produces a successful Result<T> holding that value */
    [Fact]
    public void GenericImplicitConversion_FromValue_CreatesSuccessfulResult()
    {
        // Arrange
        string payload = "kokoro/v1";

        // Act
        Result<string> result = payload;

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(payload, result.Value);
        Assert.Null(result.ErrorMessage);
        Assert.Null(result.Exception);
    }

    /* Verifies default(Result<T>) represents a failed state with default value and null details */
    [Fact]
    public void DefaultStruct_GenericResult_IsFailureWithDefaultValueAndNullDetails()
    {
        // Arrange
        Result<string> result = default;

        // Act
        bool isSuccess = result.IsSuccess;
        bool isFailure = result.IsFailure;

        // Assert
        Assert.False(isSuccess);
        Assert.True(isFailure);
        Assert.Null(result.Value);
        Assert.Null(result.ErrorMessage);
        Assert.Null(result.Exception);
    }
}
