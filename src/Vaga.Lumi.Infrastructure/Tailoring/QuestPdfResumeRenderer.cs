using System.Globalization;
using Microsoft.Extensions.Logging;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Infrastructure.Tailoring;

/// <summary>
/// Draws a résumé with QuestPDF: in-process, no browser, no network.
/// </summary>
/// <remarks>
/// <para>
/// One plain layout, in Portuguese, because the jobs it is sent to are Brazilian adverts. Every
/// string comes from the document, which the domain has already bounded and trimmed; nothing here
/// is interpreted — no Markdown, no links, no images — so a résumé cannot make the renderer do
/// anything but draw text.
/// </para>
/// <para>
/// The font is the one QuestPDF embeds (Lato), and the library throws on a character it has no
/// glyph for rather than drawing an empty box. That is kept on: a PDF with a silent hole in it is a
/// wrong document that looks right. The failure is logged by exception type only — the message
/// would quote the résumé, which is personal data.
/// </para>
/// </remarks>
internal sealed partial class QuestPdfResumeRenderer : IResumeRenderer
{
    private readonly ILogger<QuestPdfResumeRenderer> _logger;

    static QuestPdfResumeRenderer()
    {
        // The Community licence: free for an open-source project with no revenue, which this is.
        // Self-certified by setting it; QuestPDF refuses to render until something is set.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public QuestPdfResumeRenderer(ILogger<QuestPdfResumeRenderer> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        _logger = logger;
    }

    public byte[] Render(ResumeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        try
        {
            return Document
                .Create(container => container.Page(page => Compose(page, document)))
                .GeneratePdf();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRenderFailed(_logger, exception.GetType().FullName);
            throw;
        }
    }

    private static void Compose(PageDescriptor page, ResumeDocument document)
    {
        page.Size(PageSizes.A4);
        page.Margin(2, Unit.Centimetre);
        page.DefaultTextStyle(style => style.FontSize(10).LineHeight(1.3f));

        page.Content().Column(column =>
        {
            column.Spacing(10);

            Header(column, document.Header);

            if (document.Summary is { } summary)
            {
                column.Item().Text(summary);
            }

            if (document.Experience.Count > 0)
            {
                Section(column, "Experiência");

                foreach (var job in document.Experience)
                {
                    Experience(column, job);
                }
            }

            if (document.Education.Count > 0)
            {
                Section(column, "Formação");

                foreach (var course in document.Education)
                {
                    column.Item().Column(entry =>
                    {
                        entry.Item().Text(course.Course).Bold();
                        entry.Item().Text($"{course.Institution} · {Period(course.Start, course.End)}")
                            .FontColor(Colors.Grey.Darken2);
                    });
                }
            }

            if (document.Skills.Count > 0)
            {
                Section(column, "Skills");

                column.Item().Text(string.Join(" · ", document.Skills.Select(skill => skill.DisplayName)));
            }
        });
    }

    private static void Header(ColumnDescriptor column, ResumeHeader header)
    {
        column.Item().Column(block =>
        {
            block.Item().Text(header.FullName).FontSize(20).Bold();

            if (header.Headline is { } headline)
            {
                block.Item().Text(headline).FontSize(12);
            }

            var contact = new[] { header.Location, header.Email, header.Phone }
                .Where(part => !string.IsNullOrWhiteSpace(part));

            var line = string.Join(" · ", contact);

            if (line.Length > 0)
            {
                block.Item().Text(line).FontColor(Colors.Grey.Darken2);
            }
        });
    }

    private static void Section(ColumnDescriptor column, string title) =>
        column.Item()
            .PaddingTop(6)
            .BorderBottom(1)
            .BorderColor(Colors.Grey.Lighten1)
            .Text(title.ToUpperInvariant())
            .FontSize(11)
            .Bold();

    private static void Experience(ColumnDescriptor column, ResumeExperience job) =>
        column.Item().Column(entry =>
        {
            entry.Spacing(2);

            entry.Item().Text($"{job.Role} — {job.Company}").Bold();
            entry.Item().Text(Period(job.Start, job.End)).FontColor(Colors.Grey.Darken2);

            foreach (var bullet in job.Bullets)
            {
                entry.Item().Row(row =>
                {
                    row.ConstantItem(12).Text("•");
                    row.RelativeItem().Text(bullet.Text);
                });
            }
        });

    /// <summary><c>03/2024 — atual</c>, the way a Brazilian résumé writes a period.</summary>
    private static string Period(YearMonth start, YearMonth? end) =>
        $"{Month(start)} — {(end is { } until ? Month(until) : "atual")}";

    private static string Month(YearMonth month) =>
        string.Create(CultureInfo.InvariantCulture, $"{month.Month:00}/{month.Year:0000}");

    [LoggerMessage(
        EventId = 1701,
        Level = LogLevel.Warning,
        Message = "A résumé could not be drawn as a PDF ({ExceptionType}). The document is not logged.")]
    private static partial void LogRenderFailed(ILogger logger, string? exceptionType);
}
