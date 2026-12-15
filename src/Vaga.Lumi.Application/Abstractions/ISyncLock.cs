namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Which background job a lock belongs to.
/// </summary>
/// <remarks>
/// An enum rather than a free string, because a lock whose name has a typo in it is a lock that
/// protects nothing and looks exactly like one that works. A lock per job: a delivery pass
/// runs every half-minute and a catalogue round twice a day, and making them wait for each other
/// would mean a sync holding the hidden list up for the length of a round.
/// </remarks>
public enum SyncLockName
{
    /// <summary>The twice-daily catalogue round, and the rescoring that follows it.</summary>
    Catalog = 1,

    /// <summary>The pass that forwards hidden-job decisions to the provider.</summary>
    InterestDelivery = 2,

    /// <summary>The pass that draws the tailored résumés somebody asked for.</summary>
    Tailoring = 3,
}

/// <summary>
/// A named lock held across instances, so only one of them runs a given job at a time.
/// </summary>
/// <remarks>
/// <para>
/// A port rather than a detail of the scheduler, because the guarantee it provides is not local.
/// Two containers of the same image come up with the same schedule and the same two slots a day,
/// so "one round at a time" cannot be arranged inside a process: it has to be arranged somewhere
/// both processes can see, which here is the database they already share.
/// </para>
/// <para>
/// Try, never wait. A round that cannot get the lock has nothing useful to wait for — the instance
/// holding it is doing the same work with the same catalogue — so the honest answer is to skip this
/// slot and come back at the next one.
/// </para>
/// </remarks>
public interface ISyncLock
{
    /// <summary>
    /// Takes the named lock if it is free.
    /// </summary>
    /// <param name="name">Which job's lock to take.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>
    /// A handle that releases the lock when disposed, or <see langword="null"/> when somebody else
    /// holds it. Null is an answer, not a failure.
    /// </returns>
    public Task<IAsyncDisposable?> TryAcquireAsync(
        SyncLockName name,
        CancellationToken cancellationToken);
}
