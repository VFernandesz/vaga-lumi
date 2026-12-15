using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// The rules mode: which lines a tailored résumé keeps, in what order, and what it never does.
/// </summary>
public sealed class ResumeTailorTests
{
    private static readonly YearMonth March = YearMonth.Of(2024, 3);

    private static readonly SkillKey CSharp = SkillKey.From("C#");
    private static readonly SkillKey Postgres = SkillKey.From("PostgreSQL");
    private static readonly SkillKey Go = SkillKey.From("Go");

    /// <summary>
    /// The core of it: lines about what the job asks for lead, lines tied to no skill follow, and
    /// lines about only what the job does not ask for are left out.
    /// </summary>
    [Fact]
    public void Matching_Lines_Lead_Untagged_Follow_AndTheRest_AreLeftOut()
    {
        var resume = Resume(Job(
            "Acme",
            Line("Escrevi o serviço em Go", "Go"),
            Line("Liderei a migração"),
            Line("Migrei o banco para PostgreSQL", "PostgreSQL"),
            Line("Subi a API em C#", "C#", "Go")));

        var tailored = ResumeTailor.ByRules(resume, [CSharp, Postgres]);

        Assert.Equal(
            ["Migrei o banco para PostgreSQL", "Subi a API em C#", "Liderei a migração"],
            tailored.Document.Experience[0].Bullets.Select(bullet => bullet.Text));
        Assert.Equal(3, tailored.Kept);
        Assert.Equal(1, tailored.Dropped);
    }

    /// <summary>
    /// The matching lines keep the order they were written in among themselves. The rule moves
    /// them to the front; it does not rank them.
    /// </summary>
    [Fact]
    public void Matching_Lines_Keep_TheirOwnOrder()
    {
        var resume = Resume(Job(
            "Acme",
            Line("primeira", "C#"),
            Line("segunda", "PostgreSQL"),
            Line("terceira", "C#")));

        var tailored = ResumeTailor.ByRules(resume, [Postgres, CSharp]);

        Assert.Equal(
            ["primeira", "segunda", "terceira"],
            tailored.Document.Experience[0].Bullets.Select(bullet => bullet.Text));
    }

    /// <summary>
    /// No job disappears, even one whose every line was left out, and the jobs keep the order they
    /// were given. A gap in the timeline reads worse than an irrelevant role.
    /// </summary>
    [Fact]
    public void Every_Job_Stays_InItsOrder_EvenWithNoLinesLeft()
    {
        var resume = Resume(
            Job("Antiga", Line("Só Go aqui", "Go")),
            Job("Atual", Line("C# aqui", "C#")));

        var tailored = ResumeTailor.ByRules(resume, [CSharp]);

        Assert.Equal(["Antiga", "Atual"], tailored.Document.Experience.Select(job => job.Company));
        Assert.Empty(tailored.Document.Experience[0].Bullets);
        Assert.Single(tailored.Document.Experience[1].Bullets);
    }

    /// <summary>
    /// Every printed skill is kept, with the ones the job asks for moved to the front — in the
    /// order the résumé had them, not the job's.
    /// </summary>
    [Fact]
    public void The_SkillsTheJobAsksFor_Lead_AndNoneAreDropped()
    {
        var resume = Resume(skills: ["Go", "PostgreSQL", "Docker", "C#"]);

        var tailored = ResumeTailor.ByRules(resume, [CSharp, Postgres]);

        Assert.Equal(
            ["PostgreSQL", "C#", "Go", "Docker"],
            tailored.Document.Skills.Select(skill => skill.DisplayName));
    }

    /// <summary>
    /// With nothing to match, "leave out what does not match" would leave out every tagged line —
    /// the opposite of tailoring. A job that lists no skills gets the résumé back as it is.
    /// </summary>
    [Fact]
    public void A_JobWithNoSkills_Gets_TheResumeUnchanged()
    {
        var resume = Resume(
            Job("Acme", Line("Subi a API em C#", "C#"), Line("Liderei a migração")),
            skills: ["Go", "C#"]);

        var tailored = ResumeTailor.ByRules(resume, []);

        Assert.Equal(resume, tailored.Document);
        Assert.Empty(tailored.Matched);
        Assert.Equal(2, tailored.Kept);
        Assert.Equal(0, tailored.Dropped);
    }

