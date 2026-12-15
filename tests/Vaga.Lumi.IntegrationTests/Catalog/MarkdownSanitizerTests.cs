using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Catalog;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// The sanitiser, on the kind of input a job board actually carries and on the kind somebody would
/// write on purpose.
/// </summary>
/// <remarks>
/// No database and no network: this is a pure function over a string. It lives with the integration
/// tests only because the unit test project does not reference Infrastructure, which is where a
/// Markdown parser belongs. The last test builds a container, but opens no connection with it.
/// </remarks>
public sealed class MarkdownSanitizerTests
{
    private readonly MarkdownSanitizer _sanitizer =
        new(NullLogger<MarkdownSanitizer>.Instance);

    [Fact]
    public void Sanitizer_Removes_AScriptTag_AndKeepsTheWordsAroundIt()
    {
        var result = _sanitizer.Sanitize("Somos <script>alert(1)</script> uma empresa.");

        Assert.NotNull(result);
        Assert.DoesNotContain("script", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Somos", result, StringComparison.Ordinal);
        Assert.Contains("uma empresa.", result, StringComparison.Ordinal);
    }

    /// <summary>
    /// The attribute, not the tag, is the payload here: an image that fails to load on purpose runs
    /// its <c>onerror</c> without the reader doing anything.
    /// </summary>
    [Fact]
    public void Sanitizer_Removes_AnInlineTagWithAnEventHandler()
    {
        var result = _sanitizer.Sanitize("""Veja <img src="x" onerror="alert(1)"> isto.""");

        Assert.NotNull(result);
        Assert.DoesNotContain("onerror", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sanitizer_Removes_AnHtmlBlock()
    {
        var result = _sanitizer.Sanitize("""
            Antes.

            <div onclick="roubar()">
            dentro do bloco
            </div>

            Depois.
            """);

        Assert.NotNull(result);
        Assert.DoesNotContain("<div", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dentro do bloco", result, StringComparison.Ordinal);
        Assert.Contains("Antes.", result, StringComparison.Ordinal);
        Assert.Contains("Depois.", result, StringComparison.Ordinal);
    }

    /// <summary>
    /// A refused link keeps its words. The reader loses a destination they could not have been
    /// allowed to follow, not the sentence it was written into.
    /// </summary>
    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JaVaScRiPt:alert(1)")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("data:text/html;base64,PHNjcmlwdD4=")]
    [InlineData("file:///etc/passwd")]
    public void Sanitizer_Strips_ALinkItWouldNotFollow(string url)
    {
        var result = _sanitizer.Sanitize($"Candidate-se [aqui]({url}) hoje.");

        Assert.NotNull(result);
        Assert.Contains("aqui", result, StringComparison.Ordinal);
        Assert.Contains("hoje.", result, StringComparison.Ordinal);
        Assert.DoesNotContain(url.Split(':')[0], result, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The one that is easy to miss. A relative URL has no scheme to refuse, and resolves against
    /// this application's own origin — so an advert could point a reader at our own endpoints.
    /// </summary>
    [Theory]
    [InlineData("/me/credentials/rebase")]
    [InlineData("../../admin")]
    [InlineData("//evil.example.com/x")]
    public void Sanitizer_Strips_ARelativeLink(string url)
    {
        var result = _sanitizer.Sanitize($"Veja [isto]({url}).");

        Assert.NotNull(result);
        Assert.Contains("isto", result, StringComparison.Ordinal);
        Assert.DoesNotContain(url, result, StringComparison.Ordinal);
    }

    /// <summary>
    /// An image with a refused source goes entirely: its alt text alone says nothing, and a reader
    /// is better served by the paragraph closing up than by a caption for a picture that is gone.
    /// </summary>
    [Fact]
    public void Sanitizer_Removes_AnImageItWouldNotLoad()
    {
        var result = _sanitizer.Sanitize("Logo: ![logotipo](data:image/svg+xml,%3Csvg%2F%3E)");

        Assert.NotNull(result);
        Assert.DoesNotContain("data:", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("logotipo", result, StringComparison.Ordinal);
        Assert.Contains("Logo:", result, StringComparison.Ordinal);
    }

    /// <summary>
    /// The indirect spelling. The destination is nowhere near the link, so a sanitiser that read
    /// the source text instead of the parsed tree would see <c>[aqui][x]</c> and find nothing wrong.
    /// </summary>
    [Fact]
    public void Sanitizer_Strips_AReferenceLink_AndItsDefinition()
    {
        var result = _sanitizer.Sanitize("""
            Candidate-se [aqui][x].

            [x]: javascript:alert(1)
            """);

        Assert.NotNull(result);
        Assert.Contains("aqui", result, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", result, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// And the encoded spelling, which the parser decodes before this code ever sees it — which is
    /// the argument for checking the parsed URL rather than the characters the advert was written in.
    /// </summary>
    [Fact]
    public void Sanitizer_Strips_ALinkWhoseSchemeWasWrittenAsEntities()
    {
        var result = _sanitizer.Sanitize("Veja [isto](&#106;avascript&#58;alert&#40;1&#41;).");

        Assert.NotNull(result);
        Assert.DoesNotContain("javascript", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("&#106;", result, StringComparison.Ordinal);
    }

    /// <summary>
    /// An autolink carries its URL as its own text, so flattening it to that text loses nothing a
    /// reader could use and leaves nothing a renderer will make clickable.
    /// </summary>
    [Fact]
    public void Sanitizer_Flattens_AnAutolinkItWouldNotFollow()
    {
        var result = _sanitizer.Sanitize("Rode <javascript:alert(1)> agora.");

        Assert.NotNull(result);
        Assert.DoesNotContain("<javascript", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("agora.", result, StringComparison.Ordinal);
    }

    /// <summary>
    /// The case that matters most in practice: a real advert has to come out the other side looking
    /// like itself. A sanitiser that quietly flattened every advert would pass every test above.
    /// </summary>
    [Fact]
    public void Sanitizer_Keeps_AnOrdinaryAdvert()
    {
        const string Advert = """
            ## Pessoa desenvolvedora back-end

            Trabalhamos com **.NET** e *PostgreSQL*.

            Requisitos:

            - 3 anos de experiência
            - Inglês para leitura

            Use `dotnet test` antes de abrir PR.

            > Somos remotos desde 2020.

            Candidate-se em [nossa página](https://example.com/vagas) ou escreva para
            [rh@example.com](mailto:rh@example.com).

            ![Nosso time](https://cdn.example.com/time.png)
            """;

        var result = _sanitizer.Sanitize(Advert);

        Assert.NotNull(result);
        Assert.Contains("Pessoa desenvolvedora back-end", result, StringComparison.Ordinal);
        Assert.Contains("**.NET**", result, StringComparison.Ordinal);
        Assert.Contains("- 3 anos de experiência", result, StringComparison.Ordinal);
        Assert.Contains("`dotnet test`", result, StringComparison.Ordinal);
        Assert.Contains("> Somos remotos desde 2020.", result, StringComparison.Ordinal);
        Assert.Contains("https://example.com/vagas", result, StringComparison.Ordinal);
        Assert.Contains("mailto:rh@example.com", result, StringComparison.Ordinal);
        Assert.Contains("https://cdn.example.com/time.png", result, StringComparison.Ordinal);
    }

    /// <summary>
    /// Raw HTML inside a fenced code block is content, not markup: a job advert for a front-end
    /// role may well show a <c>&lt;script&gt;</c> tag on purpose, and a renderer shows it as text.
    /// </summary>
    [Fact]
    public void Sanitizer_Keeps_HtmlInsideACodeBlock()
    {
        var result = _sanitizer.Sanitize("""
            Exemplo:

            ```html
            <script>console.log(1)</script>
            ```
            """);

        Assert.NotNull(result);
        Assert.Contains("<script>console.log(1)</script>", result, StringComparison.Ordinal);
    }

    /// <summary>
    /// Sanitising what has already been sanitised changes nothing. Worth pinning: the output is fed
    /// to a parser again by whatever renders it, and a transformation that kept moving would mean
    /// the thing shown is not the thing that was checked.
    /// </summary>
    [Fact]
    public void Sanitizer_Leaves_ItsOwnOutputAlone()
    {
        const string Mixed = """
            # Vaga

            Olá <b>mundo</b> e [clique](javascript:alert(1)).

            <div>bloco</div>

            - um
            - dois
            """;

        var once = _sanitizer.Sanitize(Mixed);
        var twice = _sanitizer.Sanitize(once);

        Assert.Equal(once, twice);
    }

    /// <summary>
    /// An advert that was nothing but markup leaves nothing to show, which is reported as no
    /// description rather than as an empty one.
    /// </summary>
    [Fact]
    public void Sanitizer_Reports_AnAdvertThatWasOnlyMarkup_AsNothing()
    {
        Assert.Null(_sanitizer.Sanitize("<script>alert(1)</script>"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public void Sanitizer_Reports_NothingToShow_AsNothing(string? markdown)
    {
        Assert.Null(_sanitizer.Sanitize(markdown));
    }

    /// <summary>
    /// The parser refuses input nested past its own limit, and says so with an exception. An advert
    /// is third-party text arriving twice a day on a schedule: it must not be able to end a sync
    /// round, so the refusal is caught and the round carries on without that description.
    /// </summary>
    [Fact]
    public void Sanitizer_Reports_AnUnparseableAdvert_AsNothing_WithoutThrowing()
    {
        var nested = string.Concat(Enumerable.Repeat("> ", 5_000)) + "fundo";

        Assert.Null(_sanitizer.Sanitize(nested));
    }

    /// <summary>
    /// The registration, which has no other caller yet: the advert reaches a reader through
    /// <c>GET /jobs/{slug}</c>, which arrives with the job screens. Without this, a sanitiser that
    /// was never resolvable would look finished until the endpoint was written on top of it.
    /// </summary>
    /// <remarks>
    /// Resolvable and of the right type, and nothing about its lifetime. It is registered as a
    /// singleton because it holds no state, but the parser pipeline it uses is static, so one
    /// instance per request would behave identically — and an assertion that cannot distinguish
    /// the two pins nothing.
    /// </remarks>
    [Fact]
    public void Sanitizer_Is_ResolvableFromTheContainer()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Never opened: AddInfrastructure validates that a connection string is configured
                // and hands it to Npgsql, which connects on first use and is not used here.
                ["ConnectionStrings:Default"] = "Host=nowhere;Database=nothing",
                ["DataProtection:KeysDirectory"] = Path.Join(Path.GetTempPath(), "vaga-lumi-tests"),
                ["FileStorage:Root"] = Path.Join(Path.GetTempPath(), "vaga-lumi-tests", "files"),
            })
            .Build();

        var services = new ServiceCollection();

        services.AddLogging();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<MarkdownSanitizer>(provider.GetRequiredService<IMarkdownSanitizer>());
    }

    /// <summary>
    /// The size the entity already bounds, carried through the sanitiser so a long advert is slow
    /// at worst and never a failure.
    /// </summary>
    [Fact]
    public void Sanitizer_Handles_AnAdvertAtTheStoredCeiling()
    {
        var long_ = string.Join("\n\n", Enumerable.Repeat("Parágrafo com **ênfase**.", 5_000));

        var result = _sanitizer.Sanitize(long_);

        Assert.NotNull(result);
        Assert.Contains("**ênfase**", result, StringComparison.Ordinal);
    }
}
