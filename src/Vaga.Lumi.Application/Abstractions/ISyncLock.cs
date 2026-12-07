namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// A lock held across instances, so only one of them runs a sync round at a time.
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
    /// Takes the lock if it is free.
    /// </summary>
    /// <returns>
    /// A handle that releases the lock when disposed, or <see langword="null"/> when somebody else
    /// holds it. Null is an answer, not a failure.
    /// </returns>
    public Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken cancellationToken);
}
