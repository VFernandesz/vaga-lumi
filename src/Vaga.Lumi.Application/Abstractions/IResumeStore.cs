using Vaga.Lumi.Application.Resumes;
using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Reads and writes the current user's base résumé.
/// </summary>
/// <remarks>
/// Scoped to the signed-in user by the persistence layer, never by a parameter: a port that took a
/// user id would make every caller a place where the wrong one could be passed (security rule 3).
/// </remarks>
public interface IResumeStore
{
    /// <summary>
    /// The newest version, or <see langword="null"/> when nothing has been saved.
    /// </summary>
    /// <remarks>
    /// Null rather than an empty document, because reading must not write and because an empty
    /// résumé is not a thing this model can hold — the name is required. A screen showing a blank
    /// form and a stored résumé are different states, and only one of them has a version number.
    /// </remarks>
    public Task<ResumeVersion?> GetCurrentAsync(CancellationToken cancellationToken);

    /// <summary>
    /// One version by its number, or <see langword="null"/> when this user has no such version.
    /// </summary>
    public Task<ResumeVersion?> GetAsync(int version, CancellationToken cancellationToken);

    /// <summary>
    /// The versions, newest first, without their documents.
    /// </summary>
    /// <remarks>
    /// Without the documents on purpose. A list screen shows "versão 4, 9 de dezembro" and a
    /// response carrying four whole résumés to draw four lines would be paying for what nobody
    /// reads. Paginated, with a maximum page size (security rule 5), because the number of versions
    /// grows with use and has no natural ceiling.
    /// </remarks>
    public Task<ResumeHistory> ListAsync(
        ResumeHistoryQuery query,
        CancellationToken cancellationToken);

    /// <summary>
    /// Freezes a document as the next version, or answers that it is the current one already.
    /// </summary>
    /// <remarks>
    /// Identical to the current version means no row is written and the current one is returned
    /// with <see cref="ResumeSaved.Changed"/> false. That is what keeps a save button pressed twice
    /// from being two versions, and it is the same idempotence every write in this application has.
    /// </remarks>
    public Task<ResumeSaved> SaveAsync(ResumeDocument document, CancellationToken cancellationToken);
}
