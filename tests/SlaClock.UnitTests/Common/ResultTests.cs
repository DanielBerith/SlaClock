using SlaClock.Domain.Common;

namespace SlaClock.UnitTests.Common;

public sealed class ResultTests
{
    private static readonly Error SampleError = Error.Validation("Sample.Code", "Something is wrong.");

    [Fact]
    public void A_successful_result_has_no_error()
    {
        var result = Result.Success();

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Null(result.Error);
    }

    [Fact]
    public void A_failed_result_exposes_its_error()
    {
        Result result = SampleError;

        Assert.True(result.IsFailure);
        Assert.False(result.IsSuccess);
        Assert.Same(SampleError, result.Error);
    }

    [Fact]
    public void A_typed_result_converts_implicitly_from_a_value()
    {
        Result<int> result = 42;

        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public void A_typed_result_converts_implicitly_from_an_error()
    {
        Result<int> result = SampleError;

        Assert.True(result.IsFailure);
        Assert.Equal(SampleError, result.Error);
    }

    [Fact]
    public void Reading_the_value_of_a_failed_result_throws_with_the_error_code()
    {
        var result = Result<string>.Failure(SampleError);

        var exception = Assert.Throws<InvalidOperationException>(() => result.Value);

        Assert.Contains("Sample.Code", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_successful_typed_result_can_hold_null()
    {
        var result = Result<string?>.Success(null);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Error_factories_set_the_error_type()
    {
        Assert.Equal(ErrorType.Validation, Error.Validation("a", "b").Type);
        Assert.Equal(ErrorType.NotFound, Error.NotFound("a", "b").Type);
        Assert.Equal(ErrorType.Conflict, Error.Conflict("a", "b").Type);
    }

    [Fact]
    public void Errors_compare_by_value()
    {
        Assert.Equal(Error.Conflict("X", "Y"), Error.Conflict("X", "Y"));
        Assert.NotEqual(Error.Conflict("X", "Y"), Error.Validation("X", "Y"));
    }
}

public sealed class TimeSpanExtensionsTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(15 * 60, 15)]
    [InlineData(59 * 60 + 54, 59)]
    [InlineData(30, 0)]
    [InlineData(-30, -1)]
    [InlineData(-60, -1)]
    [InlineData(-61, -2)]
    [InlineData(8 * 3600, 480)]
    public void Whole_minutes_round_down(int seconds, int expectedMinutes)
    {
        Assert.Equal(expectedMinutes, TimeSpan.FromSeconds(seconds).ToWholeMinutes());
    }
}
