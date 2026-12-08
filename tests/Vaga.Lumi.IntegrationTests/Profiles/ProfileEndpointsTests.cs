using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Profiles;

/// <summary>
/// The HTTP half of the profile: what a submitted profile becomes, what a bad one becomes, and what
/// comes back.
/// </summary>
/// <remarks>
/// Against a real database, because the point of a save is the row it leaves behind — and because
/// the canonical spelling in the response is read back from that row rather than echoed.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ProfileEndpointsTests : IAsyncLifetime
{
    private static readonly Uri Route = new("/me/profile", UriKind.Relative);

    // Hoisted out of the request bodies below to satisfy CA1861, which objects to a constant array
    // built again on every call.
    private static readonly string[] PjAndEor = ["Pj", "Eor"];

    private static readonly string[] OnlyPj = ["Pj"];

    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;

    public ProfileEndpointsTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _connectionString = postgres.ConnectionString;
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_connectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = new AppDbContext(_options, new TestCurrentUser());
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// One shape for "nothing filled in yet", so the screen does not need a second branch for a
    /// 404 that would mean the same thing.
    /// </summary>
    [Fact]
    public async Task Get_Answers_AnEmptyProfile_BeforeAnythingIsSaved()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = Client(factory);

        var body = await ReadProfileAsync(client);

        Assert.Equal(JsonValueKind.Null, body.GetProperty("targetSeniority").ValueKind);
        Assert.Empty(body.GetProperty("skills").EnumerateArray());
        Assert.Empty(body.GetProperty("preferredHiringModels").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("updatedAt").ValueKind);
    }

    /// <summary>
    /// The response is where the caller learns how the server spelled things: <c>postgres</c> went
    /// in, <c>PostgreSQL</c> and the key <c>postgresql</c> come back. A 204 would leave the screen
    /// showing text the server has already rewritten.
    /// </summary>
    [Fact]
    public async Task Put_Stores_TheProfile_AndAnswersWithTheCanonicalSpelling()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var response = await SaveAsync(client, new
        {
            targetSeniority = "Mid",
            preferredHiringModels = PjAndEor,
            // object[], and the second entry simply omits the years: the field is optional on the
            // wire, and a body that leaves it out is the one a form with an empty box sends.
            skills = new object[]
            {
                new { name = "  postgres ", weight = 4, years = 6 },
                new { name = "Gleam", weight = 1 },
            },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await ReadAsync(response);
        var skills = body.GetProperty("skills").EnumerateArray().ToArray();

        Assert.Equal("Mid", body.GetProperty("targetSeniority").GetString());
        Assert.Equal(["Pj", "Eor"], body.GetProperty("preferredHiringModels")
            .EnumerateArray()
            .Select(model => model.GetString()));

        Assert.Equal("postgresql", skills[0].GetProperty("key").GetString());
        Assert.Equal("PostgreSQL", skills[0].GetProperty("name").GetString());
        Assert.Equal(4, skills[0].GetProperty("weight").GetInt32());
        Assert.Equal(6, skills[0].GetProperty("years").GetInt32());

        // Unknown to the vocabulary, so it keeps the spelling it was given.
        Assert.Equal("gleam", skills[1].GetProperty("key").GetString());
        Assert.Equal("Gleam", skills[1].GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, skills[1].GetProperty("years").ValueKind);

        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("updatedAt").ValueKind);
    }

    [Fact]
    public async Task Get_Reads_BackWhatWasSaved()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var writer = await SignedInClientAsync(factory);

        using var saved = await SaveAsync(writer, new
        {
            targetSeniority = "Senior",
            skills = new[] { new { name = "C#", weight = 5, years = 8 } },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var reader = Client(factory);
        var body = await ReadProfileAsync(reader);
        var skill = body.GetProperty("skills").EnumerateArray().Single();

        Assert.Equal("Senior", body.GetProperty("targetSeniority").GetString());
        Assert.Equal("csharp", skill.GetProperty("key").GetString());
        Assert.Equal("C#", skill.GetProperty("name").GetString());
    }

    /// <summary>
    /// The body is the whole profile, so what it leaves out is gone. A partial update would have to
    /// guess, and guessing wrong deletes what somebody typed.
    /// </summary>
    [Fact]
    public async Task Put_Replaces_TheWholeProfile()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var first = await SaveAsync(client, new
        {
            targetSeniority = "Mid",
            preferredHiringModels = OnlyPj,
            skills = new[] { new { name = "C#", weight = 5, years = 8 } },
        });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var second = await SaveAsync(client, new
        {
            skills = new[] { new { name = "Go", weight = 2 } },
        });

        var body = await ReadAsync(second);

        Assert.Equal(JsonValueKind.Null, body.GetProperty("targetSeniority").ValueKind);
        Assert.Empty(body.GetProperty("preferredHiringModels").EnumerateArray());
        Assert.Equal("go", body.GetProperty("skills").EnumerateArray().Single()
            .GetProperty("key").GetString());
    }

    /// <summary>
    /// A 400 rather than the 500 the domain's own refusal would produce, and a message naming both
    /// spellings — the person cannot see why two different words are one skill unless told.
    /// </summary>
    [Fact]
    public async Task Put_Refuses_TwoSpellingsOfOneSkill()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var response = await SaveAsync(client, new
        {
            skills = new[]
            {
                new { name = "Postgres", weight = 3 },
                new { name = "PostgreSQL", weight = 5 },
            },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("Postgres", body, StringComparison.Ordinal);
        Assert.Contains("postgresql", body, StringComparison.Ordinal);

        using var context = Context(user);
        Assert.Empty(await context.Profiles.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Every one of these is a value the domain would throw on, so each has to be a 400 instead.
    /// The numeric forms matter most: <c>Enum.TryParse</c> accepts any number, so without the
    /// defined check <c>"99"</c> would arrive as a seniority nobody has.
    /// </summary>
    [Theory]
    [InlineData("""{"skills":[{"name":"C#","weight":0}]}""")]
    [InlineData("""{"skills":[{"name":"C#","weight":6}]}""")]
    [InlineData("""{"skills":[{"name":"C#","weight":3,"years":61}]}""")]
    [InlineData("""{"skills":[{"name":"C#","weight":3,"years":-1}]}""")]
    [InlineData("""{"skills":[{"name":"   ","weight":3}]}""")]
    [InlineData("""{"targetSeniority":"Arquiteto"}""")]
    [InlineData("""{"targetSeniority":"99"}""")]
    [InlineData("""{"preferredHiringModels":["Freelance"]}""")]
    public async Task Put_Refuses_AValueTheDomainWouldThrowOn(string json)
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PutAsync(Route, content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var context = Context(user);
        Assert.Empty(await context.Profiles.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Put_Refuses_MoreSkillsThanTheLimit()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        var skills = Enumerable.Range(0, 101)
            .Select(index => new { name = $"skill-{index}", weight = 3 })
            .ToArray();

        using var response = await SaveAsync(client, new { skills });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Writing carries the antiforgery filter; reading does not, because the page fetches the
    /// profile before it has a token and requiring one would be a chicken and egg.
    /// </summary>
    [Fact]
    public async Task Put_Refuses_ACallerWithNoAntiforgeryToken()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user);
        using var client = Client(factory);

        using var response = await SaveAsync(client, new
        {
            skills = new[] { new { name = "C#", weight = 3 } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var context = Context(user);
        Assert.Empty(await context.Profiles.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BothRoutes_Refuse_AnAnonymousCaller()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = Client(factory);

        using var read = await client.GetAsync(Route, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);

        using var write = await SaveAsync(client, new { skills = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
    }

    /// <summary>
    /// Security rule 3 over HTTP: the route reads the caller's own profile and nobody else's, with
    /// no id in the request to get wrong.
    /// </summary>
    [Fact]
    public async Task OneUsersProfile_Is_InvisibleToAnother()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();

        using var ownerHost = Host(owner);
        using var ownerClient = await SignedInClientAsync(ownerHost);

        using var saved = await SaveAsync(ownerClient, new
        {
            skills = new[] { new { name = "C#", weight = 5, years = 8 } },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var otherHost = Host(other);
        using var otherClient = Client(otherHost);
        var body = await ReadProfileAsync(otherClient);

        Assert.Empty(body.GetProperty("skills").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("updatedAt").ValueKind);
    }

    /// <summary>
    /// Saving a profile rescores the catalogue in the same request.
    /// </summary>
    /// <remarks>
    /// The screen the next phase item builds reads these rows to sort the job list. Left to the
    /// twice-daily sync, the list right after onboarding would be sorted by a profile that no
    /// longer exists — the kind of wrong that looks like a working system.
    /// </remarks>
    [Fact]
    public async Task Save_Scores_TheCatalogueAgainstTheSavedProfile()
    {
        var user = await SeedUserAsync();
        var job = await SeedJobAsync("C#");

        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var saved = await SaveAsync(client, new
        {
            skills = new[] { new { name = "csharp", weight = 5 } },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var context = Context(user);
        var match = await context.JobMatches
            .SingleAsync(entry => entry.JobId == job, TestContext.Current.CancellationToken);

        Assert.Equal(100, match.SkillsScore);
        Assert.Equal(["csharp"], match.Matched.Select(skill => skill.Key.Value));
    }

    /// <summary>
    /// A save that changes nothing does not touch the scores either. The same property the profile
    /// row has, for the same reason: a screen that submits without an edit should leave no trace.
    /// </summary>
    [Fact]
    public async Task Save_Leaves_TheScoresAloneWhenTheProfileDidNotChange()
    {
        var user = await SeedUserAsync();
        var job = await SeedJobAsync("C#");

        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        var body = new { skills = new[] { new { name = "csharp", weight = 5 } } };

        using (var first = await SaveAsync(client, body))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        DateTimeOffset computedAt;

        using (var context = Context(user))
        {
            computedAt = await context.JobMatches
                .Where(entry => entry.JobId == job)
                .Select(entry => entry.ComputedAt)
                .SingleAsync(TestContext.Current.CancellationToken);
        }

        using (var second = await SaveAsync(client, body))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        }

        using var after = Context(user);
        var match = await after.JobMatches
            .SingleAsync(entry => entry.JobId == job, TestContext.Current.CancellationToken);

        Assert.Equal(computedAt, match.ComputedAt);
    }

    /// <summary>
    /// A job in the shared catalogue, so a save has something to score. The slug is unique per test
    /// because the catalogue is shared by every class using this container.
    /// </summary>
    private async Task<Guid> SeedJobAsync(string skill)
    {
        var job = Job.FromCatalog(
            new CatalogJob
            {
                Slug = $"profile-scored-{Guid.NewGuid():N}",
                Title = "A job",
                Skills = [skill],
            },
            DateTimeOffset.UtcNow);

        using var context = new AppDbContext(_options, new TestCurrentUser());
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }

    private VagaLumiApiFactory Host(Guid user) => new(_connectionString, signedInAs: user);

    private AppDbContext Context(Guid user) => new(_options, new TestCurrentUser { Id = user });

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

    private static async Task<JsonElement> ReadProfileAsync(HttpClient client)
    {
        using var response = await client.GetAsync(Route, TestContext.Current.CancellationToken);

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

        using var context = new AppDbContext(_options, new TestCurrentUser());
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }
}
