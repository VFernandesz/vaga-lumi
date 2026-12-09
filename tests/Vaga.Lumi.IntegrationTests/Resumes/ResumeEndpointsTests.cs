using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Resumes;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Resumes;

/// <summary>
/// The HTTP half of the base résumé: what a submitted one becomes, what a bad one becomes, what
/// the history reads like, and who can see it.
/// </summary>
/// <remarks>
/// Against a real database, because the point of a save is the row it leaves behind — and because
/// the version number and the canonical skill spellings in the response come from that row rather
/// than from the request.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ResumeEndpointsTests : IAsyncLifetime
{
    private static readonly Uri Route = new("/me/resume", UriKind.Relative);
    private static readonly Uri Versions = new("/me/resume/versions", UriKind.Relative);

    // Hoisted out of the request bodies below to satisfy CA1861, which objects to a constant array
    // built again on every call.
    private static readonly string[] CSharpAndPostgres = ["C#", "postgres"];

    private static readonly string[] PostgresTwice = ["Postgres", "postgre sql"];

    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;

    public ResumeEndpointsTests(PostgresFixture postgres)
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
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// A 404 rather than an empty document, unlike the profile. A résumé with no name is not a
    /// shape this model can hold, so there is no honest empty one to answer with — and the screen
    /// has to tell "nothing saved yet" from "saved and blank", which is unreachable.
    /// </summary>
    [Fact]
    public async Task Get_Answers_NotFound_BeforeTheFirstSave()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = Client(factory);

        using var response = await client.GetAsync(Route, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var body = await ReadAsync(response);

        Assert.Contains(
            "résumé",
            body.GetProperty("title").GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_History_IsEmpty_BeforeTheFirstSave()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = Client(factory);

        using var response = await client.GetAsync(Versions, TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        var body = await ReadAsync(response);

        Assert.Equal(0, body.GetProperty("total").GetInt32());
        Assert.Empty(body.GetProperty("versions").EnumerateArray());
        Assert.Equal(ResumeHistoryQuery.DefaultPageSize, body.GetProperty("pageSize").GetInt32());
    }

    /// <summary>
    /// The response is where the caller learns how the server read what it sent: <c>postgres</c>
    /// went in, the key <c>postgresql</c> and the name <c>PostgreSQL</c> come back, and the version
    /// number is the server's to assign.
    /// </summary>
    [Fact]
    public async Task Put_Stores_TheResume_AndAnswersWithTheVersion()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var response = await SaveAsync(client, Resume());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await ReadAsync(response);

        Assert.Equal(1, body.GetProperty("version").GetInt32());
        Assert.True(body.GetProperty("isCurrent").GetBoolean());
        Assert.Equal("Ana Souza", body.GetProperty("header").GetProperty("fullName").GetString());
        Assert.Equal(
            JsonValueKind.Null,
            body.GetProperty("header").GetProperty("phone").ValueKind);

        var job = body.GetProperty("experience").EnumerateArray().Single();

        Assert.Equal("Acme", job.GetProperty("company").GetString());
        Assert.Equal("2024-03", job.GetProperty("start").GetString());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("end").ValueKind);

        var bullet = job.GetProperty("bullets").EnumerateArray().First();

        Assert.Equal("Migrei o monólito", bullet.GetProperty("text").GetString());
        Assert.Equal(
            ["csharp", "postgresql"],
            bullet.GetProperty("skills").EnumerateArray().Select(skill => skill.GetString()));

        var skills = body.GetProperty("skills").EnumerateArray().ToArray();

        Assert.Equal("postgresql", skills[1].GetProperty("key").GetString());
        Assert.Equal("PostgreSQL", skills[1].GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Get_Reads_BackWhatWasSaved()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var writer = await SignedInClientAsync(factory);

        using (var saved = await SaveAsync(writer, Resume()))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        using var reader = Client(factory);
        using var response = await reader.GetAsync(Route, TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        var body = await ReadAsync(response);

        Assert.Equal(1, body.GetProperty("version").GetInt32());
        Assert.Equal("Ana Souza", body.GetProperty("header").GetProperty("fullName").GetString());
        Assert.Equal(
            "Ciência da Computação",
            body.GetProperty("education").EnumerateArray().Single().GetProperty("course").GetString());
    }

    /// <summary>
    /// A re-sent save is not an error and not a version: 200 with the version it already was. A
    /// screen that submits without editing must not fill the history.
    /// </summary>
    [Fact]
    public async Task Put_Repeated_Answers_TheSameVersion()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using (var first = await SaveAsync(client, Resume()))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using var repeat = await SaveAsync(client, Resume());

        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(1, (await ReadAsync(repeat)).GetProperty("version").GetInt32());
        Assert.Equal(1, await CountAsync(user));
    }

    /// <summary>
    /// An edit is a new version, the old one stays readable at its number, and the history lists
    /// both newest first with only the top one current.
    /// </summary>
    [Fact]
    public async Task An_Edit_Adds_AVersion_AndLeaves_ThePreviousOneReadable()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using (var first = await SaveAsync(client, Resume()))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using (var second = await SaveAsync(client, Resume("Ana Souza Lima")))
        {
            Assert.Equal(2, (await ReadAsync(second)).GetProperty("version").GetInt32());
        }

        var history = await GetAsync(client, Versions);

        Assert.Equal(2, history.GetProperty("total").GetInt32());
        Assert.Collection(
            history.GetProperty("versions").EnumerateArray().ToArray(),
            version =>
            {
                Assert.Equal(2, version.GetProperty("version").GetInt32());
                Assert.True(version.GetProperty("isCurrent").GetBoolean());
                Assert.Equal("Ana Souza Lima", version.GetProperty("fullName").GetString());
                Assert.Equal(1, version.GetProperty("experienceCount").GetInt32());
                Assert.Equal(2, version.GetProperty("skillCount").GetInt32());
            },
            version =>
            {
                Assert.Equal(1, version.GetProperty("version").GetInt32());
                Assert.False(version.GetProperty("isCurrent").GetBoolean());
                Assert.Equal("Ana Souza", version.GetProperty("fullName").GetString());
            });

        var old = await GetAsync(client, Version(1));

        Assert.Equal("Ana Souza", old.GetProperty("header").GetProperty("fullName").GetString());
        Assert.False(old.GetProperty("isCurrent").GetBoolean());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    [InlineData(99)]
    public async Task A_VersionThatDoesNotExist_Is_NotFound(int version)
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using (var saved = await SaveAsync(client, Resume()))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        using var response = await client.GetAsync(
            Version(version),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Every one of these is a value the domain would throw on, so each has to be a 400 instead —
    /// and nothing may reach the table, because a half-read résumé is worse than a refused one.
    /// </summary>
    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"header":{"fullName":"   "}}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"experience":[{"company":"Acme","role":"Dev","start":"2024-3"}]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"experience":[{"company":"Acme","role":"Dev","start":"03/2024"}]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"experience":[{"company":"Acme","role":"Dev","start":"2024-06","end":"2024-03"}]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"experience":[{"company":"","role":"Dev","start":"2024-03"}]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"experience":[null]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"experience":[{"company":"Acme","role":"Dev","start":"2024-03","bullets":[{"text":""}]}]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"experience":[{"company":"Acme","role":"Dev","start":"2024-03","bullets":[{"text":"ok","skills":["   "]}]}]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"education":[{"institution":"UFRJ","course":"CC","start":"2018-12","end":"2014-02"}]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"skills":["Postgres","PostgreSQL"]}""")]
    [InlineData("""{"header":{"fullName":"Ana"},"skills":[null]}""")]
    public async Task Put_Refuses_AValueTheDomainWouldThrowOn(string json)
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PutAsync(
            Route,
            content,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountAsync(user));
    }

    /// <summary>
    /// The message names both spellings. Nobody can see why two different words are one skill
    /// unless they are told which two.
    /// </summary>
    [Fact]
    public async Task Put_Refuses_TwoSpellingsOfOneSkill_ByName()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var response = await SaveAsync(client, new
        {
            header = new { fullName = "Ana" },
            skills = PostgresTwice,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("Postgres", body, StringComparison.Ordinal);
        Assert.Contains("postgresql", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Put_Refuses_MoreExperienceThanTheLimit()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        var experience = Enumerable.Range(0, 26)
            .Select(index => new { company = $"Acme {index}", role = "Dev", start = "2024-03" })
            .ToArray();

        using var response = await SaveAsync(client, new
        {
            header = new { fullName = "Ana" },
            experience,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountAsync(user));
    }

    /// <summary>
    /// A page nobody can serve is a 400 naming the field, not a silent fall back to page one
    /// (security rule 5).
    /// </summary>
    [Theory]
    [InlineData("?page=0")]
    [InlineData("?page=501")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=51")]
    public async Task The_History_Refuses_APageItCannotServe(string query)
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri($"/me/resume/versions{query}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Writing carries the antiforgery filter; reading does not, because the page fetches the
    /// résumé before it has a token and requiring one would be a chicken and egg
    /// (<c>docs/adr/0007</c>).
    /// </summary>
    [Fact]
    public async Task Put_Refuses_ACallerWithNoAntiforgeryToken()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = Client(factory);

        using var response = await SaveAsync(client, Resume());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountAsync(user));
    }

    [Fact]
    public async Task Every_Route_Refuses_AnAnonymousCaller()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = Client(factory);

        using var current = await client.GetAsync(Route, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, current.StatusCode);

        using var history = await client.GetAsync(Versions, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, history.StatusCode);

        using var one = await client.GetAsync(Version(1), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, one.StatusCode);

        using var save = await SaveAsync(client, Resume());
        Assert.Equal(HttpStatusCode.Unauthorized, save.StatusCode);
    }

    /// <summary>
    /// Security rule 3 over HTTP: the routes read the caller's own history and nobody else's, with
    /// no id in the request to get wrong. The version number is the one thing a caller does supply,
    /// and it is per user — so asking for the other person's version 1 finds nothing rather than
    /// theirs.
    /// </summary>
    [Fact]
    public async Task OneUsersResume_Is_InvisibleToAnother()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();

        using var ownerHost = Host(owner);
        using var ownerClient = await SignedInClientAsync(ownerHost);

        using (var saved = await SaveAsync(ownerClient, Resume()))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        using var otherHost = Host(other);
        using var otherClient = Client(otherHost);

        using var current = await otherClient.GetAsync(Route, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, current.StatusCode);

        using var one = await otherClient.GetAsync(Version(1), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, one.StatusCode);

        var history = await GetAsync(otherClient, Versions);

        Assert.Equal(0, history.GetProperty("total").GetInt32());
    }

    /// <summary>
    /// And a write cannot reach across: the other person's first save is version 1 of their own
    /// history, while the owner's stays where it was.
    /// </summary>
    [Fact]
    public async Task Another_UsersSave_Starts_TheirOwnHistory()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();

        using var ownerHost = Host(owner);
        using var ownerClient = await SignedInClientAsync(ownerHost);

        using (var first = await SaveAsync(ownerClient, Resume()))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using (var second = await SaveAsync(ownerClient, Resume("Ana Souza Lima")))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        }

        using var otherHost = Host(other);
        using var otherClient = await SignedInClientAsync(otherHost);

        using var theirs = await SaveAsync(otherClient, Resume("Bruno Dias"));

        Assert.Equal(1, (await ReadAsync(theirs)).GetProperty("version").GetInt32());
        Assert.Equal(2, await CountAsync(owner));
        Assert.Equal(1, await CountAsync(other));

        var mine = await GetAsync(ownerClient, Route);

        Assert.Equal(2, mine.GetProperty("version").GetInt32());
        Assert.Equal("Ana Souza Lima", mine.GetProperty("header").GetProperty("fullName").GetString());
    }

    private static Uri Version(int version) =>
        new($"/me/resume/versions/{version}", UriKind.Relative);

    /// <summary>A whole résumé as a screen would submit it.</summary>
    private static object Resume(string name = "Ana Souza") => new
    {
        header = new
        {
            fullName = name,
            headline = "Backend developer",
            location = "Rio de Janeiro",
            email = "ana@example.com",
        },
        summary = "Backend em .NET",
        experience = new[]
        {
            new
            {
                company = "Acme",
                role = "Desenvolvedora",
                start = "2024-03",
                bullets = new[]
                {
                    new { text = "Migrei o monólito", skills = CSharpAndPostgres },
                },
            },
        },
        education = new[]
        {
            new
            {
                institution = "UFRJ",
                course = "Ciência da Computação",
                start = "2014-02",
                end = "2018-12",
            },
        },
        skills = CSharpAndPostgres,
    };

    private VagaLumiApiFactory Host(Guid user) => new(_connectionString, signedInAs: user);

    private AppDbContext Context(Guid? user) => new(_options, new TestCurrentUser { Id = user });

    private async Task<int> CountAsync(Guid user)
    {
        using var context = Context(user);

        return await context.ResumeVersions.CountAsync(TestContext.Current.CancellationToken);
    }

    private static HttpClient Client(VagaLumiApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>
    /// A client holding a matching antiforgery pair, which is what a real page has by the time it
    /// saves: the cookie rides along on the handler, the request token goes in the header.
    /// </summary>
    private static async Task<HttpClient> SignedInClientAsync(VagaLumiApiFactory factory)
    {
        var client = Client(factory);

        using var issued = await client.GetAsync(
            new Uri("/auth/antiforgery", UriKind.Relative),
            TestContext.Current.CancellationToken);

        issued.EnsureSuccessStatusCode();

        var body = await issued.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var token = JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();

        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);

        return client;
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, object body) =>
        client.PutAsJsonAsync(Route, body, TestContext.Current.CancellationToken);

    private static async Task<JsonElement> GetAsync(HttpClient client, Uri route)
    {
        using var response = await client.GetAsync(route, TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        return await ReadAsync(response);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", DateTimeOffset.UtcNow);

        using var context = Context(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }
}