    /// <summary>
    /// What the screen shows as "matched": the job's skills the résumé gives evidence of, in a line
    /// or in the skills section, in the order the job lists them, once each.
    /// </summary>
    [Fact]
    public void Matched_Is_TheJobsSkillsTheResumeShows_InTheJobsOrder()
    {
        var resume = Resume(
            Job("Acme", Line("Subi a API em C#", "C#")),
            skills: ["PostgreSQL"]);

        var tailored = ResumeTailor.ByRules(resume, [Postgres, Go, CSharp, Postgres]);

        Assert.Equal([Postgres, CSharp], tailored.Matched);
    }

    /// <summary>
    /// The header, the summary and the education are not the rule's to touch.
    /// </summary>
    [Fact]
    public void Everything_ButLinesAndSkills_IsLeftAlone()
    {
        var resume = Resume(Job("Acme", Line("Só Go aqui", "Go")));

        var tailored = ResumeTailor.ByRules(resume, [CSharp]);

        Assert.Equal(resume.Header, tailored.Document.Header);
        Assert.Equal(resume.Summary, tailored.Document.Summary);
        Assert.Equal(resume.Education, tailored.Document.Education);
    }

    /// <summary>
    /// "Sem inventar experiência", as a property: every line in the output is one somebody typed,
    /// word for word, with the tags it had.
    /// </summary>
    [Fact]
    public void It_Never_Writes_ALine()
    {
        var resume = Resume(
            Job("Acme", Line("Subi a API em C#", "C#", "Go"), Line("Liderei a migração")),
            Job("Globex", Line("Migrei o banco para PostgreSQL", "PostgreSQL"), Line("Go", "Go")));

        var tailored = ResumeTailor.ByRules(resume, [CSharp, Postgres]);

        var written = resume.Experience.SelectMany(job => job.Bullets).ToList();

        Assert.All(
            tailored.Document.Experience.SelectMany(job => job.Bullets),
            bullet => Assert.Contains(bullet, written));
    }

    /// <summary>
    /// The same résumé and the same job give the same document, which is what makes a rules-mode
    /// PDF reproducible from its row.
    /// </summary>
    [Fact]
    public void The_Same_Input_Gives_TheSameDocument()
    {
        var resume = Resume(
            Job("Acme", Line("Subi a API em C#", "C#"), Line("Liderei a migração")),
            skills: ["Go", "C#"]);

        Assert.Equal(
            ResumeTailor.ByRules(resume, [CSharp]).Document,
            ResumeTailor.ByRules(resume, [CSharp]).Document);
    }

    private static ResumeBullet Line(string text, params string[] skills) =>
        ResumeBullet.Create(text, skills);

    private static ResumeExperience Job(string company, params ResumeBullet[] bullets) =>
        ResumeExperience.Create(company, "Dev", March, end: null, bullets);

    private static ResumeDocument Resume(params ResumeExperience[] experience) =>
        Resume(experience, []);

    private static ResumeDocument Resume(ResumeExperience experience, string[] skills) =>
        Resume([experience], skills);

    private static ResumeDocument Resume(string[] skills) => Resume([], skills);

    private static ResumeDocument Resume(ResumeExperience[] experience, string[] skills) =>
        ResumeDocument.Create(
            ResumeHeader.Create("Ana Souza", headline: "Backend"),
            "Backend em .NET",
            experience,
            [ResumeEducation.Create("UFRJ", "Ciência da Computação", YearMonth.Of(2014, 2), YearMonth.Of(2018, 12))],
            [.. skills.Select(ResumeSkill.Create)]);
}
