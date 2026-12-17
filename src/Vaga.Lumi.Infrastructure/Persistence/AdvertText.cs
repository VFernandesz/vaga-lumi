using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Infrastructure.Catalog;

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
    /// <remarks>
    /// Sanitised first, and read with the sanitiser's own pipeline, so the model is given what a
    /// reader is shown and nothing more: raw HTML — a comment no reader ever sees included — goes
    /// the same way for both.
    /// </remarks>
    public static string? From(string? markdown, IMarkdownSanitizer sanitizer)
    {
        ArgumentNullException.ThrowIfNull(sanitizer);

        var sanitized = sanitizer.Sanitize(markdown);

        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return null;
        }

        var text = Markdig.Markdown.ToPlainText(sanitized, MarkdownSanitizer.Pipeline).Trim();

        return text.Length > TailoringPrompt.AdvertMaxLength ? text[..TailoringPrompt.AdvertMaxLength] : text;
    }
}
