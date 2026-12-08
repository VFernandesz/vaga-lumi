using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.UnitTests.Skills;

/// <summary>
/// The fold: what makes two spellings of one skill the same key without any table involved.
/// </summary>
public sealed class SkillKeyTests
{
    [Theory]
    [InlineData("PostgreSQL", "postgresql")]
    [InlineData("  PostgreSQL  ", "postgresql")]
    [InlineData("Ruby   on   Rails", "rails")]
    [InlineData("SÊNIOR", "senior")]
    [InlineData("Programação", "programacao")]
    public void From_Folds_CaseAccentsAndWhitespace(string name, string expected)
    {
        Assert.Equal(expected, SkillKey.From(name).Value);
    }

    /// <summary>
    /// The reason the fold leaves punctuation alone. Stripping it is the obvious next step, and it
    /// turns three different skills into one.
    /// </summary>
    [Fact]
    public void From_Keeps_ThePunctuationThatDistinguishesALanguage()
    {
        var c = SkillKey.From("C");
        var sharp = SkillKey.From("C#");
        var plus = SkillKey.From("C++");

        Assert.Equal("c", c.Value);
        Assert.Equal("csharp", sharp.Value);
        Assert.Equal("c++", plus.Value);
        Assert.Equal(3, new HashSet<SkillKey> { c, sharp, plus }.Count);
    }

    /// <summary>
    /// A skill the vocabulary has never heard of still works. It gains no synonyms, which is the
    /// honest answer, but it matches itself across case and accents.
    /// </summary>
    [Fact]
    public void From_Keeps_AnUnknownSkillAsItsFoldedSelf()
    {
        Assert.Equal("gleam", SkillKey.From("Gleam").Value);
        Assert.Equal(SkillKey.From("gleam"), SkillKey.From("  GLEAM "));
    }

    /// <summary>
    /// Equality is by value, because the key is the thing that gets compared against a job's
    /// skills. Two instances of the same skill being different objects would make every comparison
    /// a reference comparison that happens to be false.
    /// </summary>
    [Fact]
    public void Keys_Compare_ByValue()
    {
        Assert.Equal(SkillKey.From(".NET Core"), SkillKey.From("dotnet"));
        Assert.NotEqual(SkillKey.From("Java"), SkillKey.From("JavaScript"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void From_Refuses_ABlankName(string name)
    {
        Assert.Throws<ArgumentException>(() => SkillKey.From(name));
    }

    [Fact]
    public void From_Refuses_ANullName()
    {
        Assert.Throws<ArgumentNullException>(() => SkillKey.From(null!));
    }

    /// <summary>
    /// A name made only of combining marks folds away to nothing. Without this check it would
    /// become the empty key, which every other empty-ish entry would then collide with.
    /// </summary>
    [Fact]
    public void From_Refuses_ANameThatFoldsAwayToNothing()
    {
        Assert.Throws<ArgumentException>(() => SkillKey.From("\u0301\u0303"));
    }

    [Fact]
    public void From_Refuses_ANameOverTheLimit()
    {
        Assert.Throws<ArgumentException>(() => SkillKey.From(new string('x', SkillKey.MaxLength + 1)));
    }

    /// <summary>
    /// The non-throwing route, for input that is somebody else's to judge. A validator needs a 400
    /// naming the field, which it cannot build by catching an exception.
    /// </summary>
    [Fact]
    public void TryFrom_Reads_AUsableNameAndRefusesTheRest()
    {
        Assert.True(SkillKey.TryFrom("  Postgres ", out var key));
        Assert.Equal("postgresql", key.Value);

        Assert.False(SkillKey.TryFrom(null, out var none));
        Assert.Null(none);
        Assert.False(SkillKey.TryFrom("   ", out _));
        Assert.False(SkillKey.TryFrom("́̃", out _));
        Assert.False(SkillKey.TryFrom(new string('x', SkillKey.MaxLength + 1), out _));
    }

    /// <summary>
    /// The persistence route. It trusts the value, and that is the point: a key written last month
    /// must read back as what the database says, not as what today's synonym table would make of it.
    /// </summary>
    [Fact]
    public void FromCanonical_Trusts_TheStoredValue()
    {
        Assert.Equal("postgres", SkillKey.FromCanonical("postgres").Value);
        Assert.Equal("postgresql", SkillKey.From("postgres").Value);
    }

    [Fact]
    public void FromCanonical_Refuses_ABlankOrOverlongValue()
    {
        Assert.Throws<ArgumentException>(() => SkillKey.FromCanonical(" "));
        Assert.Throws<ArgumentException>(
            () => SkillKey.FromCanonical(new string('x', SkillKey.MaxLength + 1)));
    }
}
