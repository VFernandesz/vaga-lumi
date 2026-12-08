using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Profiles;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Persists the current user's profile.
/// </summary>
internal sealed class ProfileStore : IProfileStore
{
    private readonly AppDbContext _context;
    private readonly TimeProvider _timeProvider;

    public ProfileStore(AppDbContext context, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// The current user's profile, or <see langword="null"/> when they have never saved one.
    /// </summary>
    /// <remarks>
    /// No <c>Where</c> on the owner: the global query filter has already applied it, and writing it
    /// again here would make the protection look like this method's job rather than the context's.
    /// <c>SingleOrDefaultAsync</c> rather than <c>FirstOrDefaultAsync</c>, because a second row for
    /// one user would mean a broken unique index and should say so instead of being hidden.
    /// </remarks>
    public Task<Profile?> GetAsync(CancellationToken cancellationToken) =>
        _context.Profiles.SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Replaces the profile, inserting it the first time.
    /// </summary>
    /// <remarks>
    /// A draft that changes nothing does not reach the database. That is not an optimisation: it is
    /// what keeps <see cref="Profile.UpdatedAt"/> meaning "when the profile last changed" when a
    /// screen saves on every blur.
    /// </remarks>
    public async Task<ProfileSaved> SaveAsync(
        ProfileDraft draft,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var now = _timeProvider.GetUtcNow();

        var profile = await _context.Profiles
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (profile is null)
        {
            profile = Profile.Create(CurrentOwner(), now);
            profile.Replace(draft, now);
            _context.Profiles.Add(profile);

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            // A first save is a change whatever the draft held, including an empty one. There was
            // no profile before and there is one now, and what depends on it has nothing cached
            // from before that it could still be right about.
            return new ProfileSaved(profile, Changed: true);
        }

        var changed = profile.Replace(draft, now);

        if (changed)
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new ProfileSaved(profile, changed);
    }

    /// <summary>
    /// The user the profile being created belongs to.
    /// </summary>
    /// <remarks>
    /// Only needed on insert: an existing row already carries its owner, and the context refuses to
    /// save one belonging to anybody else.
    /// </remarks>
    private Guid CurrentOwner() =>
        _context.CurrentUserId
        ?? throw new InvalidOperationException(
            "A profile cannot be read or written without an authenticated user.");
}
