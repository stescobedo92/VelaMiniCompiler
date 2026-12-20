using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class ResultTests
{
    [Fact]
    public void Ok_WhenCreated_ExposesSuccessfulValue()
    {
        Result<int, string> result = Result.Ok<int, string>(42);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(42, result.Value);
        Assert.Throws<InvalidOperationException>(() => _ = result.Error);
    }

    [Fact]
    public void Fail_WhenCreated_ExposesErrorValue()
    {
        Result<int, string> result = Result.Fail<int, string>("invalid input");

        Assert.True(result.IsFailure);
        Assert.False(result.IsSuccess);
        Assert.Equal("invalid input", result.Error);
        Assert.Throws<InvalidOperationException>(() => _ = result.Value);
    }

    [Fact]
    public void ToString_UsesReadableOkAndErrForms()
    {
        Assert.Equal("Ok(42)", Result.Ok<int, string>(42).ToString());
        Assert.Equal("Err(invalid input)", Result.Fail<int, string>("invalid input").ToString());
    }

    [Fact]
    public void Map_WhenSuccessful_ProjectsValueAndPreservesSuccess()
    {
        Result<int, string> result = Result.Ok<int, string>(21);

        Result<int, string> mapped = result.Map(value => value * 2);

        Assert.True(mapped.IsSuccess);
        Assert.Equal(42, mapped.Value);
    }

    [Fact]
    public void Map_WhenFailed_PreservesOriginalError()
    {
        Result<int, string> result = Result.Fail<int, string>("invalid input");

        Result<int, string> mapped = result.Map(value => value * 2);

        Assert.True(mapped.IsFailure);
        Assert.Equal("invalid input", mapped.Error);
    }

    [Fact]
    public void MapError_WhenFailed_ProjectsErrorAndPreservesFailure()
    {
        Result<int, string> result = Result.Fail<int, string>("invalid input");

        Result<int, int> mapped = result.MapError(error => error.Length);

        Assert.True(mapped.IsFailure);
        Assert.Equal("invalid input".Length, mapped.Error);
    }

    [Fact]
    public void OptionAndResult_HaveValueEquality()
    {
        Assert.True(Option.Some(7) == Option.Some(7));
        Assert.True(Option.Some(7) != Option.Some(8));
        Assert.True(Option.None<int>() == default);
        Assert.False(Option.Some(0) == Option.None<int>());
        Assert.Equal(Option.Some("a").GetHashCode(), Option.Some("a").GetHashCode());

        Assert.True(Result.Ok<int, string>(1) == Result.Ok<int, string>(1));
        Assert.True(Result.Fail<int, string>("x") == Result.Fail<int, string>("x"));
        Assert.False(Result.Ok<int, int>(1) == Result.Fail<int, int>(1));

        var keys = new HashSet<Option<int>> { Option.Some(1), Option.Some(1), Option.None<int>() };
        Assert.Equal(2, keys.Count);
    }
}
