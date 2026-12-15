using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Infrastructure.Files;

namespace Vaga.Lumi.IntegrationTests.Tailoring;

/// <summary>
/// The file storage on a real directory: what it writes comes back, a rewrite replaces, and no key
/// outside the one shape the server writes reaches the disk at all.
/// </summary>
public sealed class LocalFileStorageTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vaga-lumi-files-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task What_IsWritten_ComesBack()
    {
        var storage = new LocalFileStorage(_root.FullName);
        var key = TailoredFileKey.For(Guid.NewGuid());

        await storage.WriteAsync(key, "%PDF-1"u8.ToArray(), TestContext.Current.CancellationToken);

        Assert.Equal("%PDF-1"u8.ToArray(), await ReadAsync(storage, key));
    }

    /// <summary>
    /// A rewrite replaces whole, and leaves nothing behind: the temporary file it went through is
    /// gone, so the directory holds exactly the files somebody can ask for.
    /// </summary>
    [Fact]
    public async Task A_Rewrite_Replaces_AndLeavesNoTemporaryFile()
    {
        var storage = new LocalFileStorage(_root.FullName);
        var key = TailoredFileKey.For(Guid.NewGuid());

        await storage.WriteAsync(key, "first, and longer"u8.ToArray(), TestContext.Current.CancellationToken);
        await storage.WriteAsync(key, "second"u8.ToArray(), TestContext.Current.CancellationToken);

        Assert.Equal("second"u8.ToArray(), await ReadAsync(storage, key));
        Assert.Single(Directory.EnumerateFiles(_root.FullName, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_MissingFile_IsNull()
    {
        var storage = new LocalFileStorage(_root.FullName);

        var stream = await storage.OpenReadAsync(
            TailoredFileKey.For(Guid.NewGuid()),
            TestContext.Current.CancellationToken);

        Assert.Null(stream);
    }

    /// <summary>
    /// Every key that is not the server's own shape is refused before a path is built from it —
    /// traversal, absolute paths, other extensions, upper case, a trailing newline that a careless
    /// <c>$</c> would let through — for reading as much as for writing.
    /// </summary>
    [Theory]
    [InlineData("../tailored/0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("tailored/../../0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("/etc/0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("C:\\tailored\\0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("tailored\\0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("tailored/0123456789abcdef0123456789abcdef.pdf\n")]
    [InlineData("tailored/0123456789ABCDEF0123456789ABCDEF.pdf")]
    [InlineData("tailored/0123456789abcdef0123456789abcdef.html")]
    [InlineData("tailored/short.pdf")]
    [InlineData("0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("")]
    public async Task A_Key_OutsideTheShape_IsRefused(string key)
    {
        var storage = new LocalFileStorage(_root.FullName);
        var cancellation = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<ArgumentException>(() => storage.WriteAsync(key, new byte[] { 1 }, cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => storage.OpenReadAsync(key, cancellation));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_root.FullName));
    }

    [Fact]
    public void A_RelativeRoot_IsRefused() =>
        Assert.Throws<ArgumentException>(() => new LocalFileStorage("files"));

    private static async Task<byte[]> ReadAsync(LocalFileStorage storage, string key)
    {
        var stream = await storage.OpenReadAsync(key, TestContext.Current.CancellationToken);

        Assert.NotNull(stream);

        await using (stream)
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);

            return copy.ToArray();
        }
    }
}
