using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Tailoring;

/// <summary>
/// Tailors a résumé to a job by rules alone — no model, no network, the same answer every time.
/// </summary>
/// <remarks>
/// <para>
/// This is the plan's <c>Llm__Provider=None</c> mode, and it is the whole feature rather than a
/// fallback: the application has to produce a useful tailored résumé with no AI at all. It can,
/// because the base résumé's lines carry canonical skill tags — which is the reason those tags
/// exist.
/// </para>
/// <para>
/// It selects and orders. It never writes. Every line in the output is a line somebody typed, in
/// the words they typed it in, so the tailored résumé cannot claim anything the base one does not.
/// That is the plan's "sem inventar experiência", made true by construction rather than by review.
/// </para>
/// </remarks>
public static class ResumeTailor
{
    /// <summary>
    /// Reorders and trims a résumé for a job that asks for <paramref name="jobSkills"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Inside each job, the lines tagged with something the job asks for come first, then the
    /// untagged ones, and the lines tagged only with skills the job does not ask for are left out.
    /// An untagged line is kept because it is a line somebody chose not to tie to a skill — "led the
    /// migration" — and those are the ones worth printing everywhere.
    /// </para>
    /// <para>
    /// No job is ever removed, and the jobs keep the order somebody gave them. A gap in the
    /// timeline reads worse than an irrelevant role, and reordering a career is not a decision a
    /// rule should make.
    /// </para>
    /// <para>
    /// The printed skills are all kept, with the ones the job asks for moved to the front. Dropping
    /// the rest would be removing a claim the person made, for no gain a reader would notice.
    /// </para>
    /// <para>
    /// A job that lists no skills at all gets the résumé back unchanged. With nothing to match,
    /// "drop what does not match" would drop every tagged line, which is the opposite of tailoring.
    /// </para>
    /// </remarks>
    public static TailoredDocument ByRules(ResumeDocument resume, IReadOnlyList<SkillKey> jobSkills)
    {
        ArgumentNullException.ThrowIfNull(resume);
        ArgumentNullException.ThrowIfNull(jobSkills);

        var total = resume.Experience.Sum(job => job.Bullets.Count);

        if (jobSkills.Count == 0)
        {
            return new TailoredDocument(resume, [], Kept: total, Dropped: 0);
        }

        var wanted = jobSkills.ToHashSet();

        var experience = resume.Experience
            .Select(job => ResumeExperience.Create(
                job.Company,
                job.Role,
                job.Start,
                job.End,
                [
                    .. job.Bullets.Where(bullet => bullet.Skills.Any(wanted.Contains)),
                    .. job.Bullets.Where(bullet => bullet.Skills.Count == 0),
                ]))
            .ToList();

        var skills = resume.Skills
            .Where(skill => wanted.Contains(skill.Key))
            .Concat(resume.Skills.Where(skill => !wanted.Contains(skill.Key)))
            .ToList();

        var document = ResumeDocument.Create(
            resume.Header,
            resume.Summary,
            experience,
            resume.Education,
            skills);

        // In the job's own order, so the screen can say "matched C#, PostgreSQL" in the order the
        // advert asked for them rather than in whatever order the résumé happened to mention them.
        var evidenced = resume.Experience
            .SelectMany(job => job.Bullets)
            .SelectMany(bullet => bullet.Skills)
            .Concat(resume.Skills.Select(skill => skill.Key))
            .ToHashSet();

        var kept = experience.Sum(job => job.Bullets.Count);

        return new TailoredDocument(
            document,
            [.. jobSkills.Distinct().Where(evidenced.Contains)],
            Kept: kept,
            Dropped: total - kept);
    }
}

/// <summary>
/// A tailored résumé, and what the tailoring did to get there.
/// </summary>
/// <param name="Document">The résumé to print.</param>
/// <param name="Matched">
/// The job's skills that the résumé gives evidence of — in a tagged line or in the skills section —
/// in the order the job lists them.
/// </param>
/// <param name="Kept">How many lines made it in.</param>
/// <param name="Dropped">How many were left out for being about something the job does not ask for.</param>
public sealed record TailoredDocument(
    ResumeDocument Document,
    IReadOnlyList<SkillKey> Matched,
    int Kept,
    int Dropped);
