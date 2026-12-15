using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Pipeline;

/// <summary>
/// The HTTP half of the pipeline: what a move becomes, what a bad one becomes, and what a reader
/// is allowed to see of somebody else's job search.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PipelineEndpointsTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;

    public PipelineEndpointsTests(PostgresFixture postgres)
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

        await context.JobInterestEvents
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

    /// <summary>
    /// Every stage is a column even when it holds nothing. "Nenhuma oferta" is information, and a
    /// board whose columns come and go as processes move is one nobody learns the shape of.
    /// </summary>
    [Fact]
    public async Task The_BoardHas_EveryStageIncludingTheEmptyOnes()
    {
        var reader = await SeedUserAsync();

        var board = await BoardAsync(reader);

        Assert.Equal(0, board.GetProperty("total").GetInt32());
        Assert.False(board.GetProperty("truncated").GetBoolean());
        Assert.Equal(
            ["Saved", "Applied", "InProcess", "Offer", "Closed"],
            board.GetProperty("columns").EnumerateArray()
                .Select(column => column.GetProperty("stage").GetString()));
    }

    [Fact]
    public async Task The_BoardGroups_EachProcessIntoItsColumn()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");
        await SeedJobAsync("b");

        await MoveAsync(reader, "a", new { stage = "Applied" });
        await MoveAsync(reader, "b", new { stage = "Offer" });

        var board = await BoardAsync(reader);

        Assert.Equal(2, board.GetProperty("total").GetInt32());
        Assert.Equal(2, board.GetProperty("shown").GetInt32());
        Assert.Equal(["a"], SlugsIn(board, "Applied"));
        Assert.Equal(["b"], SlugsIn(board, "Offer"));
        Assert.Empty(SlugsIn(board, "Saved"));
    }

    /// <summary>
    /// A live column is a queue: the application nobody has answered for three weeks is the one
    /// worth a nudge, so it is on top.
    /// </summary>
    [Fact]
    public async Task A_LiveColumnReads_OldestFirst()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("recent");
        await SeedJobAsync("stale");

        await MoveAsync(reader, "recent", new { stage = "Applied", occurredAt = Now.AddDays(-2) });
        await MoveAsync(reader, "stale", new { stage = "Applied", occurredAt = Now.AddDays(-30) });

        Assert.Equal(["stale", "recent"], SlugsIn(await BoardAsync(reader), "Applied"));
    }

    /// <summary>The closed column is a log, where the useful end is the recent one.</summary>
    [Fact]
    public async Task The_ClosedColumnReads_NewestFirst()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("old");
        await SeedJobAsync("new");

        await MoveAsync(reader, "old", new { stage = "Closed", occurredAt = Now.AddDays(-30) });
        await MoveAsync(reader, "new", new { stage = "Closed", occurredAt = Now.AddDays(-2) });

        Assert.Equal(["new", "old"], SlugsIn(await BoardAsync(reader), "Closed"));
    }

    /// <summary>
    /// The board is one person's whole job search laid out, which makes it the screen where a
    /// leak would be least obvious and most complete.
    /// </summary>
    [Fact]
    public async Task The_BoardShows_NobodyElsesProcesses()
    {
        var mine = await SeedUserAsync();
        var theirs = await SeedUserAsync();
        await SeedJobAsync("shared");

        await MoveAsync(theirs, "shared", new { stage = "Offer" });

        var board = await BoardAsync(mine);

        Assert.Equal(0, board.GetProperty("total").GetInt32());
        Assert.Empty(SlugsIn(board, "Offer"));
    }

    [Fact]
    public async Task The_BoardRefuses_ACallerWithNoSession()
    {
        using var factory = new VagaLumiApiFactory(_connectionString);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri("/pipeline", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_MoveAnswers_WithTheStateItLeftBehind()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var (status, body) = await MoveAsync(
            reader, "a", new { stage = "InProcess", note = "técnica marcada" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("tracked").GetBoolean());
        Assert.Equal("InProcess", body.GetProperty("stage").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("outcome").ValueKind);
    }

    [Fact]
    public async Task Closing_AProcess_CarriesHowItEnded()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var (_, body) = await MoveAsync(
            reader, "a", new { stage = "Closed", outcome = "NoReply" });

        Assert.Equal("Closed", body.GetProperty("stage").GetString());
        Assert.Equal("NoReply", body.GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData("{}", "Stage")]
    [InlineData("""{"stage":"Interviewing"}""", "Stage")]
    [InlineData("""{"stage":"Closed","outcome":"Ghosted"}""", "Outcome")]
    [InlineData("""{"stage":"Applied","outcome":"NoReply"}""", "Outcome")]
    [InlineData("""{"stage":"Applied","occurredAt":"1990-01-01T00:00:00Z"}""", "OccurredAt")]
    public async Task A_MoveIsRefused_WithTheFieldNamed(string json, string field)
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var (status, body) = await SendAsync(reader, HttpMethod.Put, "/jobs/a/stage", json);

        Assert.Equal(HttpStatusCode.BadRequest, status);

        // The field is named in the refusal, which is the whole point of validating rather than
        // letting the domain throw: "something was wrong" is not an answer a form can act on.
        Assert.Contains(field, body.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_MoveOnASlugNobodyHas_IsNotFound()
    {
        var reader = await SeedUserAsync();

        var (status, _) = await MoveAsync(reader, "ghost", new { stage = "Saved" });

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task A_NoteIsWritten_AndComesBackOnTheJobPage()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");
        await MoveAsync(reader, "a", new { stage = "Applied" });

        var (status, written) = await SendAsync(
            reader,
            HttpMethod.Post,
            "/jobs/a/events",
            """{"kind":"Interview","note":"conversa com o time"}""");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Interview", written.GetProperty("kind").GetString());

        var events = (await JobAsync(reader, "a")).GetProperty("events").EnumerateArray().ToList();

        // Newest first, and the stage change that put it on the board is still there under it.
        Assert.Equal(["Interview", "StageChange"], events.Select(e => e.GetProperty("kind").GetString()));
        Assert.Equal("conversa com o time", events[0].GetProperty("note").GetString());
        Assert.Equal("Applied", events[1].GetProperty("toStage").GetString());
    }

    /// <summary>
    /// The job exists and the note does not fit it yet. A 409 and not a 404, so a client can tell
    /// "no such job" from "save it first".
    /// </summary>
    [Fact]
    public async Task A_NoteAboutAJobNotOnTheBoard_IsAConflict()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var (status, _) = await SendAsync(
            reader, HttpMethod.Post, "/jobs/a/events", """{"note":"oi"}""");

        Assert.Equal(HttpStatusCode.Conflict, status);
    }

    [Theory]
    [InlineData("""{"note":""}""")]
    [InlineData("""{"note":"oi","kind":"StageChange"}""")]
    [InlineData("""{"note":"oi","kind":"Shouting"}""")]
    public async Task A_NoteIsRefused_WhenItIsNotOne(string json)
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");
        await MoveAsync(reader, "a", new { stage = "Applied" });

        var (status, _) = await SendAsync(reader, HttpMethod.Post, "/jobs/a/events", json);

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    /// <summary>
    /// Both routes are state-changing, so both need the explicit filter: <c>UseAntiforgery</c>
    /// alone enforces nothing on a JSON endpoint (<c>docs/adr/0007</c>). Without it, somebody
    /// else's page could move this reader's processes with the cookie the browser attaches by
    /// itself.
    /// </summary>
    [Fact]
    public async Task The_WriteRoutesRefuse_ACallerWithNoAntiforgeryToken()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        using var factory = Host(reader);
        using var client = Client(factory);

        foreach (var (method, path, json) in new[]
        {
            (HttpMethod.Put, "/jobs/a/stage", """{"stage":"Applied"}"""),
            (HttpMethod.Post, "/jobs/a/events", """{"note":"oi"}"""),
        })
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
            {
                Content = JsonContent.Create(JsonDocument.Parse(json).RootElement),
            };
            using var response = await client.SendAsync(
                request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var context = Context(reader);

        Assert.Empty(await context.JobInterests.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The history is the thing the provider's own "stop following" destroys, so losing it to a
    /// misclick here would be the same mistake with a different button.
    /// </summary>
    [Fact]
    public async Task Leaving_TheBoard_KeepsTheHistory()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");
        await MoveAsync(reader, "a", new { stage = "Applied" });

        using var factory = Host(reader);
        using var client = await SignedInClientAsync(factory);
        using var removed = await client.DeleteAsync(
            new Uri("/jobs/a/tracking", UriKind.Relative), TestContext.Current.CancellationToken);

        removed.EnsureSuccessStatusCode();

        var job = await JobAsync(reader, "a");

        Assert.False(job.GetProperty("interest").GetProperty("tracked").GetBoolean());
        Assert.Equal(
            JsonValueKind.Null, job.GetProperty("interest").GetProperty("stage").ValueKind);
        Assert.Equal(2, job.GetProperty("events").GetArrayLength());
    }

    private static IEnumerable<string?> SlugsIn(JsonElement board, string stage) =>
        board.GetProperty("columns").EnumerateArray()
            .Single(column => column.GetProperty("stage").GetString() == stage)
            .GetProperty("cards").EnumerateArray()
            .Select(card => card.GetProperty("slug").GetString());

    private async Task<JsonElement> BoardAsync(Guid reader)
    {
        using var factory = Host(reader);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri("/pipeline", UriKind.Relative), TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        return Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private async Task<JsonElement> JobAsync(Guid reader, string slug)
    {
        using var factory = Host(reader);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri($"/jobs/{slug}", UriKind.Relative), TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        return Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> MoveAsync(
        Guid reader,
        string slug,
        object body) =>
        SendAsync(reader, HttpMethod.Put, $"/jobs/{slug}/stage", JsonSerializer.Serialize(body));

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        Guid reader,
        HttpMethod method,
        string path,
        string json)
    {
        using var factory = Host(reader);
        using var client = await SignedInClientAsync(factory);

        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
        {
            Content = JsonContent.Create(JsonDocument.Parse(json).RootElement),
        };
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        return (
            response.StatusCode,
            Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
    }

    private static JsonElement Parse(string text) =>
        text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();

    private VagaLumiApiFactory Host(Guid user) => new(_connectionString, signedInAs: user);

    private static HttpClient Client(VagaLumiApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>A client holding a matching antiforgery pair, as a real page does.</summary>
    private static async Task<HttpClient> SignedInClientAsync(VagaLumiApiFactory factory)
    {
        var client = Client(factory);

        using var issued = await client.GetAsync(
            new Uri("/auth/antiforgery", UriKind.Relative), TestContext.Current.CancellationToken);

        issued.EnsureSuccessStatusCode();

        var body = await issued.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        client.DefaultRequestHeaders.Add(
            "X-CSRF-TOKEN",
            JsonDocument.Parse(body).RootElement.GetProperty("token").GetString());

        return client;
    }

    private AppDbContext Context(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"reader-{suffix}@example.com", $"gh-{suffix}", Now);

        using var context = Context(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    private async Task<Guid> SeedJobAsync(string slug)
    {
        var job = Job.FromCatalog(new CatalogJob { Slug = slug, Title = $"Job {slug}" }, Now);

        using var context = Context(null);
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }
}
