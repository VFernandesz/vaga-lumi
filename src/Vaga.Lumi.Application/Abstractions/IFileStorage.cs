namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Where generated files live, outside the database.
/// </summary>
/// <remarks>
/// <para>
/// A port so the PDFs can move to object storage without the domain or the use cases noticing —
/// the plan's "pronto para nuvem, sem depender dela". Today it is a directory on a volume.
/// </para>
/// <para>
/// Keys are always chosen by the server and never come from a request. The implementation refuses
/// any key that is not in the one shape the server writes, so even a bug that let a request reach
/// this port could not name a path outside the storage root.
/// </para>
/// <para>
/// No ownership here. Who may read a file is decided by the row that names it, under the global
/// query filter, before this port is ever asked; a key on its own grants nothing.
/// </para>
/// </remarks>
public interface IFileStorage
{
    /// <summary>
    /// Writes a file whole, replacing one already at that key.
    /// </summary>
    /// <remarks>
    /// Replacing rather than refusing is what makes a generation that died between writing the
    /// file and saving its row safe to run again: the second run writes the same key.
    /// </remarks>
    public Task WriteAsync(string key, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>Opens a file to read, or <see langword="null"/> when nothing is at that key.</summary>
    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken);
}
