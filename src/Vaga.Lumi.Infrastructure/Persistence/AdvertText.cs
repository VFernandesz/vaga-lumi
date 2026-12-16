using Vaga.Lumi.Application.Tailoring;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The advert as a prompt carries it. Shared by the worker's backlog and the manual mode's prompt,
/// which must produce the same text for the same job or their fingerprints would never match.
/// </summary>
internal static class AdvertText
{
    /// <summary>
    /// The advert as plain text for a prompt: markup is noise to a model and tokens on a bill. Cut
    /// here rather than in the prompt so that an advert of 200,000 characters is not carried around
    /// in full to have most of it thrown away.
    /// </summary>
    public static string? From(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return null;
        }

        var text = Markdig.Markdown.ToPlainText(markdown).Trim();

        return text.Length > TailoringPrompt.AdvertMaxLength ? text[..TailoringPrompt.AdvertMaxLength] : text;
    }
}
