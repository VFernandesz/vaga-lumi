using Vaga.Lumi.Application.Rebase;

namespace Vaga.Lumi.UnitTests.Rebase;

/// <summary>
/// The result type, whose job is to make "it worked" and "there is no page" impossible to confuse.
/// </summary>
public sealed class RebaseCatalogResultTests
{
    [Fact]
    public void Success_Carries_ThePage()
    {
        var page = new RebaseJobPage { Total = 1 };

        var result = RebaseCatalogResult.Success(page);

        Assert.True(result.IsSuccess);
        Assert.Equal(RebaseCatalogOutcome.Success, result.Outcome);
        Assert.Same(page, result.Page);
        Assert.Null(result.RetryAfter);
    }

    [Fact]
    public void Success_Rejects_ANullPage()
    {
        Assert.Throws<ArgumentNullException>(() => RebaseCatalogResult.Success(null!));
    }

    /// <summary>
    /// A failure never carries a page, so a caller that branches on the outcome cannot be handed
    /// jobs it was told do not exist — and one that forgets to branch gets a null it has to face.
    /// </summary>
    [Theory]
    [InlineData(RebaseCatalogOutcome.TokenInvalid)]
    [InlineData(RebaseCatalogOutcome.AccountWithoutAccess)]
    [InlineData(RebaseCatalogOutcome.RateLimited)]
    [InlineData(RebaseCatalogOutcome.Unavailable)]
    [InlineData(RebaseCatalogOutcome.UnexpectedResponse)]
    public void Failure_Carries_NoPage(RebaseCatalogOutcome outcome)
    {
        var result = RebaseCatalogResult.Failure(outcome);

        Assert.False(result.IsSuccess);
        Assert.Equal(outcome, result.Outcome);
        Assert.Null(result.Page);
    }

    [Fact]
    public void Failure_Keeps_TheRetryHint()
    {
        var result = RebaseCatalogResult.Failure(
            RebaseCatalogOutcome.RateLimited,
            TimeSpan.FromSeconds(42));

        Assert.Equal(TimeSpan.FromSeconds(42), result.RetryAfter);
    }

    /// <summary>
    /// Without this guard a caller could produce a successful result with no page at all, which is
    /// the one state the whole type exists to rule out.
    /// </summary>
    [Fact]
    public void Failure_Refuses_TheSuccessfulOutcome()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => RebaseCatalogResult.Failure(RebaseCatalogOutcome.Success));
    }
}
