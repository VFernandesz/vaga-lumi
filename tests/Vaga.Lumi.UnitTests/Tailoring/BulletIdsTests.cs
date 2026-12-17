using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// The ids a prompt uses for lines: positions, across every job, in the order they are printed.
/// </summary>
public sealed class BulletIdsTests
{
    private static readonly YearMonth March = YearMonth.Of(2024, 3);

    [Fact]
    public void Enumerate_NumbersAcrossJobs_InOrder()
    {
        var resume = Resume(
            Job("Acme", Line("a1"), Line("a2")),
            Job("Beta", Line("b1"), Line("b2")));

        var sent = BulletIds.Enumerate(resume);

        Assert.Equal(["b1", "b2", "b3", "b4"], sent.Select(line => line.Id));
        Assert.Equal("b1", sent[2].Bullet.Text);
    }

    [Fact]
    public void Enumerate_StopsAt40()
    {
        var jobs = Enumerable.Range(1, 5)
            .Select(job => Job(
                $"Empresa {job}",
                [.. Enumerable.Range(1, ResumeExperience.MaxBullets).Select(line => Line($"linha {job}.{line}"))]))
            .ToArray();

        var sent = BulletIds.Enumerate(Resume(jobs));

        Assert.Equal(BulletIds.MaxSent, sent.Count);
        Assert.Equal(40, BulletIds.MaxSent);
        Assert.Equal("b40", sent[^1].Id);
    }

    [Fact]
    public void Replace_ChangesOnlyText()
    {
        var resume = Resume(
            Job("Acme", Line("primeira", "C#"), Line("segunda", "PostgreSQL")),
            Job("Beta", Line("terceira")));

        var replaced = BulletIds.Replace(resume, new Dictionary<string, string> { ["b2"] = "nova segunda" });

        Assert.Equal("nova segunda", replaced.Experience[0].Bullets[1].Text);
        Assert.Equal(resume.Experience[0].Bullets[1].Skills, replaced.Experience[0].Bullets[1].Skills);
        Assert.Equal(resume.Experience[0].Bullets[0], replaced.Experience[0].Bullets[0]);
        Assert.Equal(resume.Experience[1], replaced.Experience[1]);
        Assert.Equal(resume.Experience[0].Company, replaced.Experience[0].Company);
        Assert.Equal(resume.Experience[0].Start, replaced.Experience[0].Start);
        Assert.Equal(resume.Summary, replaced.Summary);
        Assert.Equal(resume.Header, replaced.Header);
        Assert.Equal(resume.Education, replaced.Education);
        Assert.Equal(resume.Skills, replaced.Skills);
    }

    [Fact]
    public void Enumerate_WithATag_SuffixesEveryId()
    {
        var sent = BulletIds.Enumerate(Resume(Job("Acme", Line("a1"), Line("a2"))), "3fa2");

        Assert.Equal(["b1-3fa2", "b2-3fa2"], sent.Select(line => line.Id));
    }

    [Fact]
    public void Replace_WithATag_TakesOnlyTheTaggedIds()
    {
        var resume = Resume(Job("Acme", Line("primeira"), Line("segunda")));

        var replaced = BulletIds.Replace(
            resume,
            new Dictionary<string, string> { ["b1"] = "sem marca", ["b2-3fa2"] = "nova segunda" },
            "3fa2");

        Assert.Equal("primeira", replaced.Experience[0].Bullets[0].Text);
        Assert.Equal("nova segunda", replaced.Experience[0].Bullets[1].Text);
    }

    [Fact]
    public void TagFor_IsFourLowercaseHexDigits_AndStable()
    {
        var resume = Resume(Job("Acme", Line("primeira"), Line("segunda")));

        var tag = BulletIds.TagFor(resume);

        Assert.Matches("^[0-9a-f]{4}$", tag);
        Assert.Equal(tag, BulletIds.TagFor(Resume(Job("Outra", Line("primeira"), Line("segunda")))));
    }

    [Fact]
    public void TagFor_Changes_WithTheTextOfTheLines() =>
        Assert.NotEqual(
            BulletIds.TagFor(Resume(Job("Acme", Line("primeira"), Line("segunda")))),
            BulletIds.TagFor(Resume(Job("Acme", Line("primeira"), Line("outra segunda")))));

    private static ResumeBullet Line(string text, params string[] skills) =>
        ResumeBullet.Create(text, skills);

    private static ResumeExperience Job(string company, params ResumeBullet[] bullets) =>
        ResumeExperience.Create(company, "Dev", March, end: null, bullets);

    private static ResumeDocument Resume(params ResumeExperience[] experience) =>
        ResumeDocument.Create(
            ResumeHeader.Create("Ana Souza", headline: "Backend"),
            "Backend em .NET",
            experience,
            [ResumeEducation.Create("UFRJ", "Ciência da Computação", YearMonth.Of(2014, 2), YearMonth.Of(2018, 12))],
            [ResumeSkill.Create("C#")]);
}
