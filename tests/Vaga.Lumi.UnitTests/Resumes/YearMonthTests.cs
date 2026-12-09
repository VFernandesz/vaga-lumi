using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.UnitTests.Resumes;

/// <summary>
/// The month a résumé period is made of.
/// </summary>
/// <remarks>
/// Small type, and the rules it carries are the ones a wrong date on a résumé comes from: a
/// strictly-shaped text form, an order that is not lexicographic by accident, and no day.
/// </remarks>
public sealed class YearMonthTests
{
    [Fact]
    public void A_MonthIs_ItsYearAndItsMonth()
    {
        var month = YearMonth.Of(2024, 3);

        Assert.Equal(2024, month.Year);
        Assert.Equal(3, month.Month);
    }

    /// <summary>
    /// The stored and transmitted form. Zero-padded, so the text sorts in the order the months do —
    /// which is what lets even a hand-written query over the JSON compare correctly.
    /// </summary>
    [Theory]
    [InlineData(2024, 3, "2024-03")]
    [InlineData(2024, 12, "2024-12")]
    [InlineData(1999, 1, "1999-01")]
    public void A_Month_PrintsAsFourDigitsAndTwo(int year, int month, string expected) =>
        Assert.Equal(expected, YearMonth.Of(year, month).ToString());

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(-1)]
    public void A_MonthOutsideTheYear_IsRefused(int month) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => YearMonth.Of(2024, month));

    [Theory]
    [InlineData(YearMonth.MinYear - 1)]
    [InlineData(YearMonth.MaxYear + 1)]
    public void A_YearOutsideTheRange_IsRefused(int year) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => YearMonth.Of(year, 6));

    /// <summary>
    /// A course that ends next year is an ordinary thing to write down, so the upper bound is not
    /// "this year". A value object whose validity depended on the clock would stop comparing equal
    /// to itself over a new year.
    /// </summary>
    [Fact]
    public void A_MonthInTheFuture_IsAllowed()
    {
        var month = YearMonth.Of(2099, 12);

        Assert.Equal("2099-12", month.ToString());
    }

    [Theory]
    [InlineData("2024-03", 2024, 3)]
    [InlineData("2024-12", 2024, 12)]
    public void The_TextForm_IsRead(string text, int year, int month)
    {
        Assert.True(YearMonth.TryParse(text, out var value));
        Assert.Equal(YearMonth.Of(year, month), value);
    }

    /// <summary>
    /// Strict on purpose. Accepting any of these would mean the stored form depends on how
    /// somebody typed it, and two spellings of one month would stop comparing equal — which is
    /// exactly what decides whether saving a résumé creates a version.
    /// </summary>
    [Theory]
    [InlineData("2024-3")]
    [InlineData("2024-003")]
    [InlineData("03/2024")]
    [InlineData("2024/03")]
    [InlineData("2024-03-01")]
    [InlineData("2024")]
    [InlineData("")]
    [InlineData(" 2024-03")]
    [InlineData("2024-13")]
    [InlineData("2024-00")]
    [InlineData("abcd-ef")]
    [InlineData("+024-03")]
    [InlineData(null)]
    public void Anything_ElseIs_NotAMonth(string? text) =>
        Assert.False(YearMonth.TryParse(text, out _));

    [Fact]
    public void Parse_Throws_WhereTryParse_Answers()
    {
        Assert.Throws<ArgumentException>(() => YearMonth.Parse("03/2024"));
        Assert.Equal(YearMonth.Of(2024, 3), YearMonth.Parse("2024-03"));
    }

    /// <summary>
    /// The order a résumé is printed and compared in. Across a year boundary is the case a
    /// comparison on the month alone would get wrong.
    /// </summary>
    [Fact]
    public void Months_Compare_InTheOrderTheyHappen()
    {
        var december = YearMonth.Of(2023, 12);
        var january = YearMonth.Of(2024, 1);
        var sameDecember = YearMonth.Of(2023, 12);

        Assert.True(december < january);
        Assert.True(january > december);
        Assert.True(december <= sameDecember);
        Assert.True(december >= sameDecember);
        Assert.False(december < sameDecember);
        Assert.Equal(-1, Math.Sign(december.CompareTo(january)));
        Assert.Equal(0, december.CompareTo(sameDecember));
    }

    [Fact]
    public void The_SameMonth_IsTheSameValue()
    {
        Assert.Equal(YearMonth.Of(2024, 3), YearMonth.Of(2024, 3));
        Assert.Equal(YearMonth.Of(2024, 3).GetHashCode(), YearMonth.Of(2024, 3).GetHashCode());
        Assert.NotEqual(YearMonth.Of(2024, 3), YearMonth.Of(2024, 4));
    }
}
