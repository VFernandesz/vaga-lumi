using System.Text.RegularExpressions;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Infrastructure.Files;

/// <summary>
/// Files in a directory on a volume, which both hosts mount: the worker writes, the API reads.
/// </summary>
/// <remarks>
/// <para>
/// A key is accepted only in the shape the server writes — a lowercase folder, a 32-digit hex id,
/// <c>.pdf</c> — and the full path it resolves to is checked again to be inside the root. The first
/// check makes traversal unrepresentable; the second is there for the day the pattern is widened
/// by someone who did not know why it was narrow.
/// </para>
/// <para>
/// A write goes to a temporary file beside the target and is then moved over it. A move inside one
/// directory is atomic, so a reader sees the old file or the new one and never half of either — and
/// a worker killed mid-write leaves a stray temporary file rather than a truncated PDF at the key.
/// </para>
/// </remarks>
internal sealed partial class LocalFileStorage : IFileStorage
{
    private readonly string _root;

    public LocalFileStorage(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        if (!Path.IsPathFullyQualified(root))
        {
            throw new ArgumentException("The file storage root must be an absolute path.", nameof(root));
        }

        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    public async Task WriteAsync(
        string key,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        var path = Resolve(key);
        var directory = Path.GetDirectoryName(path)!;

        Directory.CreateDirectory(directory);

        var temporary = Path.Join(directory, $".{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 0,
                FileOptions.Asynchronous))
            {
                await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            // Best effort: the temporary name is never read, so a leftover is clutter, not harm,
            // and the original failure is the one worth reporting.
            _ = TryDelete(temporary);
            throw;
        }
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        var path = Resolve(key);

        try
        {
            Stream stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            return Task.FromResult<Stream?>(stream);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
    }

    /// <summary>
    /// The full path for <paramref name="key"/>, refusing any key the server would not have written.
    /// </summary>
    /// <exception cref="ArgumentException">When the key is not in the accepted shape.</exception>
    private string Resolve(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!KeyShape().IsMatch(key))
        {
            // The key is not echoed: it did not come from here, so it is not known to be harmless.
            throw new ArgumentException("The file key is not in the accepted shape.", nameof(key));
        }

        var path = Path.GetFullPath(Path.Join(_root, key));

        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("The file key resolves outside the storage root.", nameof(key));
        }

        return path;
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // \z rather than $: in .NET, $ also matches before a final newline, so "…pdf\n" would pass.
    [GeneratedRegex("\\A[a-z]{1,32}/[0-9a-f]{32}\\.pdf\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex KeyShape();
}
