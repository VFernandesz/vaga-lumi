using System.Globalization;

namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// A month in a year, which is the precision a résumé period actually has.
/// </summary>
/// <remarks>
/// <para>
/// Not a <see cref="DateOnly"/> and not a <see cref="DateTimeOffset"/>. Nobody remembers the day
/// they started a job, and a date type would force one to be invented — then printed, compared and
/// eventually believed. A type that cannot hold a day cannot leak a day somebody made up.
/// </para>
/// <para>
/// No time zone either, for the same reason. "March 2024" is the same March everywhere, and
/// attaching an offset to it would make a résumé read differently depending on where it is
/// rendered.
/// </para>
/// </remarks>
public readonly record struct YearMonth : IComparable<YearMonth>
{
    /// <summary>
    /// Early enough for anybody's first job and late enough to be a typo rather than a career.
    /// </summary>
    public const int MinYear = 1950;

    /// <summary>
    /// The bound is deliberately not "this year": a course or a contract that ends next year is an
    /// ordinary thing to write down, and a clock in a value object would make equality depend on
    /// when it was asked.
    /// </summary>
    public const int MaxYear = 2100;

    private YearMonth(int year, int month)
    {
        Year = year;
        Month = month;
    }

    public int Year { get; }

    public int Month { get; }

    public static bool operator <(YearMonth left, YearMonth right) => left.CompareTo(right) < 0;

    public static bool operator >(YearMonth left, YearMonth right) => left.CompareTo(right) > 0;

    public static bool operator <=(YearMonth left, YearMonth right) => left.CompareTo(right) <= 0;

    public static bool operator >=(YearMonth left, YearMonth right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Reads a year and a month.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// When the year is outside <see cref="MinYear"/>..<see cref="MaxYear"/> or the month is not
    /// 1..12.
    /// </exception>
    public static YearMonth Of(int year, int month)
    {
        if (year is < MinYear or > MaxYear)
        {
            throw new ArgumentOutOfRangeException(
                nameof(year),
                year,
                $"A year must be between {MinYear} and {MaxYear}.");
        }

        if (month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(
                nameof(month),
                month,
                "A month must be between 1 and 12.");
        }

        return new YearMonth(year, month);
    }

    /// <summary>
    /// Reads the <c>yyyy-MM</c> form, which is what crosses the wire and what is stored.
    /// </summary>
    /// <remarks>
    /// Strict on purpose: exactly four digits, a hyphen, exactly two digits. Accepting
    /// <c>2024-3</c> or <c>03/2024</c> would mean the stored form depends on how somebody typed it,
    /// and two spellings of one month would stop comparing equal.
    /// </remarks>
    /// <remarks>
    /// The out parameter is a plain <see cref="YearMonth"/> rather than a nullable one, and means
    /// nothing unless the method returned <see langword="true"/> — the convention every
    /// <c>TryParse</c> follows. A nullable out on a value type would make every caller write
    /// <c>.Value</c> to get at a month the branch has already proved is there.
    /// </remarks>
    /// <returns><see langword="true"/> when the text is a month this type can hold.</returns>
    public static bool TryParse(string? text, out YearMonth value)
    {
        value = default;

        if (text is null || text.Length != 7 || text[4] != '-')
        {
            return false;
        }

        if (!int.TryParse(
                text.AsSpan(0, 4),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var year)
            || !int.TryParse(
                text.AsSpan(5, 2),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var month))
        {
            return false;
        }

        if (year is < MinYear or > MaxYear || month is < 1 or > 12)
        {
            return false;
        }

        value = new YearMonth(year, month);

        return true;
    }

    /// <summary>
    /// Reads the <c>yyyy-MM</c> form, for a value that was already valid — a stored one.
    /// </summary>
    /// <exception cref="ArgumentException">When the text is not a month in that form.</exception>
    public static YearMonth Parse(string text) =>
        TryParse(text, out var value)
            ? value
            : throw new ArgumentException($"'{text}' is not a month in yyyy-MM form.", nameof(text));

    public int CompareTo(YearMonth other) => ((Year * 12) + Month).CompareTo((other.Year * 12) + other.Month);

    /// <summary>
    /// The <c>yyyy-MM</c> form. Invariant, so a server's locale never changes what is stored.
    /// </summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}");
}
