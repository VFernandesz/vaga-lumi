using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Jobs;

/// <summary>
/// The HTTP half of the job list: what a query string becomes, what a bad one becomes, and what a
/// reader is allowed to see.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class JobEndpointsTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;

    public JobEndpointsTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _connectionString = postgres.ConnectionString;
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_connectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = Context(null);

        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // The catalogue is shared, so the totals below can only be asserted against a table this
        // class controls.
        await context.JobMatches
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Jobs_Answer_WithThePageAndItsScores()
    {
        var reader = await SeedUserAsync();
        var job = await SeedJobAsync("dotnet-dev", skills: [".NET Core"], seniority: JobSeniority.Mid);
        await ScoreAsync(reader, job, 73);

        var body = await ListAsync(reader, "");

        Assert.Equal(1, body.GetProperty("total").GetInt32());
        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(JobListQuery.DefaultPageSize, body.GetProperty("pageSize").GetInt32());

        var item = body.GetProperty("items").EnumerateArray().Single();

        Assert.Equal("dotnet-dev", item.GetProperty("slug").GetString());
        Assert.Equal("Mid", item.GetProperty("seniority").GetString());
        Assert.Equal("Open", item.GetProperty("status").GetString());
        Assert.Equal(73, item.GetProperty("match").GetProperty("value").GetInt32());
        Assert.Equal(
            [".NET"],
            item.GetProperty("match").GetProperty("matched").EnumerateArray()
                .Select(skill => skill.GetString()));
    }

    /// <summary>
    /// A job nobody has scored is a job with no score, not a job with a zero. The screen has to be
    /// able to tell "no skills in common" from "not measured".
    /// </summary>
    [Fact]
    public async Task Jobs_Send_ANullMatch_ForAnUnscoredJob()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("unscored");

        var body = await ListAsync(reader, "");

        var item = body.GetProperty("items").EnumerateArray().Single();

        Assert.Equal(JsonValueKind.Null, item.GetProperty("match").ValueKind);
    }

    /// <summary>
    /// Absent status means open: a reader who has not touched the filter wants the jobs they can
    /// still apply to. Clearing it with <c>all</c> is what brings the closed ones back.
    /// </summary>
    [Fact]
    public async Task Jobs_Default_ToOpenAndTakeAllOnRequest()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("open");
        await SeedJobAsync("closed", closedAt: Now.AddDays(-1));

        var byDefault = await ListAsync(reader, "");
        var all = await ListAsync(reader, "?status=all");
        var closed = await ListAsync(reader, "?status=closed");

        Assert.Equal(["open"], Slugs(byDefault));
        Assert.Equal(2, all.GetProperty("total").GetInt32());
        Assert.Equal(["closed"], Slugs(closed));
    }

    [Fact]
    public async Task Jobs_Filter_BySkillKeyFromTheQueryString()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("dotnet-dev", skills: [".NET Core"]);
        await SeedJobAsync("go-dev", skills: ["Go"]);

        var body = await ListAsync(reader, "?skill=dotnet");

        Assert.Equal(["dotnet-dev"], Slugs(body));
    }

    [Fact]
    public async Task Jobs_Filter_ByMinimumScore()
    {
        var reader = await SeedUserAsync();
        var high = await SeedJobAsync("high");
        var low = await SeedJobAsync("low");

        await ScoreAsync(reader, high, 80);
        await ScoreAsync(reader, low, 20);

        var body = await ListAsync(reader, "?minScore=50");

        Assert.Equal(["high"], Slugs(body));
    }

    [Fact]
    public async Task Jobs_Page_AsAsked()
    {
        var reader = await SeedUserAsync();

        for (var index = 0; index < 5; index++)
        {
            await SeedJobAsync($"job-{index}");
        }

        var body = await ListAsync(reader, "?page=2&pageSize=2");

        Assert.Equal(5, body.GetProperty("total").GetInt32());
        Assert.Equal(2, body.GetProperty("page").GetInt32());
        Assert.Equal(2, body.GetProperty("items").GetArrayLength());
    }

    /// <summary>
    /// A word this API does not know is refused rather than ignored. These URLs are saved and
    /// shared, so a dropped filter would be read as the answer.
    /// </summary>
    [Theory]
    [InlineData("?level=plenno")]
    [InlineData("?contract=freelance")]
    [InlineData("?status=hidden")]

    // A number, not a word. Enum.TryParse accepts the underlying value of an enum, so "1" parses
    // as the second seniority and "99" parses as a seniority that does not exist -- which is what
    // the Enum.IsDefined behind each of these words is there to refuse. Without that check a
    // shared link could filter by a level nobody can name.
    [InlineData("?level=99")]
    [InlineData("?level=1")]
    [InlineData("?contract=7")]
    [InlineData("?status=3")]

    // A lone combining accent: not blank, and it folds away to nothing, so there is no key to
    // filter by. The only input that reaches this branch now that a blank one means "no filter".
    [InlineData("?skill=%CC%81")]
    [InlineData("?minScore=101")]
    [InlineData("?minScore=-1")]
    [InlineData("?page=0")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=500")]
    public async Task Jobs_Refuse_AQueryStringTheyCannotActOn(string query)
    {
        var reader = await SeedUserAsync();
        using var factory = Host(reader);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri($"/jobs{query}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// A filter sent empty is a filter cleared, not a bad request. This is what a form submits for
    /// an untouched field, and answering 400 would make the screen unable to show "any seniority"
    /// without rewriting its own URL.
    /// </summary>
    [Theory]
    [InlineData("?skill=")]
    [InlineData("?level=")]
    [InlineData("?contract=")]
    [InlineData("?status=")]
    [InlineData("?skill=&level=&contract=")]
    public async Task Jobs_Treat_AnEmptyFilterAsNoFilter(string query)
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var body = await ListAsync(reader, query);

        Assert.Equal(["a"], Slugs(body));
    }

    /// <summary>
    /// The ceiling security rule 5 asks for, stated as a number rather than implied by the refusal
    /// above: a page may hold fifty jobs and no more.
    /// </summary>
    [Fact]
    public async Task Jobs_Accept_TheLargestPageAndRefuseOneMore()
    {
        var reader = await SeedUserAsync();
        using var factory = Host(reader);
        using var client = Client(factory);

        using var allowed = await client.GetAsync(
            new Uri($"/jobs?pageSize={JobListQuery.MaxPageSize}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        using var refused = await client.GetAsync(
            new Uri($"/jobs?pageSize={JobListQuery.MaxPageSize + 1}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    /// <summary>
    /// Security rule 3 over HTTP. The catalogue is shared and the score is not: two readers see the
    /// same job, each with their own number, and neither can ask for the other's.
    /// </summary>
    [Fact]
    public async Task OneReadersScore_Is_InvisibleToAnother()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var job = await SeedJobAsync("shared");

        await ScoreAsync(alice, job, 90);

        var asBob = await ListAsync(bob, "");
        var item = asBob.GetProperty("items").EnumerateArray().Single();

        Assert.Equal("shared", item.GetProperty("slug").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("match").ValueKind);
    }

    /// <summary>
    /// No session, no list. The rows are the provider's but the scores beside them are not, and the
    /// route does not exist for somebody who is not signed in.
    /// </summary>
    [Fact]
    public async Task Jobs_Refuse_AnAnonymousCaller()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri("/jobs", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static IEnumerable<string?> Slugs(JsonElement body) =>
        body.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("slug").GetString());

    private async Task<JsonElement> ListAsync(Guid reader, string query)
    {
        using var factory = Host(reader);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri($"/jobs{query}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private VagaLumiApiFactory Host(Guid user) => new(_connectionString, signedInAs: user);

    private static HttpClient Client(VagaLumiApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private AppDbContext Context(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task ScoreAsync(Guid user, Guid job, int value)
    {
        using var context = Context(user);

        await new JobMatchStore(context).UpsertAsync(
            [new ScoredJob(job, Score(value))],
            Now,
            TestContext.Current.CancellationToken);
    }

    private static MatchScore Score(int value)
    {
        var key = SkillKey.From("dotnet");

        return new MatchScore
        {
            AlgorithmVersion = JobScorer.Version,
            Value = value,
            SkillsScore = value,
            SeniorityAdjustment = 0,
            HiringModelAdjustment = 0,
            SkillsUnknown = false,
            Matched = [new ScoredSkill(key, SkillVocabulary.DisplayFor(key)!, SkillImportance.Core)],
        };
    }

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"reader-{suffix}@example.com", $"gh-{suffix}", Now);

        using var context = Context(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    private async Task<Guid> SeedJobAsync(
        string slug,
        IReadOnlyList<string>? skills = null,
        JobSeniority? seniority = null,
        DateTimeOffset? closedAt = null)
    {
        var job = Job.FromCatalog(
            new CatalogJob
            {
                Slug = slug,
                Title = $"Job {slug}",
                Skills = skills ?? [],
                Seniority = seniority,
                ClosedAt = closedAt,
            },
            Now);

        using var context = Context(null);
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }
}
