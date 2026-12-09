using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.UnitTests.Resumes;

/// <summary>
/// The numbering and the ownership of a stored version.
/// </summary>
public sealed class ResumeVersionTests
{
    private static readonly Guid User = Guid.Parse("2f4b2f8a-6c0f-4f7a-9f1a-0a6d1e3c5b70");
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_FirstVersion_IsNumberOne()
    {
        var resume = ResumeVersion.First(User, Document("Ana"), Now);

        Assert.Equal(ResumeVersion.FirstVersion, resume.Version);
        Assert.Equal(1, resume.Version);
        Assert.Equal(User, resume.UserId);
        Assert.Equal(Now, resume.CreatedAt);
        Assert.NotEqual(Guid.Empty, resume.Id);
    }

    /// <summary>
    /// The number comes off the previous version, not off a caller, so "what follows version 3"
    /// lives in one place.
    /// </summary>
    [Fact]
    public void Each_Save_Takes_TheNextNumber()
    {
        var first = ResumeVersion.First(User, Document("Ana"), Now);
        var second = first.Next(Document("Ana Souza"), Now.AddDays(1));
        var third = second.Next(Document("Ana Souza Lima"), Now.AddDays(2));

        Assert.Equal([1, 2, 3], new[] { first, second, third }.Select(resume => resume.Version));
    }

    /// <summary>
    /// A version is frozen: asking for the next one leaves this one exactly as it was. The archive
    /// in the next change names the base version a PDF came from, so a version that changed under
    /// it would make "this is what I sent them" unanswerable.
    /// </summary>
    [Fact]
    public void The_PreviousVersion_IsUntouched()
    {
        var first = ResumeVersion.First(User, Document("Ana"), Now);
        var document = first.Document;

        var second = first.Next(Document("Outra pessoa"), Now.AddDays(1));

        Assert.Equal(1, first.Version);
        Assert.Same(document, first.Document);
        Assert.Equal("Ana", first.Document.Header.FullName);
        Assert.Equal(Now, first.CreatedAt);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void A_NextVersion_StaysWithTheSameOwner() =>
        Assert.Equal(User, ResumeVersion.First(User, Document("Ana"), Now).Next(Document("Ana"), Now).UserId);

    [Fact]
    public void A_VersionWithoutAnOwner_IsRefused() =>
        Assert.Throws<ArgumentException>(() => ResumeVersion.First(Guid.Empty, Document("Ana"), Now));

    [Fact]
    public void A_VersionWithoutADocument_IsRefused() =>
        Assert.Throws<ArgumentNullException>(() => ResumeVersion.First(User, null!, Now));

    /// <summary>
    /// Version 7 ids, so one person's versions sort in the order they were saved — which is what
    /// keeps an index on them appending rather than scattering.
    /// </summary>
    [Fact]
    public void The_Ids_Sort_InTheOrderTheyWereSaved()
    {
        var first = ResumeVersion.First(User, Document("Ana"), Now);
        var second = first.Next(Document("Ana Souza"), Now.AddMinutes(1));

        Assert.True(first.Id.CompareTo(second.Id) < 0);
    }

    private static ResumeDocument Document(string name) =>
        ResumeDocument.Create(ResumeHeader.Create(name));
}
