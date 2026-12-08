using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Profiles;

/// <summary>
/// One skill a person claims, with how much it counts and for how long they have had it.
/// </summary>
/// <remarks>
/// <para>
/// Created only through <see cref="Create"/>, which is what guarantees that
/// <see cref="Key"/> went through <see cref="SkillVocabulary"/>. A profile holding a raw spelling as
/// its key would score against nothing.
/// </para>
/// <para>
/// Equality is by value, over all four members. The profile's change detection depends on it: a
/// save that only reordered the list must not count as a change, and a save that moved one weight
/// must.
/// </para>
/// </remarks>
public sealed class ProfileSkill : IEquatable<ProfileSkill>
{
    /// <summary>
    /// How much the skill counts when a job is scored. A short scale on purpose: the difference
    /// between "I have used it" and "this is what I do" is worth expressing, and the difference
    /// between 63 and 67 is not — it would only invite fiddling with numbers to chase a ranking.
    /// </summary>
    public const int MinWeight = 1;

    /// <inheritdoc cref="MinWeight"/>
    public const int MaxWeight = 5;

    /// <summary>
    /// Long enough for a whole career and short enough to catch a typed year (<c>2019</c>) instead
    /// of a count of years.
    /// </summary>
    public const int MaxYears = 60;

    /// <summary>
    /// The display name is at most what the key allows, because it is the same text the person
    /// typed — bounded before it ever reaches here.
    /// </summary>
    public const int DisplayNameMaxLength = SkillKey.MaxLength;

    private ProfileSkill()
    {
        // EF Core materialises this through the parameterless constructor. Nothing else should:
        // it bypasses the normalisation in Create.
        Key = null!;
        DisplayName = null!;
    }

    private ProfileSkill(SkillKey key, string displayName, int weight, int? years)
    {
        Key = key;
        DisplayName = displayName;
        Weight = weight;
        Years = years;
    }

    /// <summary>The canonical skill. What scoring compares.</summary>
    public SkillKey Key { get; private set; }

    /// <summary>
    /// What a screen shows: the curated spelling when the vocabulary knows the skill, and otherwise
    /// the text as it was typed.
    /// </summary>
    public string DisplayName { get; private set; }

    public int Weight { get; private set; }

    /// <summary>Years of experience, when stated. Optional: a weight alone is a usable profile.</summary>
    public int? Years { get; private set; }

    /// <summary>
    /// Reads a claimed skill as a person entered it.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When the name is unusable. See <see cref="SkillKey.From"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// When the weight is outside <see cref="MinWeight"/>..<see cref="MaxWeight"/>, or the years are
    /// negative or over <see cref="MaxYears"/>.
    /// </exception>
    public static ProfileSkill Create(string name, int weight, int? years = null)
    {
        var key = SkillKey.From(name);

        if (weight is < MinWeight or > MaxWeight)
        {
            throw new ArgumentOutOfRangeException(
                nameof(weight),
                weight,
                $"A skill's weight must be between {MinWeight} and {MaxWeight}.");
        }

        if (years is < 0 or > MaxYears)
        {
            throw new ArgumentOutOfRangeException(
                nameof(years),
                years,
                $"Years of experience must be between 0 and {MaxYears}.");
        }

        return new ProfileSkill(
            key,
            SkillVocabulary.DisplayFor(key) ?? name.Trim(),
            weight,
            years);
    }

    public bool Equals(ProfileSkill? other) =>
        other is not null
        && Key == other.Key
        && string.Equals(DisplayName, other.DisplayName, StringComparison.Ordinal)
        && Weight == other.Weight
        && Years == other.Years;

    public override bool Equals(object? obj) => Equals(obj as ProfileSkill);

    public override int GetHashCode() =>
        HashCode.Combine(Key, StringComparer.Ordinal.GetHashCode(DisplayName), Weight, Years);

    public override string ToString() => $"{DisplayName} ({Weight})";
}
