using Markdig;
using Markdig.Renderers.Normalize;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Infrastructure.Catalog;

/// <summary>
/// Sanitises an advert by parsing it, removing what must not reach a reader, and writing the
/// surviving tree back out as Markdown.
/// </summary>
/// <remarks>
/// <para>
/// The output is rebuilt from the parse tree, not edited in the original text. That is the property
/// the whole class rests on: anything the parser did not recognise as a node cannot appear in the
/// result, so there is no clever construct that survives by being spelled in a way a search-and-
/// replace would miss.
/// </para>
/// <para>
/// What is removed, and why each one:
/// </para>
/// <list type="bullet">
/// <item>
/// Raw HTML, block and inline. Markdown allows it, and it is the direct route to
/// <c>&lt;script&gt;</c>, <c>&lt;iframe&gt;</c> and an <c>onerror</c> on an image that fails to
/// load on purpose.
/// </item>
/// <item>
/// Links and images whose URL this application would refuse to follow: anything that is not an
/// absolute <c>http</c>, <c>https</c> or <c>mailto</c> URL. That covers <c>javascript:</c> and
/// <c>data:</c>, and also relative URLs — a relative URL written by a third party resolves against
/// <em>this</em> application's origin, which is the one host an advert has no business pointing at.
/// A refused link keeps its text and loses its destination; a refused image goes entirely, its alt
/// text being no use on its own.
/// </item>
/// <item>
/// Link reference definitions. They render as nothing, so leaving them would only carry a refused
/// URL into the output for a later reader of the stored text to resolve by hand.
/// </item>
/// </list>
/// <para>
/// This is the server half of two layers. The front-end renders with <c>react-markdown</c> and
/// <c>rehype-sanitize</c>, which would make raw HTML inert on its own; this half is what makes the
/// stored advert safe even for a renderer that was misconfigured, and the only one that can refuse
/// a URL before it is ever sent to a browser. See <c>docs/adr/0013</c>.
/// </para>
/// </remarks>
internal sealed partial class MarkdownSanitizer : IMarkdownSanitizer
{
    /// <summary>
    /// Plain CommonMark, with none of Markdig's extensions. An extension is a parser for syntax the
    /// provider does not promise to send and this application does not promise to render, and each
    /// one is more surface for an advert to be surprising in.
    /// </summary>
    internal static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().Build();

    private readonly ILogger<MarkdownSanitizer> _logger;

    public MarkdownSanitizer(ILogger<MarkdownSanitizer> logger) => _logger = logger;

    public string? Sanitize(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return null;
        }

        MarkdownDocument document;

        try
        {
            document = Markdown.Parse(markdown, Pipeline);
        }
        catch (ArgumentException exception)
        {
            // Markdig's own nesting limit, which it reports rather than overflowing the stack.
            // Nothing a person wrote reaches it; an advert that does is refused whole, because a
            // tree that cannot be parsed cannot be walked and so cannot be made safe.
            LogRefused(_logger, markdown.Length, exception);

            return null;
        }

        Strip(document);

        string sanitized;

        using (var writer = new StringWriter())
        {
            new NormalizeRenderer(writer).Render(document);

            sanitized = writer.ToString().Trim();
        }

        // An advert made of nothing but what was removed leaves an empty string, which is not the
        // same as an advert the provider sent empty, but is shown the same way: as no advert.
        return sanitized.Length == 0 ? null : sanitized;
    }

    private static void Strip(MarkdownDocument document)
    {
        var blocksToRemove = new List<Block>();
        var inlinesToRemove = new List<Inline>();
        var linksToUnwrap = new List<LinkInline>();
        var autolinksToFlatten = new List<AutolinkInline>();

        // An explicit stack rather than recursion, here and below. The depth is bounded by the
        // parser, but a walk over third-party input is not the place to find out by overflowing.
        var blocks = new Stack<Block>();

        blocks.Push(document);

        while (blocks.Count > 0)
        {
            var block = blocks.Pop();

            if (block is HtmlBlock or LinkReferenceDefinitionGroup)
            {
                blocksToRemove.Add(block);

                continue;
            }

            if (block is ContainerBlock container)
            {
                foreach (var child in container)
                {
                    blocks.Push(child);
                }
            }

            if (block is LeafBlock { Inline: { } root })
            {
                Walk(root, inlinesToRemove, linksToUnwrap, autolinksToFlatten);
            }
        }

        foreach (var block in blocksToRemove)
        {
            block.Parent?.Remove(block);
        }

        foreach (var inline in inlinesToRemove)
        {
            inline.Remove();
        }

        foreach (var autolink in autolinksToFlatten)
        {
            // The text of an autolink is its URL, so the reader still sees what was written — as
            // inert text that no renderer will turn into something to click.
            autolink.ReplaceBy(new LiteralInline(autolink.Url));
        }

        foreach (var link in linksToUnwrap)
        {
            Unwrap(link);
        }
    }

    private static void Walk(
        ContainerInline root,
        List<Inline> inlinesToRemove,
        List<LinkInline> linksToUnwrap,
        List<AutolinkInline> autolinksToFlatten)
    {
        var inlines = new Stack<Inline>();

        inlines.Push(root);

        while (inlines.Count > 0)
        {
            var inline = inlines.Pop();

            switch (inline)
            {
                case HtmlInline:
                    inlinesToRemove.Add(inline);

                    continue;

                case AutolinkInline autolink when !IsFollowable(autolink.Url):
                    autolinksToFlatten.Add(autolink);

                    continue;

                case LinkInline link when !IsFollowable(link.Url):
                    linksToUnwrap.Add(link);

                    // Still descended into: a refused link may hold raw HTML in its text, and that
                    // has to go whether or not the link around it survives.
                    break;

                default:
                    break;
            }

            if (inline is ContainerInline children)
            {
                foreach (var child in children)
                {
                    inlines.Push(child);
                }
            }
        }
    }

    /// <summary>
    /// Replaces a link with the text it was wrapping, in order, and removes an image outright.
    /// </summary>
    private static void Unwrap(LinkInline link)
    {
        if (link.IsImage)
        {
            link.Remove();

            return;
        }

        var children = new List<Inline>();

        foreach (var child in link)
        {
            children.Add(child);
        }

        foreach (var child in children)
        {
            child.Remove();
            link.InsertBefore(child);
        }

        link.Remove();
    }

    /// <summary>
    /// Whether this application would be willing to put the URL in front of a reader.
    /// </summary>
    /// <remarks>
    /// An allow-list of schemes, and absolute only. Written against the parsed URL rather than the
    /// source text on purpose: the parser has already decoded the entities and percent-escapes, so
    /// <c>&amp;#106;avascript:</c> arrives here spelled the way it will behave.
    /// </remarks>
    private static bool IsFollowable(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp
            || uri.Scheme == Uri.UriSchemeHttps
            || uri.Scheme == Uri.UriSchemeMailto);

    [LoggerMessage(
        EventId = 1501,
        Level = LogLevel.Warning,
        Message = "Refused to sanitise an advert of {Length} characters; it will be shown without "
            + "a description.")]
    private static partial void LogRefused(ILogger logger, int length, Exception exception);
}
