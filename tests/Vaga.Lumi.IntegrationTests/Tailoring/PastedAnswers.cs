using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vaga.Lumi.IntegrationTests.Tailoring;

/// <summary>The answer a person's assistant would give to a manual prompt, for tests.</summary>
internal static partial class PastedAnswers
{
    /// <summary>The first line reworded, as the tests expect it to read.</summary>
    public const string FirstLine = "Migrei o monólito para PostgreSQL";

    /// <summary>
    /// An answer naming every line of <paramref name="promptText"/> by the id the prompt gave it:
    /// the first reworded to <see cref="FirstLine"/>, the others left as the prompt's own text is
    /// not needed — a line answered with text the check refuses keeps its original words.
    /// </summary>
    public static string For(string promptText)
    {
        ArgumentNullException.ThrowIfNull(promptText);

        var ids = Ids().Matches(promptText).Select(match => match.Groups[1].Value).Distinct().ToList();

        return JsonSerializer.Serialize(new
        {
            bullets = ids.Select((id, index) => new { id, text = index == 0 ? FirstLine : string.Empty }),
        });
    }

    [GeneratedRegex("\"(b\\d+-[0-9a-f]{4})\"", RegexOptions.CultureInvariant)]
    private static partial Regex Ids();
}
