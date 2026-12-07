using Vaga.Lumi.Application.Rebase;

namespace Vaga.Lumi.UnitTests.Rebase;

/// <summary>
/// The paging bounds, which exist because the API refuses rather than clamps.
/// </summary>
public sealed class RebaseJobQueryTests
{
    [Fact]
    public void Query_Defaults_ToTheFirstPage_AtTheLargestSizeTheApiAllows()
    {
        var query = new RebaseJobQuery();

        Assert.Equal(1, query.Page);
        Assert.Equal(RebaseJobQuery.MaxPageSize, query.PageSize);
    }

    /// <summary>
    /// Hidden jobs are mirrored. Dropping them at the source would leave nothing to unhide
    /// locally, so the local "unhide" button would have no job to show.
    /// </summary>
    [Fact]
    public void Query_Includes_HiddenJobs_ByDefault()
    {
        Assert.True(new RebaseJobQuery().IncludeHidden);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(RebaseJobQuery.MaxPage + 1)]
    public void Query_Rejects_APageOutsideTheApiBounds(int page)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RebaseJobQuery { Page = page });
    }

    /// <summary>
    /// The upper bound is the one that matters: the API answers 422 for a larger page size instead
    /// of clamping it, so an over-sized request returns nothing and still spends a call from a
    /// budget of sixty a minute.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(RebaseJobQuery.MaxPageSize + 1)]
    [InlineData(100)]
    public void Query_Rejects_APageSizeOutsideTheApiBounds(int pageSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new RebaseJobQuery { PageSize = pageSize });
    }

    [Fact]
    public void Query_Accepts_TheBoundsThemselves()
    {
        var query = new RebaseJobQuery
        {
            Page = RebaseJobQuery.MaxPage,
            PageSize = RebaseJobQuery.MaxPageSize,
        };

        Assert.Equal(RebaseJobQuery.MaxPage, query.Page);
        Assert.Equal(RebaseJobQuery.MaxPageSize, query.PageSize);
    }

    /// <summary>
    /// A record's <c>with</c> expression runs the init accessors again, so the guard has to hold
    /// there too — otherwise the one place a page number is most likely to be changed is the one
    /// place that is not checked.
    /// </summary>
    [Fact]
    public void Query_Keeps_ItsBounds_AcrossAWithExpression()
    {
        var query = new RebaseJobQuery();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => query with { Page = RebaseJobQuery.MaxPage + 1 });
    }
}
