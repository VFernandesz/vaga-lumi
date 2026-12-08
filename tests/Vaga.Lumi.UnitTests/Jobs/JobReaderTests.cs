using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Application.Jobs;

namespace Vaga.Lumi.UnitTests.Jobs;

/// <summary>
/// The one thing <see cref="JobReader"/> adds to the store: the advert is sanitised before it
/// leaves the application.
/// </summary>
/// <remarks>
/// Worth its own tests rather than being covered through the endpoint. The sanitiser itself has
/// tests; what these hold down is that it is <em>reached</em>, which is a different failure — one
/// that leaves every other assertion about a job page passing.
/// </remarks>
public sealed class JobReaderTests
{
    private static readonly JobDetail Stored = new()
    {
        Slug = "backend-dev",
        Title = "Backend Developer",
        DescriptionMarkdown = "Somebody else's Markdown.",
        Interest = JobInterestState.None("backend-dev"),
    };

    [Fact]
    public async Task Find_Sanitises_TheAdvert()
    {
        var store = new FakeJobDetailStore(Stored);
        var sanitizer = new RecordingSanitizer("clean");

        var job = await new JobReader(store, sanitizer)
            .FindAsync("backend-dev", TestContext.Current.CancellationToken);

        Assert.Equal("clean", job?.DescriptionMarkdown);
        Assert.Equal(["Somebody else's Markdown."], sanitizer.Seen);
    }

    [Fact]
    public async Task Find_Keeps_EverythingElseAsItWas()
    {
        var store = new FakeJobDetailStore(Stored);

        var job = await new JobReader(store, new RecordingSanitizer("clean"))
            .FindAsync("backend-dev", TestContext.Current.CancellationToken);

        Assert.Equal(Stored with { DescriptionMarkdown = "clean" }, job);
    }

    /// <summary>
    /// An advert the sanitiser could make nothing of is a job without a description, not an error:
    /// the title, the skills and the link to apply are still worth showing.
    /// </summary>
    [Fact]
    public async Task Find_Answers_AJobWhoseAdvertWasEntirelyRemoved()
    {
        var store = new FakeJobDetailStore(Stored);

        var job = await new JobReader(store, new RecordingSanitizer(null))
            .FindAsync("backend-dev", TestContext.Current.CancellationToken);

        Assert.NotNull(job);
        Assert.Null(job.DescriptionMarkdown);
        Assert.Equal("Backend Developer", job.Title);
    }

    [Fact]
    public async Task Find_Answers_NothingForAJobThatIsNotThere()
    {
        var sanitizer = new RecordingSanitizer("clean");

        var job = await new JobReader(new FakeJobDetailStore(null), sanitizer)
            .FindAsync("no-such-job", TestContext.Current.CancellationToken);

        Assert.Null(job);
        Assert.Empty(sanitizer.Seen);
    }

    [Fact]
    public async Task Find_Sanitises_EvenAnAdvertThatIsAlreadyAbsent()
    {
        // Null in, null out, through the sanitiser all the same: the reader does not decide what
        // is worth sanitising, which is the kind of shortcut that grows an exception later.
        var store = new FakeJobDetailStore(Stored with { DescriptionMarkdown = null });
        var sanitizer = new RecordingSanitizer(null);

        var job = await new JobReader(store, sanitizer)
            .FindAsync("backend-dev", TestContext.Current.CancellationToken);

        Assert.Null(job?.DescriptionMarkdown);
        Assert.Equal([null], sanitizer.Seen);
    }

    [Fact]
    public void Construction_Refuses_AMissingCollaborator()
    {
        Assert.Throws<ArgumentNullException>(
            () => new JobReader(null!, new RecordingSanitizer(null)));
        Assert.Throws<ArgumentNullException>(
            () => new JobReader(new FakeJobDetailStore(null), null!));
    }

    private sealed class FakeJobDetailStore : IJobDetailStore
    {
        private readonly JobDetail? _job;

        public FakeJobDetailStore(JobDetail? job) => _job = job;

        public Task<JobDetail?> FindAsync(string slug, CancellationToken cancellationToken) =>
            Task.FromResult(_job);
    }

    /// <summary>A sanitiser that answers one thing and remembers what it was handed.</summary>
    private sealed class RecordingSanitizer : IMarkdownSanitizer
    {
        private readonly string? _answer;

        public RecordingSanitizer(string? answer) => _answer = answer;

        public List<string?> Seen { get; } = [];

        public string? Sanitize(string? markdown)
        {
            Seen.Add(markdown);

            return _answer;
        }
    }
}
