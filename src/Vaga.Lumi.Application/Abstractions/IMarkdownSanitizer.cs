namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Turns the Markdown of an advert, written by somebody outside this system, into Markdown that is
/// safe to hand to a renderer.
/// </summary>
/// <remarks>
/// <para>
/// A port rather than a static helper because the implementation needs a Markdown parser, which
/// belongs in Infrastructure: this layer describes what the application needs, not what parses it.
/// </para>
/// <para>
/// Markdown in and Markdown out, never HTML. The front-end renders with <c>react-markdown</c> and
/// never <c>dangerouslySetInnerHTML</c>, so handing it HTML would force exactly the API the project
/// forbids. See <c>docs/adr/0013</c>.
/// </para>
/// </remarks>
public interface IMarkdownSanitizer
{
    /// <summary>
    /// Sanitises one advert.
    /// </summary>
    /// <param name="markdown">The provider's Markdown, as it was stored.</param>
    /// <returns>
    /// Markdown containing no raw HTML and no link this application would refuse to follow, or
    /// <c>null</c> when there was nothing to show — the input was empty, everything in it was
    /// removed, or it could not be parsed at all. Never throws over its input: an advert nobody can
    /// read must not be able to fail a sync round or a request.
    /// </returns>
    public string? Sanitize(string? markdown);
}
