using Vaga.Lumi.Domain.Profiles;

namespace Vaga.Lumi.Application.Abstractions;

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
    /// <returns>The stored profile, with the timestamps the caller should show.</returns>
    public Task<Profile> SaveAsync(ProfileDraft draft, CancellationToken cancellationToken);
}
