using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Draws a résumé as a PDF.
/// </summary>
/// <remarks>
/// A port because drawing is a library's job and the library is a detail: the use case that
/// decides what goes on the page has no reason to know which one draws it. The implementation runs
/// in-process with no browser, so nothing a résumé contains can make it fetch a URL or run a script
/// (the plan's reason for choosing QuestPDF).
/// </remarks>
public interface IResumeRenderer
{
    /// <summary>
    /// The PDF for <paramref name="document"/>.
    /// </summary>
    /// <remarks>
    /// Throws rather than returning a partial file. A PDF with a character drawn as an empty box is
    /// a wrong document that looks like a right one, and the person would only find out after
    /// sending it.
    /// </remarks>
    public byte[] Render(ResumeDocument document);
}
