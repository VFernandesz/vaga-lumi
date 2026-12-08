using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.UnitTests.Profiles;

/// <summary>
/// One claimed skill: normalised on the way in, and compared by value afterwards.
/// </summary>
public sealed class ProfileSkillTests
{
    [Fact]
    public void Create_Normalises_TheKeyAndNamesTheSkill()
    {
        var skill = ProfileSkill.Create("  postgres ", weight: 4, years: 6);

        Assert.Equal(SkillKey.From("PostgreSQL"), skill.Key);
        Assert.Equal("PostgreSQL", skill.DisplayName);
        Assert.Equal(4, skill.Weight);
        Assert.Equal(6, skill.Years);
    }

    /// <summary>
    /// An unknown skill keeps the spelling it was given. Showing it back folded would make the
    /// normalisation visible to the person as a bug: they typed Gleam and the screen says gleam.
    /// </summary>
    [Fact]
    public void Create_Shows_AnUnknownSkillAsItWasTyped()
    {
        var skill = ProfileSkill.Create(" Gleam ", weight: 1);

        Assert.Equal("gleam", skill.Key.Value);
        Assert.Equal("Gleam", skill.DisplayName);
        Assert.Null(skill.Years);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void Create_Refuses_AWeightOutsideTheScale(int weight)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProfileSkill.Create("C#", weight));
    }

    /// <summary>
    /// The upper bound catches a year typed where a count of years belongs: 2019 is not sixty years
    /// of experience, and storing it would quietly outrank everything else.
    /// </summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(61)]
    [InlineData(2019)]
    public void Create_Refuses_ImpossibleYears(int years)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProfileSkill.Create("C#", 3, years));
    }

    [Fact]
    public void Create_Refuses_ABlankName()
    {
        Assert.Throws<ArgumentException>(() => ProfileSkill.Create("  ", 3));
    }

    [Fact]
    public void Skills_Compare_ByValue()
    {
        var skill = ProfileSkill.Create("C#", 3, 5);

        Assert.Equal(skill, ProfileSkill.Create("c sharp", 3, 5));
        Assert.Equal(skill.GetHashCode(), ProfileSkill.Create("c sharp", 3, 5).GetHashCode());
        Assert.NotEqual(skill, ProfileSkill.Create("C#", 4, 5));
        Assert.NotEqual(skill, ProfileSkill.Create("C#", 3));
    }
}
