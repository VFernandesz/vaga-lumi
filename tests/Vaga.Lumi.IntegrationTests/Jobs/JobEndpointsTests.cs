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
        await context.JobInterests
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        // A tailored resume holds its job by a restrictive key, so it goes first.
        await context.TailoredResumes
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

    // A flag takes one of two words. "yes" is not one of them, and answering a page of results to
    // it would leave the reader unable to tell whether the hidden jobs are in front of them.
    [InlineData("?includeHidden=yes")]
    [InlineData("?includeHidden=1")]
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
    [InlineData("?includeHidden=")]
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

    [Fact]
    public async Task Job_Answers_TheWholeJobAndItsScore()
    {
        var reader = await SeedUserAsync();
        var id = await SeedJobAsync(
            "backend-dev",
            skills: [".NET Core"],
            seniority: JobSeniority.Mid,
            description: "# Vaga\n\nTexto da vaga.");
        await ScoreAsync(reader, id, 73);

        var (status, body) = await FindAsync(reader, "backend-dev");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("backend-dev", body.GetProperty("slug").GetString());
        Assert.Equal("Job backend-dev", body.GetProperty("title").GetString());
        Assert.Equal("Mid", body.GetProperty("seniority").GetString());
        Assert.Equal("Open", body.GetProperty("status").GetString());
        Assert.Contains("Texto da vaga.", body.GetProperty("descriptionMarkdown").GetString()!, StringComparison.Ordinal);

        var skill = body.GetProperty("skills").EnumerateArray().Single();
        Assert.Equal(".NET", skill.GetProperty("name").GetString());
        Assert.Equal("Listed", skill.GetProperty("importance").GetString());

        var match = body.GetProperty("match");
        Assert.Equal(73, match.GetProperty("value").GetInt32());
        Assert.Equal(JobScorer.Version, match.GetProperty("algorithmVersion").GetInt32());
        Assert.Equal(".NET", match.GetProperty("matched").EnumerateArray().Single().GetProperty("name").GetString());
    }

    /// <summary>
    /// The sanitiser's first real caller, over HTTP.
    /// </summary>
    /// <remarks>
    /// Not a second test of the sanitiser, which has its own: this one proves it is reached. The
    /// advert is the largest piece of untrusted text in the system, and a route that forgot to
    /// sanitise would pass every other assertion on this page.
    /// </remarks>
    [Fact]
    public async Task Job_Sanitises_TheAdvertBeforeSendingIt()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync(
            "backend-dev",
            description: """
                # Vaga

                <script>alert(1)</script>

                Candidate-se [aqui](javascript:alert(1)) ou [aqui](/me/credentials/rebase).

                <img src=x onerror="alert(1)">
                """);

        var (_, body) = await FindAsync(reader, "backend-dev");
        var advert = body.GetProperty("descriptionMarkdown").GetString()!;

        Assert.DoesNotContain("<script", advert, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", advert, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", advert, StringComparison.OrdinalIgnoreCase);

        // A refused link keeps its text and loses its destination, including the relative one,
        // which would otherwise point a reader at this application's own endpoints.
        Assert.DoesNotContain("/me/credentials/rebase", advert, StringComparison.Ordinal);
        Assert.Contains("aqui", advert, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Job_Answers_AJobWithNoAdvertAtAll()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev");

        var (status, body) = await FindAsync(reader, "backend-dev");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("descriptionMarkdown").ValueKind);
    }

    [Fact]
    public async Task Job_Answers_AJobNobodyHasScored()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev");

        var (_, body) = await FindAsync(reader, "backend-dev");

        Assert.Equal(JsonValueKind.Null, body.GetProperty("match").ValueKind);
    }

    [Fact]
    public async Task Job_Answers_NotFoundForASlugNobodyHas()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev");

        var (status, _) = await FindAsync(reader, "frontend-dev");

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    /// <summary>
    /// A path segment longer than any slug can be is refused rather than looked up: the answer is
    /// known without asking the database, and rule 5 asks for the bound to be stated.
    /// </summary>
    [Fact]
    public async Task Job_Refuses_ASlugLongerThanOneCanBe()
    {
        var reader = await SeedUserAsync();

        var (status, _) = await FindAsync(reader, new string('a', Job.SlugMaxLength + 1));

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    /// <summary>
    /// Rule 3 on the detail route. Alice's score for a shared job is not in Bob's copy of it.
    /// </summary>
    [Fact]
    public async Task OneReadersScore_Is_InvisibleToAnother_OnTheJobPage()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var id = await SeedJobAsync("shared");

        await ScoreAsync(alice, id, 90);

        var (_, asBob) = await FindAsync(bob, "shared");

        Assert.Equal("shared", asBob.GetProperty("slug").GetString());
        Assert.Equal(JsonValueKind.Null, asBob.GetProperty("match").ValueKind);
    }

    [Fact]
    public async Task Job_Refuses_AnAnonymousCaller()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri("/jobs/backend-dev", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Jobs_Send_TheReadersOwnDecision()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("followed");
        await SeedJobAsync("untouched");

        await DecideAsync(reader, "followed", HttpMethod.Put, "tracking");

        var items = (await ListAsync(reader, ""))
            .GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("slug").GetString()!);

        Assert.True(items["followed"].GetProperty("interest").GetProperty("tracked").GetBoolean());
        Assert.False(items["untouched"].GetProperty("interest").GetProperty("tracked").GetBoolean());

        // Never null and never absent, so a card has one shape to read whatever the reader has
        // decided — including nothing.
        Assert.Equal(
            JsonValueKind.Null,
            items["untouched"].GetProperty("interest").GetProperty("trackedAt").ValueKind);
    }

    [Fact]
    public async Task Jobs_Leave_OutAHiddenJob_AndTakeItBackOnRequest()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("kept");
        await SeedJobAsync("hidden");

        await DecideAsync(reader, "hidden", HttpMethod.Put, "hidden");

        Assert.Equal(["kept"], Slugs(await ListAsync(reader, "")));
        Assert.Equal(2, (await ListAsync(reader, "?includeHidden=true")).GetProperty("total").GetInt32());
    }

    /// <summary>
    /// Hiding takes a job out of the list, which is where it was in the way. A link in a message or
    /// an open tab keeps working, and the page is where unhiding is offered.
    /// </summary>
    [Fact]
    public async Task Job_Stays_ReadableAfterBeingHidden()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("hidden");

        await DecideAsync(reader, "hidden", HttpMethod.Put, "hidden");

        var (status, body) = await FindAsync(reader, "hidden");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("interest").GetProperty("hidden").GetBoolean());
    }

    /// <summary>
    /// Hiding is forwarded to the provider, so the answer has to say whether that has happened
    /// yet. Without it a screen can only claim the decision landed everywhere, which is a lie
    /// about somebody else's system — and the Rebase panel is where they would see it.
    /// </summary>
    [Fact]
    public async Task Hiding_Answers_ThatTheProviderHasNotBeenToldYet()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("fresh");

        var (_, interest) = await DecideAsync(reader, "fresh", HttpMethod.Put, "hidden");

        Assert.Equal("Pending", interest.GetProperty("sync").GetString());
        Assert.Equal(JsonValueKind.Null, interest.GetProperty("syncFailure").ValueKind);
    }

    /// <summary>
    /// Following is forwarded too, so saving a job answers that the provider still has to be told.
    /// The two decisions share one response shape, which is what makes this worth asserting on its
    /// own: a stage that reported itself settled the moment it was written down would be claiming
    /// a delivery nobody had attempted.
    /// </summary>
    [Fact]
    public async Task Following_Answers_ThatThereIsSomethingToForward()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("fresh");

        var (_, interest) = await DecideAsync(reader, "fresh", HttpMethod.Put, "tracking");

        Assert.Equal("Pending", interest.GetProperty("sync").GetString());
        Assert.Equal(JsonValueKind.Null, interest.GetProperty("syncFailure").ValueKind);
    }

    [Theory]
    [InlineData("tracking", "tracked")]
    [InlineData("hidden", "hidden")]
    public async Task ADecision_Is_MadeByPutAndUndoneByDelete(string resource, string field)
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var (made, afterPut) = await DecideAsync(reader, "a", HttpMethod.Put, resource);
        var (undone, afterDelete) = await DecideAsync(reader, "a", HttpMethod.Delete, resource);

        Assert.Equal(HttpStatusCode.OK, made);
        Assert.True(afterPut.GetProperty(field).GetBoolean());

        Assert.Equal(HttpStatusCode.OK, undone);
        Assert.False(afterDelete.GetProperty(field).GetBoolean());
    }

    /// <summary>
    /// Idempotent, which is what lets a double click and a retried request be the same thing: the
    /// second call answers the same state and the same status.
    /// </summary>
    /// <remarks>
    /// Compared as raw text on purpose, and that is what caught the one thing this route could
    /// still have got wrong: the first answer came from the row in memory and the second from the
    /// row read back, so a timestamp with more precision than <c>timestamptz</c> keeps made the two
    /// differ in their last three digits. Asserting on the parsed booleans would have passed.
    /// </remarks>
    [Theory]
    [InlineData("tracking")]
    [InlineData("hidden")]
    public async Task Repeating_ADecision_Answers_TheSame(string resource)
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var (first, firstBody) = await DecideAsync(reader, "a", HttpMethod.Put, resource);
        var (second, secondBody) = await DecideAsync(reader, "a", HttpMethod.Put, resource);

        Assert.Equal(first, second);
        Assert.Equal(firstBody.GetRawText(), secondBody.GetRawText());
    }

    /// <summary>
    /// Every one of the four is state-changing, and without the filter each is reachable from
    /// another origin with the session cookie the browser attaches on its own — which here means
    /// somebody else's page hiding jobs from this reader's list. <c>docs/adr/0007</c>: a JSON
    /// endpoint needs the explicit filter, because <c>UseAntiforgery</c> alone enforces nothing.
    /// </summary>
    [Fact]
    public async Task TheDecisionRoutes_Refuse_ACallerWithNoAntiforgeryToken()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        using var factory = Host(reader);
        using var client = Client(factory);

        foreach (var (method, resource) in DecisionRoutes)
        {
            Assert.Equal(
                HttpStatusCode.BadRequest,
                await StatusOfAsync(client, method, resource));
        }

        // And nothing was written by any of them.
        using var context = Context(reader);
        Assert.Empty(await context.JobInterests.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>All four, so a test about them cannot cover three and look complete.</summary>
    private static readonly (HttpMethod Method, string Resource)[] DecisionRoutes =
    [
        (HttpMethod.Put, "tracking"),
        (HttpMethod.Delete, "tracking"),
        (HttpMethod.Put, "hidden"),
        (HttpMethod.Delete, "hidden"),
    ];

    private static async Task<HttpStatusCode> StatusOfAsync(
        HttpClient client,
        HttpMethod method,
        string resource)
    {
        using var request = new HttpRequestMessage(
            method,
            new Uri($"/jobs/a/{resource}", UriKind.Relative));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        return response.StatusCode;
    }

    [Fact]
    public async Task TheDecisionRoutes_Refuse_AnAnonymousCaller()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = Client(factory);

        foreach (var (method, resource) in DecisionRoutes)
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                await StatusOfAsync(client, method, resource));
        }
    }

    /// <summary>
    /// A well-formed slug the catalogue does not have is a 404 rather than a silent success: a typo
    /// must not look like a decision recorded.
    /// </summary>
    [Fact]
    public async Task ADecision_About_ASlugNobodyHas_IsNotFound()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var (status, _) = await DecideAsync(reader, "b", HttpMethod.Put, "hidden");

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task ADecision_Refuses_ASlugLongerThanOneCanBe()
    {
        var reader = await SeedUserAsync();

        var (status, _) = await DecideAsync(
            reader,
            new string('a', Job.SlugMaxLength + 1),
            HttpMethod.Put,
            "hidden");

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    /// <summary>
    /// Security rule 3 over HTTP on the write path: what Alice hid is still in Bob's list, and
    /// Bob's own decision about the same job is his.
    /// </summary>
    [Fact]
    public async Task OneReadersDecision_Is_InvisibleToAnother()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SeedJobAsync("shared");

        await DecideAsync(alice, "shared", HttpMethod.Put, "hidden");

        var item = (await ListAsync(bob, "")).GetProperty("items").EnumerateArray().Single();

        Assert.Equal("shared", item.GetProperty("slug").GetString());
        Assert.False(item.GetProperty("interest").GetProperty("hidden").GetBoolean());
    }

    /// <summary>
    /// One decision through HTTP, with the antiforgery pair a real page holds by the time it acts.
    /// </summary>
    private async Task<(HttpStatusCode Status, JsonElement Interest)> DecideAsync(
        Guid reader,
        string slug,
        HttpMethod method,
        string resource)
    {
        using var factory = Host(reader);
        using var client = await SignedInClientAsync(factory);

        using var request = new HttpRequestMessage(
            method,
            new Uri($"/jobs/{slug}/{resource}", UriKind.Relative));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return (
            response.StatusCode,
            text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>
    /// A client holding a matching antiforgery pair: the cookie rides on the handler, the request
    /// token goes in the header the filter reads.
    /// </summary>
    private static async Task<HttpClient> SignedInClientAsync(VagaLumiApiFactory factory)
    {
        var client = Client(factory);

        using var issued = await client.GetAsync(
            new Uri("/auth/antiforgery", UriKind.Relative),
            TestContext.Current.CancellationToken);

        issued.EnsureSuccessStatusCode();

        var body = await issued.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        client.DefaultRequestHeaders.Add(
            "X-CSRF-TOKEN",
            JsonDocument.Parse(body).RootElement.GetProperty("token").GetString());

        return client;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> FindAsync(Guid reader, string slug)
    {
        using var factory = Host(reader);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri($"/jobs/{slug}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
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
        DateTimeOffset? closedAt = null,
        string? description = null)
    {
        var job = Job.FromCatalog(
            new CatalogJob
            {
                Slug = slug,
                Title = $"Job {slug}",
                Skills = skills ?? [],
                Seniority = seniority,
                ClosedAt = closedAt,
                DescriptionMarkdown = description,
            },
            Now);

        using var context = Context(null);
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }
}
