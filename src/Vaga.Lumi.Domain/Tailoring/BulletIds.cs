using System.Globalization;
using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Domain.Tailoring;

/// <summary>A line handed to a model, under the id the answer must use for it.</summary>
public sealed record SentBullet(string Id, ResumeBullet Bullet);

/// <summary>A line as a model answered it.</summary>
public sealed record RewriteLine(string Id, string Text);

/// <summary>
/// Names the lines of a résumé for a prompt, and puts reworded lines back where they came from.
/// </summary>
/// <remarks>
/// The ids are positions — <c>b1</c>, <c>b2</c>, … across every job in the order they are printed —
/// not database ids: the prompt needs a handle, not an identity, and a position says nothing about
/// the person to whoever reads the prompt. Only the text of a line is ever put back. The company,
/// the role, the dates and the line's skill tags are copied from the document, so an answer has no
/// way to change them.
/// </remarks>
public static class BulletIds
{
    /// <summary>
    /// The most lines one prompt carries. A job that lists no skills keeps every line, and a full
    /// résumé holds 300; past this many, the rest keep their own words.
    /// </summary>
    public const int MaxSent = 40;

    /// <summary>The document's lines in printed order, at most <see cref="MaxSent"/>, with their ids.</summary>
    public static IReadOnlyList<SentBullet> Enumerate(ResumeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return [.. document.Experience
            .SelectMany(job => job.Bullets)
            .Take(MaxSent)
            .Select((bullet, index) => new SentBullet(IdAt(index), bullet))];
    }

    /// <summary>
    /// A copy of <paramref name="document"/> with the text of the lines named in
    /// <paramref name="textById"/> replaced, and everything else as it was.
    /// </summary>
    public static ResumeDocument Replace(ResumeDocument document, IReadOnlyDictionary<string, string> textById)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(textById);

        var index = 0;

        var experience = document.Experience
            .Select(job => ResumeExperience.Create(
                job.Company,
                job.Role,
                job.Start,
                job.End,
                [.. job.Bullets.Select(bullet =>
                    textById.TryGetValue(IdAt(index++), out var text)
                        ? ResumeBullet.Create(text, [.. bullet.Skills.Select(skill => skill.Value)])
                        : bullet)]))
            .ToList();

        return ResumeDocument.Create(
            document.Header,
            document.Summary,
            experience,
            document.Education,
            document.Skills);
    }

    private static string IdAt(int index) =>
        string.Create(CultureInfo.InvariantCulture, $"b{index + 1}");
}
