using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Infrastructure.Tailoring;

namespace Vaga.Lumi.IntegrationTests.Tailoring;

/// <summary>
/// The renderer with the real QuestPDF and its embedded font: a résumé in Portuguese becomes a
/// PDF, and a character the font cannot draw is a failure rather than an empty box.
/// </summary>
public sealed class QuestPdfResumeRendererTests
{
    private readonly QuestPdfResumeRenderer _renderer = new(NullLogger<QuestPdfResumeRenderer>.Instance);

    /// <summary>
    /// The accents are the point: the library throws on a missing glyph, so a PDF coming back at
    /// all is the proof the embedded font covers them.
    /// </summary>
    [Fact]
    public void A_Resume_InPortuguese_BecomesAPdf()
    {
        var pdf = _renderer.Render(Document("Migração do monólito para serviços — ã ç é ê ô õ ú Á Ç"));

        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
    }

    [Fact]
    public void An_EmptyishResume_StillRenders()
    {
        var pdf = _renderer.Render(ResumeDocument.Create(
            ResumeHeader.Create("Ana"),
            summary: null,
            [],
            [],
            []));

        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
    }

    /// <summary>
    /// An emoji has no glyph in the embedded font. The renderer throws, so the generation fails
    /// with a reason instead of producing a résumé with a hole in it.
    /// </summary>
    [Fact]
    public void A_Character_WithNoGlyph_Throws()
    {
        var exception = Record.Exception(() => _renderer.Render(Document("Entreguei 🚀 em produção")));

        Assert.NotNull(exception);
    }

    private static ResumeDocument Document(string bullet) =>
        ResumeDocument.Create(
            ResumeHeader.Create(
                "Ana Souza",
                headline: "Desenvolvedora backend",
                location: "São Paulo",
                email: "ana@example.com",
                phone: "+55 11 90000-0000"),
            "Backend em .NET e PostgreSQL.",
            [
                ResumeExperience.Create(
                    "Acme",
                    "Desenvolvedora",
                    YearMonth.Of(2024, 3),
                    end: null,
                    [ResumeBullet.Create(bullet, ["postgres"]), ResumeBullet.Create("Subi a cobertura")]),
                ResumeExperience.Create(
                    "Beta",
                    "Estagiária",
                    YearMonth.Of(2022, 1),
                    YearMonth.Of(2023, 12),
                    [ResumeBullet.Create("Mantive a API")]),
            ],
            [ResumeEducation.Create("USP", "Ciência da Computação", YearMonth.Of(2018, 2), YearMonth.Of(2022, 12))],
            [ResumeSkill.Create("C#"), ResumeSkill.Create("postgres")]);
}
