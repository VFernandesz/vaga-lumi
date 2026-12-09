using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.UnitTests.Resumes;

/// <summary>
/// The document and the pieces it is made of: what each one refuses, and what makes two of them
/// equal.
/// </summary>
/// <remarks>
/// Equality is the half worth the most attention. It is the whole of how the store decides whether
/// a save is a new version or a no-op, so a piece that compared by reference would quietly fill
/// somebody's history with identical rows — and, in the next change, generate a PDF for each.
/// </remarks>
public sealed class ResumeDocumentTests
{
    private static readonly YearMonth March = YearMonth.Of(2024, 3);
    private static readonly YearMonth June = YearMonth.Of(2024, 6);

    [Fact]
    public void A_Header_Needs_ANameAndNothingElse()
    {
        var header = ResumeHeader.Create("Ana Souza");

        Assert.Equal("Ana Souza", header.FullName);
        Assert.Null(header.Headline);
        Assert.Null(header.Location);
        Assert.Null(header.Email);
        Assert.Null(header.Phone);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_HeaderWithoutAName_IsRefused(string? name) =>
        Assert.ThrowsAny<ArgumentException>(() => ResumeHeader.Create(name!));

    /// <summary>
    /// Blank optional fields fold to null, so "not stated" has one representation. Two of them
    /// would show up as a résumé that differs from itself, and the PDF would print an empty line
    /// where a phone number goes.
    /// </summary>
    [Fact]
    public void A_BlankOptionalField_Becomes_NotStated()
    {
        var header = ResumeHeader.Create("Ana", headline: "   ", location: "", phone: "\t");

        Assert.Null(header.Headline);
        Assert.Null(header.Location);
        Assert.Null(header.Phone);
        Assert.Equal(ResumeHeader.Create("Ana"), header);
    }

    [Fact]
    public void Every_TextField_IsTrimmed()
    {
        var header = ResumeHeader.Create("  Ana Souza  ", headline: "  Dev  ");

        Assert.Equal("Ana Souza", header.FullName);
        Assert.Equal("Dev", header.Headline);
    }

    [Fact]
    public void A_FieldOverItsBound_IsRefused()
    {
        var tooLong = new string('a', ResumeHeader.FullNameMaxLength + 1);

        Assert.Throws<ArgumentException>(() => ResumeHeader.Create(tooLong));
        Assert.Throws<ArgumentException>(() =>
            ResumeHeader.Create("Ana", headline: new string('a', ResumeHeader.HeadlineMaxLength + 1)));
    }

    /// <summary>
    /// Not validated beyond its length, on purpose: this address is printed on a document rather
    /// than used to sign in or send anything, and a pattern that refused a valid-but-unusual
    /// address would refuse a true résumé to enforce nothing.
    /// </summary>
    [Fact]
    public void An_UnusualEmail_IsAccepted()
    {
        var header = ResumeHeader.Create("Ana", email: "ana+vagas@sub.example.co.uk");

        Assert.Equal("ana+vagas@sub.example.co.uk", header.Email);
    }

    [Fact]
    public void A_Bullet_Keeps_ItsTagsInOrder()
    {
        var bullet = ResumeBullet.Create("Migrei o monólito", ["C#", "PostgreSQL"]);

        Assert.Equal("Migrei o monólito", bullet.Text);
        Assert.Equal(["csharp", "postgresql"], bullet.Skills.Select(skill => skill.Value));
    }

    /// <summary>
    /// The canonical key, not the spelling. A bullet tagged <c>.NET Core</c> and a job asking for
    /// <c>dotnet</c> have to match, which is the whole reason the tag is a key.
    /// </summary>
    [Fact]
    public void A_Tag_IsCanonicalised()
    {
        var bullet = ResumeBullet.Create("Subi a API", [".NET Core"]);

        Assert.Equal("dotnet", Assert.Single(bullet.Skills).Value);
    }

    /// <summary>
    /// Dropped rather than refused, unlike a profile's duplicate skills: a repeated tag on one line
    /// carries no second piece of information to lose.
    /// </summary>
    [Fact]
    public void A_RepeatedTag_IsDropped()
    {
        var bullet = ResumeBullet.Create("Subi a API", [".NET", "dotnet", "C#"]);

        Assert.Equal(["dotnet", "csharp"], bullet.Skills.Select(skill => skill.Value));
    }

    /// <summary>
    /// An untagged bullet is not a broken one. It is a line always worth printing — "liderei a
    /// migração" — and the rules mode keeps those.
    /// </summary>
    [Fact]
    public void A_BulletWithNoTags_IsFine() =>
        Assert.Empty(ResumeBullet.Create("Liderei a migração").Skills);

    [Fact]
    public void A_BulletOverItsBounds_IsRefused()
    {
        Assert.Throws<ArgumentException>(() =>
            ResumeBullet.Create(new string('a', ResumeBullet.TextMaxLength + 1)));

        Assert.Throws<ArgumentException>(() => ResumeBullet.Create(
            "ok",
            [.. Enumerable.Range(0, ResumeBullet.MaxSkills + 1).Select(index => $"skill{index}")]));
    }

    [Fact]
    public void A_CurrentJob_Has_NoEnd()
    {
        var job = ResumeExperience.Create("Acme", "Dev", March);

        Assert.True(job.IsCurrent);
        Assert.Null(job.End);
    }

    [Fact]
    public void A_JobThatEndsBeforeItStarts_IsRefused() =>
        Assert.Throws<ArgumentException>(() =>
            ResumeExperience.Create("Acme", "Dev", June, March));

    /// <summary>
    /// A job that starts and ends in the same month is a real short contract, so the bound is
    /// "before", not "at or before".
    /// </summary>
    [Fact]
    public void A_JobThatStartsAndEndsInOneMonth_IsFine()
    {
        var job = ResumeExperience.Create("Acme", "Dev", March, March);

        Assert.Equal(March, job.End);
    }

    /// <summary>
    /// Two jobs at once is ordinary in this industry, and a rule against it would refuse a true
    /// résumé. Nothing checks for overlap.
    /// </summary>
    [Fact]
    public void Two_OverlappingJobs_AreAllowed()
    {
        var document = ResumeDocument.Create(
            ResumeHeader.Create("Ana"),
            experience:
            [
                ResumeExperience.Create("Acme", "Dev", March, June),
                ResumeExperience.Create("Globex", "Consultor", March, June),
            ]);

        Assert.Equal(2, document.Experience.Count);
    }

    [Fact]
    public void A_CourseThatEndsBeforeItStarts_IsRefused() =>
        Assert.Throws<ArgumentException>(() =>
            ResumeEducation.Create("UFRJ", "Ciência da Computação", June, March));

    /// <summary>
    /// Submitted order, not sorted by date. Most people want newest first and some want a relevant
    /// older role on top; sorting here would silently overrule that.
    /// </summary>
    [Fact]
    public void Experience_Keeps_TheOrderItWasGivenIn()
    {
        var document = ResumeDocument.Create(
            ResumeHeader.Create("Ana"),
            experience:
            [
                ResumeExperience.Create("Antigo", "Júnior", YearMonth.Of(2018, 1), March),
                ResumeExperience.Create("Atual", "Sênior", June),
            ]);

        Assert.Equal(["Antigo", "Atual"], document.Experience.Select(entry => entry.Company));
    }

    /// <summary>
    /// Refused rather than de-duplicated, because a printed list showing "Postgres" and
    /// "PostgreSQL" is a mistake somebody wants to be told about — silently dropping one would
    /// leave them wondering which of the two the screen ate.
    /// </summary>
    [Fact]
    public void Two_SpellingsOfOneSkill_AreRefused()
    {
        var error = Assert.Throws<ArgumentException>(() => ResumeDocument.Create(
            ResumeHeader.Create("Ana"),
            skills: [ResumeSkill.Create("PostgreSQL"), ResumeSkill.Create("postgres")]));

        Assert.Contains("postgresql", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_ListOverItsBound_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => ResumeDocument.Create(
            ResumeHeader.Create("Ana"),
            experience:
            [
                .. Enumerable
                    .Range(0, ResumeDocument.MaxExperience + 1)
                    .Select(index => ResumeExperience.Create($"Acme {index}", "Dev", March)),
            ]));

        Assert.Throws<ArgumentException>(() => ResumeDocument.Create(
            ResumeHeader.Create("Ana"),
            skills:
            [
                .. Enumerable
                    .Range(0, ResumeDocument.MaxSkills + 1)
                    .Select(index => ResumeSkill.Create($"skill{index}")),
            ]));
    }

    [Fact]
    public void A_SummaryOverItsBound_IsRefused() =>
        Assert.Throws<ArgumentException>(() => ResumeDocument.Create(
            ResumeHeader.Create("Ana"),
            summary: new string('a', ResumeDocument.SummaryMaxLength + 1)));

    /// <summary>
    /// The claim the store's idempotence rests on: two documents built from the same input are the
    /// same document, all the way down through the nested lists.
    /// </summary>
    [Fact]
    public void Two_IdenticalDocuments_AreEqual()
    {
        Assert.Equal(Sample(), Sample());
        Assert.Equal(Sample().GetHashCode(), Sample().GetHashCode());
    }

    /// <summary>
    /// Every field that can differ has to make the documents differ, or a real edit would be
    /// stored as a no-op and silently lost. A bullet's tag is the deepest of them, which is why it
    /// is in here.
    /// </summary>
    [Fact]
    public void A_DifferenceAnywhere_Makes_TwoDocuments()
    {
        Assert.NotEqual(Sample(), Sample(name: "Ana Souza Lima"));
        Assert.NotEqual(Sample(), Sample(summary: "Outro resumo"));
        Assert.NotEqual(Sample(), Sample(company: "Globex"));
        Assert.NotEqual(Sample(), Sample(bullet: "Outra linha"));
        Assert.NotEqual(Sample(), Sample(tag: "Go"));
        Assert.NotEqual(Sample(), Sample(course: "Engenharia"));
        Assert.NotEqual(Sample(), Sample(skill: "Go"));
        Assert.NotEqual(Sample(), Sample(end: June));
    }

    /// <summary>
    /// Order counts. Moving a job to the top is an edit somebody made on purpose, and a comparison
    /// that treated the lists as sets would store it as nothing.
    /// </summary>
    [Fact]
    public void Reordering_Experience_Makes_TwoDocuments()
    {
        var header = ResumeHeader.Create("Ana");
        var first = ResumeExperience.Create("Acme", "Dev", March);
        var second = ResumeExperience.Create("Globex", "Dev", June);

        Assert.NotEqual(
            ResumeDocument.Create(header, experience: [first, second]),
            ResumeDocument.Create(header, experience: [second, first]));
    }

    private static ResumeDocument Sample(
        string name = "Ana Souza",
        string? summary = "Backend em .NET",
        string company = "Acme",
        string bullet = "Migrei o monólito",
        string tag = "C#",
        string course = "Ciência da Computação",
        string skill = "PostgreSQL",
        YearMonth? end = null) =>
        ResumeDocument.Create(
            ResumeHeader.Create(name, headline: "Dev", location: "Rio de Janeiro"),
            summary,
            [
                ResumeExperience.Create(
                    company,
                    "Dev",
                    March,
                    end,
                    [ResumeBullet.Create(bullet, [tag])]),
            ],
            [ResumeEducation.Create("UFRJ", course, YearMonth.Of(2014, 2), YearMonth.Of(2018, 12))],
            [ResumeSkill.Create(skill)]);
}
