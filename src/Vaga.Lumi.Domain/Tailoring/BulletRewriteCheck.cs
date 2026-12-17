using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Tailoring;

/// <summary>
/// What checking a model's answer came to.
/// </summary>
/// <param name="IsValid">
/// Whether the answer is about exactly the lines that were sent. When it is not, nothing in it is used.
/// </param>
/// <param name="TextById">The text to print for every line sent: the reworded one, or the original.</param>
/// <param name="Rewritten">Lines whose new wording passed and differs from the original.</param>
/// <param name="KeptOriginal">Lines printed in their own words, because the new wording failed or was the same.</param>
public sealed record RewriteCheckResult(
    bool IsValid,
    IReadOnlyDictionary<string, string> TextById,
    int Rewritten,
    int KeptOriginal);

/// <summary>
/// Checks a model's rewording of résumé lines without trusting the model.
/// </summary>
/// <remarks>
/// <para>
/// Two levels. The answer as a whole must name every line that was sent, once, and nothing else —
/// otherwise it is not an answer to this question, and none of it is used. Each line is then judged
/// on its own: a line that fails keeps the words the person wrote, and the others keep theirs.
/// </para>
/// <para>
/// A reworded line may not say more than the original. It may not carry a number the original does
/// not — in digits or in words — nor name a technology that is neither in the original's text nor
/// among its tags. A technology is any spelling of a skill the vocabulary knows, plus the job's own
/// skills — which are exactly what a model is tempted to add. A technology outside both lists is
/// not caught here; the prompt forbids it, and that is the only guard it has. A number word outside
/// the list below is not caught either.
/// </para>
/// </remarks>
public static partial class BulletRewriteCheck
{
    public static RewriteCheckResult Check(
        IReadOnlyList<SentBullet> sent,
        IReadOnlyList<RewriteLine> answered,
        IReadOnlyList<SkillKey> jobSkills)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(answered);
        ArgumentNullException.ThrowIfNull(jobSkills);

        var byId = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var line in answered)
        {
            if (line is null || !byId.TryAdd(line.Id, line.Text))
            {
                return Invalid;
            }
        }

        if (byId.Count != sent.Count || sent.Any(line => !byId.ContainsKey(line.Id)))
        {
            return Invalid;
        }

        var terms = Terms(jobSkills);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var rewritten = 0;

        foreach (var line in sent)
        {
            var original = line.Bullet.Text;
            var candidate = byId[line.Id]?.Trim() ?? string.Empty;

            if (candidate != original && Acceptable(candidate, line.Bullet, terms))
            {
                texts[line.Id] = candidate;
                rewritten++;
            }
            else
            {
                texts[line.Id] = original;
            }
        }

        return new RewriteCheckResult(true, texts, rewritten, sent.Count - rewritten);
    }

    private static RewriteCheckResult Invalid { get; } =
        new(false, new Dictionary<string, string>(), 0, 0);

    private static bool Acceptable(
        string candidate,
        ResumeBullet original,
        IReadOnlyList<(string Key, IReadOnlyList<string> Terms)> terms)
    {
        if (candidate.Length is 0 or > ResumeBullet.TextMaxLength
            || candidate.Contains('\n', StringComparison.Ordinal)
            || candidate.Contains('\r', StringComparison.Ordinal))
        {
            return false;
        }

        var originalNumbers = Numbers().Matches(original.Text).Select(match => match.Value).ToHashSet();

        if (Numbers().Matches(candidate).Any(match => !originalNumbers.Contains(match.Value)))
        {
            return false;
        }

        var foldedCandidate = SkillVocabulary.FoldText(candidate);
        var foldedOriginal = SkillVocabulary.FoldText(original.Text);
        var originalWords = Words().Matches(foldedOriginal).Select(match => match.Value).ToHashSet(StringComparer.Ordinal);

        if (Words().Matches(foldedCandidate).Any(match =>
                NumberWords.Contains(match.Value) && !originalWords.Contains(match.Value)))
        {
            return false;
        }
        var tags = original.Skills.Select(skill => skill.Value).ToHashSet(StringComparer.Ordinal);

        foreach (var (key, spellings) in terms)
        {
            if (!spellings.Any(term => Mentions(foldedCandidate, term)))
            {
                continue;
            }

            var backed = tags.Contains(key) || spellings.Any(term => Mentions(foldedOriginal, term));

            if (!backed)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether <paramref name="term"/> appears in <paramref name="text"/> as a word of its own.</summary>
    private static bool Mentions(string text, string term)
    {
        var start = 0;

        while ((start = text.IndexOf(term, start, StringComparison.Ordinal)) >= 0)
        {
            var end = start + term.Length;
            var before = start == 0 || !char.IsLetterOrDigit(text[start - 1]);
            var after = end == text.Length || !char.IsLetterOrDigit(text[end]);

            if (before && after)
            {
                return true;
            }

            start++;
        }

        return false;
    }

    private static List<(string Key, IReadOnlyList<string> Terms)> Terms(IReadOnlyList<SkillKey> jobSkills)
    {
        var terms = SkillVocabulary.Spellings.ToList();
        var known = terms.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);

        terms.AddRange(jobSkills
            .Where(skill => !known.Contains(skill.Value))
            .Select<SkillKey, (string, IReadOnlyList<string>)>(skill => (skill.Value, [SkillVocabulary.FoldText(skill.Value)])));

        return terms;
    }

    /// <summary>
    /// Quantities written out, in Portuguese and English, folded the way the text is. <c>um</c>,
    /// <c>uma</c> and <c>one</c> are left out: they are articles far more often than claims, and
    /// refusing them would turn down most rewordings for nothing.
    /// </summary>
    private static readonly FrozenSet<string> NumberWords = new[]
    {
        "dois", "duas", "tres", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez",
        "onze", "doze", "treze", "catorze", "quatorze", "quinze", "dezesseis", "dezessete",
        "dezoito", "dezenove", "vinte", "trinta", "quarenta", "cinquenta", "sessenta",
        "setenta", "oitenta", "noventa", "cem", "cento", "centena", "centenas", "duzentos",
        "trezentos", "quinhentos", "mil", "milhar", "milhares", "milhao", "milhoes",
        "bilhao", "bilhoes", "dezena", "dezenas", "duzia", "duzias", "dobro", "dobrou",
        "dobrando", "dobrar", "triplo", "triplicou", "triplicando", "metade",
        "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven",
        "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen",
        "nineteen", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty",
        "ninety", "hundred", "hundreds", "thousand", "thousands", "million", "millions",
        "billion", "billions", "dozen", "dozens", "twice", "double", "doubled", "doubling",
        "triple", "tripled", "half", "percent",
    }.ToFrozenSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\p{L}+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Words();

    [GeneratedRegex(@"\d+(?:[.,]\d+)?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Numbers();
}
