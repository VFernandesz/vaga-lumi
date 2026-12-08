using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.UnitTests.Skills;

/// <summary>
/// The curated table: the merges it claims, the ones it refuses to claim, and the invariants that
/// keep it from quietly contradicting itself.
/// </summary>
public sealed class SkillVocabularyTests
{
    [Theory]
    [InlineData(".NET", "dotnet")]
    [InlineData(".NET Core", "dotnet")]
    [InlineData(".net framework", "dotnet")]
    [InlineData("netcore", "dotnet")]
    [InlineData("C#", "csharp")]
    [InlineData("c sharp", "csharp")]
    [InlineData("ASP.NET Core", "aspnet")]
    [InlineData("EF Core", "ef-core")]
    [InlineData("Entity Framework", "ef-core")]
    [InlineData("Postgres", "postgresql")]
    [InlineData("postgre", "postgresql")]
    [InlineData("psql", "postgresql")]
    [InlineData("Node", "nodejs")]
    [InlineData("node.js", "nodejs")]
    [InlineData("Golang", "go")]
    [InlineData("K8s", "kubernetes")]
    [InlineData("MS SQL Server", "sql-server")]
    [InlineData("Amazon Web Services", "aws")]
    [InlineData("TS", "typescript")]
    public void Synonyms_Resolve_ToOneKey(string spelling, string expected)
    {
        Assert.Equal(expected, SkillKey.From(spelling).Value);
    }

    /// <summary>
    /// The merges the table must never make. Each of these pairs looks alike to a fuzzy match and
    /// means something different to a person reading a job advert.
    /// </summary>
    [Theory]
    [InlineData("Java", "JavaScript")]
    [InlineData("C", "C#")]
    [InlineData("C#", "C++")]
    [InlineData("Angular", "AngularJS")]
    [InlineData("Ruby", "Ruby on Rails")]
    [InlineData("SQL", "SQL Server")]
    [InlineData("MySQL", "PostgreSQL")]
    public void DifferentSkills_Stay_Different(string one, string other)
    {
        Assert.NotEqual(SkillKey.From(one), SkillKey.From(other));
    }

    [Fact]
    public void DisplayFor_Gives_TheCuratedSpelling()
    {
        Assert.Equal(".NET", SkillVocabulary.DisplayFor(SkillKey.From("dotnet")));
        Assert.Equal("PostgreSQL", SkillVocabulary.DisplayFor(SkillKey.From("POSTGRES")));
        Assert.Equal("Node.js", SkillVocabulary.DisplayFor(SkillKey.From("node")));
    }

    /// <summary>
    /// Null, not the key's own value, so a caller can fall back to what the person typed.
    /// </summary>
    [Fact]
    public void DisplayFor_Gives_NothingForAnUnknownSkill()
    {
        Assert.Null(SkillVocabulary.DisplayFor(SkillKey.From("Gleam")));
    }

    /// <summary>
    /// Canonicalising a canonical key must be a no-op, or a stored key would resolve to something
    /// else the next time it was read through <see cref="SkillKey.From"/> — and the fold is run on
    /// the table's own keys, so a key written with a capital or a stray space would do exactly that.
    /// </summary>
    [Fact]
    public void EveryKnownKey_IsAlreadyCanonical()
    {
        Assert.NotEmpty(SkillVocabulary.Known);

        foreach (var known in SkillVocabulary.Known)
        {
            Assert.Equal(known.Key, SkillKey.From(known.Key.Value));
            Assert.Equal(known.Key.Value, known.Key.Value.Trim().ToLowerInvariant());
        }
    }

    /// <summary>
    /// Every entry has a display name, and no two entries claim the same key. A duplicated alias is
    /// caught by the lookup the vocabulary builds, which throws on the first use of the type — so
    /// touching <see cref="SkillVocabulary.Known"/> at all is part of what this asserts.
    /// </summary>
    [Fact]
    public void TheTable_Has_NoDuplicatesAndNoMissingNames()
    {
        var keys = new HashSet<SkillKey>();

        foreach (var known in SkillVocabulary.Known)
        {
            Assert.True(keys.Add(known.Key), $"{known.Key} appears twice in the table.");
            Assert.False(string.IsNullOrWhiteSpace(known.DisplayName));
            Assert.Equal(known.DisplayName, SkillVocabulary.DisplayFor(known.Key));
        }
    }

    [Fact]
    public void DisplayFor_Refuses_ANullKey()
    {
        Assert.Throws<ArgumentNullException>(() => SkillVocabulary.DisplayFor(null!));
    }
}
