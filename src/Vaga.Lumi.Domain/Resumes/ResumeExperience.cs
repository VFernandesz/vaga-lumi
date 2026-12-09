namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// One job somebody held, and what they did in it.
/// </summary>
/// <remarks>
/// <para>
/// The period is two <see cref="YearMonth"/> values and the end is nullable, which is how "still
/// there" is expressed. A sentinel date — today, or 9999 — would be a lie that sorts correctly;
/// null is a fact.
/// </para>
/// <para>
/// Overlapping entries are allowed on purpose. Two jobs at once is an ordinary thing in this
/// industry, and a rule against it would refuse a true résumé.
/// </para>
/// </remarks>
public sealed class ResumeExperience : IEquatable<ResumeExperience>
{
    public const int CompanyMaxLength = 120;
    public const int RoleMaxLength = 120;

    /// <summary>
    /// Enough for a long career, and a bound on the request body. A résumé with more entries than
    /// this is a list of contracts, which belongs in one entry with bullets.
    /// </summary>
    public const int MaxBullets = 12;

    private readonly List<ResumeBullet> _bullets = [];

    private ResumeExperience()
    {
        // EF Core materialises this through the parameterless constructor. Nothing else should.
        Company = null!;
        Role = null!;
    }

    private ResumeExperience(
        string company,
        string role,
        YearMonth start,
        YearMonth? end,
        List<ResumeBullet> bullets)
    {
        Company = company;
        Role = role;
        Start = start;
        End = end;
        _bullets = bullets;
    }

    public string Company { get; private set; }

    public string Role { get; private set; }

    public YearMonth Start { get; private set; }

    /// <summary>When it ended, or <see langword="null"/> while it has not.</summary>
    public YearMonth? End { get; private set; }

    public IReadOnlyList<ResumeBullet> Bullets => _bullets;

    /// <summary>Whether this is the job somebody is in now.</summary>
    public bool IsCurrent => End is null;

    /// <summary>
    /// Reads one entry.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When a field is blank or too long, when there are more than <see cref="MaxBullets"/>
    /// bullets, or when the end is before the start.
    /// </exception>
    public static ResumeExperience Create(
        string company,
        string role,
        YearMonth start,
        YearMonth? end = null,
        IReadOnlyList<ResumeBullet>? bullets = null)
    {
        var namedCompany = ResumeText.Required(company, CompanyMaxLength, nameof(company), "A company");
        var namedRole = ResumeText.Required(role, RoleMaxLength, nameof(role), "A role");

        if (end is { } finished && finished < start)
        {
            throw new ArgumentException(
                $"A job cannot end ({finished}) before it started ({start}).",
                nameof(end));
        }

        var lines = bullets ?? [];

        if (lines.Count > MaxBullets)
        {
            throw new ArgumentException(
                $"One job cannot carry more than {MaxBullets} bullets.",
                nameof(bullets));
        }

        foreach (var line in lines)
        {
            ArgumentNullException.ThrowIfNull(line, nameof(bullets));
        }

        return new ResumeExperience(namedCompany, namedRole, start, end, [.. lines]);
    }

    public bool Equals(ResumeExperience? other) =>
        other is not null
        && string.Equals(Company, other.Company, StringComparison.Ordinal)
        && string.Equals(Role, other.Role, StringComparison.Ordinal)
        && Start == other.Start
        && End == other.End
        && _bullets.SequenceEqual(other._bullets);

    public override bool Equals(object? obj) => Equals(obj as ResumeExperience);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Company, StringComparer.Ordinal);
        hash.Add(Role, StringComparer.Ordinal);
        hash.Add(Start);
        hash.Add(End);

        foreach (var bullet in _bullets)
        {
            hash.Add(bullet);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => $"{Role} — {Company}";
}
