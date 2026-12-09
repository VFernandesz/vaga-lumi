namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// One version of one person's base résumé, frozen.
/// </summary>
/// <remarks>
/// Named for the version rather than for the résumé, and not only because <c>Resume</c> is a
/// reserved word in another language on this runtime. A row here <em>is</em> a version: there is no
/// entity that "the résumé" maps to, only the newest of these.
/// </remarks>
/// <remarks>
/// <para>
/// Versions are immutable and are never edited. Saving produces a new row with the next
/// <see cref="Version"/>; the current résumé is simply the highest one. There is no
/// <c>IsCurrent</c> flag, because a flag beside a number is a second thing that can disagree with
/// the first.
/// </para>
/// <para>
/// Immutable for a reason the next change needs. A tailored résumé is generated <em>from</em> a
/// base version and the stored PDF records which one — so if a version could be edited, every PDF
/// in the archive would point at a document that no longer exists, and "this is what I sent them"
/// would stop being answerable. It also means a bad edit costs nothing: the previous version is
/// still there.
/// </para>
/// <para>
/// A base résumé is also the one thing here a person types from scratch rather than syncs, so it
/// is the one thing that cannot be recovered by running something again. Keeping history is the
/// cheap half of that; the expensive half would be losing it.
/// </para>
/// <para>
/// Personal in the full sense — <see cref="IUserOwned"/>, so the global query filter and the
/// write-side ownership check both apply (security rule 3).
/// </para>
/// </remarks>
public sealed class ResumeVersion : IUserOwned
{
    /// <summary>The number the first version gets.</summary>
    public const int FirstVersion = 1;

    private ResumeVersion()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
        Document = null!;
    }

    private ResumeVersion(Guid id, Guid userId, int version, ResumeDocument document, DateTimeOffset at)
    {
        Id = id;
        UserId = userId;
        Version = version;
        Document = document;
        CreatedAt = at;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>
    /// Which version this is, counted per user from <see cref="FirstVersion"/>.
    /// </summary>
    /// <remarks>
    /// Per user and not global, because it is shown: "versão 3" has to mean the third one this
    /// person saved, not the third one the instance ever stored. The pair
    /// <c>(UserId, Version)</c> is unique in the database, so two saves racing for the same number
    /// end in one of them being refused rather than in two rows both claiming to be version 3.
    /// </remarks>
    public int Version { get; private set; }

    public ResumeDocument Document { get; private set; }

    /// <summary>
    /// When this version was saved. There is no <c>UpdatedAt</c>: a version is never updated.
    /// </summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Freezes a document as the first version.
    /// </summary>
    /// <exception cref="ArgumentException">When there is no owner.</exception>
    public static ResumeVersion First(Guid userId, ResumeDocument document, DateTimeOffset at) =>
        Create(userId, FirstVersion, document, at);

    /// <summary>
    /// Freezes a document as the version after this one.
    /// </summary>
    /// <remarks>
    /// On the previous version rather than on a service, so the number cannot be chosen by a
    /// caller. The store reads the current version and asks it for the next, which keeps "what
    /// follows version 3" in one place.
    /// </remarks>
    public ResumeVersion Next(ResumeDocument document, DateTimeOffset at) =>
        Create(UserId, Version + 1, document, at);

    private static ResumeVersion Create(
        Guid userId,
        int version,
        ResumeDocument document,
        DateTimeOffset at)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A résumé must belong to a user.", nameof(userId));
        }

        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfLessThan(version, FirstVersion);

        // Version 7 from the timestamp, so the ids of one person's versions sort in the order they
        // were saved — the same choice every other id here makes, and what keeps an index on them
        // appending rather than scattering.
        return new ResumeVersion(Guid.CreateVersion7(at), userId, version, document, at);
    }

    public override string ToString() => $"v{Version} — {Document.Header.FullName}";
}
