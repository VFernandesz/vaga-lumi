using Vaga.Lumi.Domain.Profiles;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// A stored profile and whether storing it changed anything.
/// </summary>
/// <param name="Profile">The profile as it now stands.</param>
/// <param name="Changed">
/// <see langword="false"/> when the draft matched what was already there, which includes a screen
/// that submitted without editing. The flag is what the caller needs in order to recompute the
/// scores only when the thing they depend on moved — reading it from
/// <see cref="Profile.UpdatedAt"/> instead would mean remembering the old value to compare with,
/// in every caller.
/// </param>
public readonly record struct ProfileSaved(Profile Profile, bool Changed);

/// <summary>
/// Reads and writes the current user's profile.
/// </summary>
/// <remarks>
/// Scoped to the signed-in user by the persistence layer, never by a parameter: a port that took a
/// user id would make every caller a place where the wrong one could be passed.
/// </remarks>
public interface IProfileStore
{
    /// <summary>
    /// The current user's profile, or <see langword="null"/> when they have never saved one.
    /// </summary>
    /// <remarks>
    /// Null rather than an empty profile, because reading must not write. A screen showing an empty
    /// form and a stored profile with nothing in it are the same thing to look at, but only one of
    /// them has a <see cref="Profile.CreatedAt"/> worth believing.
    /// </remarks>
    public Task<Profile?> GetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stores the draft as the current user's whole profile, creating it on the first save.
    /// </summary>
    /// <returns>
    /// The stored profile, with the timestamps the caller should show, and whether anything
    /// changed. A first save always counts as a change.
    /// </returns>
    public Task<ProfileSaved> SaveAsync(ProfileDraft draft, CancellationToken cancellationToken);
}
