using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Api.Tailoring;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Files;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Tailoring;

/// <summary>
/// The HTTP half of the tailored résumé: asking for one, watching it, downloading it — and the
/// limits, the antiforgery check and the ownership that sit in front of each.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class TailoringEndpointsTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;

    public TailoringEndpointsTests(PostgresFixture postgres)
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
    /// 202 with the row to watch, then 200 with the same row while it is still pending: a double
    /// click is not two PDFs.
    /// </summary>
    [Fact]
    public async Task A_Request_IsAccepted_AndARepeat_GetsTheSameRow()
    {
        var user = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var first = await RequestAsync(client, slug);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);

        var row = await ReadAsync(first);
        var id = row.GetProperty("id").GetGuid();

        Assert.Equal("Pending", row.GetProperty("status").GetString());
        Assert.Equal(1, row.GetProperty("baseVersion").GetInt32());
        Assert.Equal($"/tailored-resumes/{id}", first.Headers.Location?.OriginalString);
        Assert.False(row.TryGetProperty("fileKey", out _));

        using var second = await RequestAsync(client, slug);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(id, (await ReadAsync(second)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_Request_ForAnUnknownJob_IsNotFound()
    {
        var user = await SeedUserWithResumeAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var response = await RequestAsync(client, $"missing-{Guid.NewGuid():N}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_Request_WithoutABaseResume_IsAConflict()
    {
        var user = await SeedUserAsync();
        var slug = await SeedJobAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        using var response = await RequestAsync(client, slug);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    /// <summary>
    /// The daily limit answers 429 with a <c>Retry-After</c> in seconds, which is the one thing a
    /// screen needs to say "try again in an hour" rather than "something went wrong".
    /// </summary>
    [Fact]
    public async Task The_DailyLimit_Answers_TooManyRequests_WithRetryAfter()
    {
        var user = await SeedUserWithResumeAsync();
        using var factory = Host(user);
        using var limited = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Tailoring:DailyLimit", "1"));
        using var client = await SignedInClientAsync(limited);

        using var first = await RequestAsync(client, await SeedJobAsync());
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);

        using var second = await RequestAsync(client, await SeedJobAsync());

        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);

        var retryAfter = Assert.Single(second.Headers.GetValues("Retry-After"));
        var seconds = long.Parse(retryAfter, System.Globalization.CultureInfo.InvariantCulture);

        Assert.InRange(seconds, TimeSpan.FromHours(23).TotalSeconds, TimeSpan.FromHours(24).TotalSeconds);
    }

    /// <summary>
    /// The burst limit, beside the daily one: a stuck button gets refused by the route before the
    /// database is asked, even while every answer would have been "already queued".
    /// </summary>
    [Fact]
    public async Task A_Burst_IsRefused_ByTheRoute()
    {
        var user = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        var statuses = new List<HttpStatusCode>();

        for (var attempt = 0; attempt < 6; attempt++)
        {
            using var response = await RequestAsync(client, slug);
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Accepted, statuses[0]);
        Assert.All(statuses[1..5], status => Assert.Equal(HttpStatusCode.OK, status));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[5]);
    }

    [Fact]
    public async Task A_Request_Refuses_ACallerWithNoAntiforgeryToken()
    {
        var user = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync();
        using var factory = Host(user);
        using var client = Client(factory);

        using var response = await RequestAsync(client, slug);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var context = Context(user);
        Assert.Equal(0, await context.TailoredResumes.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Every_Route_Refuses_AnAnonymousCaller()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = Client(factory);
        var id = Guid.NewGuid();

        using var request = await RequestAsync(client, "any");
        Assert.Equal(HttpStatusCode.Unauthorized, request.StatusCode);

        foreach (var route in new[] { "/jobs/any/tailored-resumes", $"/tailored-resumes/{id}", $"/tailored-resumes/{id}/pdf" })
        {
            using var response = await client.GetAsync(
                new Uri(route, UriKind.Relative),
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    /// <summary>
    /// The download: a ready row's PDF, as an attachment, kept out of shared caches. The file is
    /// put where the worker would have written it.
    /// </summary>
    [Fact]
    public async Task A_ReadyRow_Downloads_AsAPdfAttachment()
    {
        var user = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        var id = await QueueAsync(client, slug);
        await CompleteAsync(factory, user, id, "%PDF-1.7 test"u8.ToArray());

        using var response = await client.GetAsync(Pdf(id), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal(
            "%PDF-1.7 test"u8.ToArray(),
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        var row = await GetJsonAsync(client, new Uri($"/tailored-resumes/{id}", UriKind.Relative));

        Assert.Equal("Ready", row.GetProperty("status").GetString());
        // The canonical key, not the spelling the job used.
        Assert.Equal(
            [SkillKey.From("postgres").Value],
            row.GetProperty("matched").EnumerateArray().Select(skill => skill.GetString()));
    }

    [Fact]
    public async Task A_PendingRow_HasNoPdf_Yet()
    {
        var user = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync();
        using var factory = Host(user);
        using var client = await SignedInClientAsync(factory);

        var id = await QueueAsync(client, slug);

        using var response = await client.GetAsync(Pdf(id), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    /// <summary>
    /// Security rule 3 over HTTP. Somebody else's generation is a 404 by id, by job and by PDF —
    /// the same answer as an id nobody has, so a guessed id says nothing.
    /// </summary>
    [Fact]
    public async Task Another_Users_Generation_IsNotFound_Everywhere()
    {
        var alice = await SeedUserWithResumeAsync();
        var bob = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync();

        Guid hers;

        using (var aliceFactory = Host(alice))
        using (var aliceClient = await SignedInClientAsync(aliceFactory))
        {
            hers = await QueueAsync(aliceClient, slug);
            await CompleteAsync(aliceFactory, alice, hers, "%PDF-1.7 hers"u8.ToArray());
        }

        using var bobFactory = Host(bob);
        using var bobClient = Client(bobFactory);
        var cancellation = TestContext.Current.CancellationToken;

        // Her file in his host's storage too, so a 404 below can only mean the row was not his —
        // not that his host had no file to serve.
        await new LocalFileStorage(bobFactory.FilesRoot)
            .WriteAsync(TailoredFileKey.For(hers), "%PDF-1.7 hers"u8.ToArray(), cancellation);

        using var byId = await bobClient.GetAsync(new Uri($"/tailored-resumes/{hers}", UriKind.Relative), cancellation);
        Assert.Equal(HttpStatusCode.NotFound, byId.StatusCode);

        using var pdf = await bobClient.GetAsync(Pdf(hers), cancellation);
        Assert.Equal(HttpStatusCode.NotFound, pdf.StatusCode);

        var list = await GetJsonAsync(bobClient, new Uri($"/jobs/{slug}/tailored-resumes", UriKind.Relative));
        Assert.Empty(list.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Post_NoBody_IsRules()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);

        using var response = await RequestAsync(client, await SeedJobAsync());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await ReadAsync(response);
        Assert.Equal("Rules", body.GetProperty("method").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("model").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("rewrittenBullets").ValueKind);
    }

    [Fact]
    public async Task Post_Llm_IsAccepted_WhenAProviderIsConfigured()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var withModel = factory.WithWebHostBuilder(builder => builder.UseSetting("Llm:Provider", "OpenAI"));
        using var client = await SignedInClientAsync(withModel);

        using var response = await RequestAsync(client, await SeedJobAsync(), "llm");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("Llm", (await ReadAsync(response)).GetProperty("method").GetString());
    }

    [Fact]
    public async Task Post_Llm_WithNoProvider_IsAConflict()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);

        using var response = await RequestAsync(client, await SeedJobAsync(), "llm");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("No model is configured on this server.", (await ReadAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Post_Llm_OverTheBudget_Answers_TooManyRequests_WithRetryAfter()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var budgeted = factory.WithWebHostBuilder(builder => builder
            .UseSetting("Llm:Provider", "OpenAI")
            .UseSetting("Llm:DailyTokenLimit", "12000")
            .UseSetting("Llm:ReservedTokensPerRequest", "12000"));
        using var client = await SignedInClientAsync(budgeted);

        using var first = await RequestAsync(client, await SeedJobAsync(), "llm");
        using var second = await RequestAsync(client, await SeedJobAsync(), "llm");

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Single(second.Headers.GetValues("Retry-After"));
        Assert.Equal("You have reached today's AI budget.", (await ReadAsync(second)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Prompt_Returns_TextAndFingerprint()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);

        using var response = await client.GetAsync(PromptRoute(await SeedJobAsync()), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.Private);
        Assert.True(response.Headers.CacheControl.NoStore);
        var body = await ReadAsync(response);
        Assert.Contains("Migrei o monólito", body.GetProperty("prompt").GetString(), StringComparison.Ordinal);
        Assert.Matches("^[0-9a-f]{16}$", body.GetProperty("fingerprint").GetString());
    }

    [Fact]
    public async Task Prompt_Answers404_ForNoJob()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);

        using var response = await client.GetAsync(PromptRoute("no-such-job"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Prompt_Answers409_WithoutAResume()
    {
        using var factory = Host(await SeedUserAsync());
        using var client = await SignedInClientAsync(factory);

        using var response = await client.GetAsync(PromptRoute(await SeedJobAsync()), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Save your résumé first.", (await ReadAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Prompt_RequiresSignIn()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = Client(factory);

        using var response = await client.GetAsync(PromptRoute("any"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Manual_Paste_Answers202()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);
        var slug = await SeedJobAsync();
        var (answer, fingerprint) = await CopyAsync(client, slug);

        using var response = await PasteAsync(client, slug, "```json\n" + answer + "\n```", fingerprint);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("Manual", (await ReadAsync(response)).GetProperty("method").GetString());
    }

    [Fact]
    public async Task Manual_Paste_Answers409_WithTheSelectionTitle()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);

        using var response = await PasteAsync(client, await SeedJobAsync(), PastedAnswer, "0000000000000000");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(
            "The job or the résumé changed since the prompt was copied.",
            (await ReadAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Manual_Paste_Answers422_WithTheShapeTitle()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);
        var slug = await SeedJobAsync();

        using var response = await PasteAsync(client, slug, "não sei", await FingerprintAsync(client, slug));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            "The answer is not in the shape asked for.",
            (await ReadAsync(response)).GetProperty("title").GetString());
    }

    /// <summary>The shape is right, but the ids are plain: the answer is about other lines.</summary>
    [Fact]
    public async Task Manual_Paste_Answers422_WithTheLinesTitle()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);
        var slug = await SeedJobAsync();

        using var response = await PasteAsync(client, slug, PastedAnswer, await FingerprintAsync(client, slug));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            "The answer is not about the lines that were sent.",
            (await ReadAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Manual_Paste_WhilePending_Answers409_WithTheRunningTitle()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);
        var slug = await SeedJobAsync();
        await QueueAsync(client, slug);
        var (answer, fingerprint) = await CopyAsync(client, slug);

        using var response = await PasteAsync(client, slug, answer, fingerprint);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(
            "A generation for this job is still running.",
            (await ReadAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Manual_Paste_WithoutAntiforgery_Answers400()
    {
        var user = await SeedUserWithResumeAsync();
        using var factory = Host(user);
        using var client = Client(factory);

        using var response = await PasteAsync(client, await SeedJobAsync(), PastedAnswer, "0123456789abcdef");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var context = Context(user);
        Assert.Equal(0, await context.TailoredResumes.CountAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The largest answer accepted, every character of it escaped to six bytes (<c>\u0001</c>), still
    /// fits the body limit, so an answer too long is told so by the validator. Checked as arithmetic:
    /// the test server does not enforce a body limit, so a request could not show it.
    /// </summary>
    [Fact]
    public void The_BodyLimit_Fits_TheLargestAnswer_FullyEscaped() =>
        Assert.True(TailoringEndpoints.MaxBodyBytes >= (6L * RewriteAnswer.MaxBytes) + 1024);

    [Theory]
    [InlineData("""{"method":"manual","fingerprint":"0123456789abcdef"}""")]
    [InlineData("""{"method":"manual","answer":"{}"}""")]
    [InlineData("""{"method":"manual","answer":"{}","fingerprint":"0123456789ABCDEF"}""")]
    [InlineData("""{"method":"manual","answer":"","fingerprint":"0123456789abcdef"}""")]
    [InlineData("""{"method":"manual","answer":"{\u0000}","fingerprint":"0123456789abcdef"}""")]
    [InlineData("""{"method":"rules","answer":"{}"}""")]
    [InlineData("""{"method":"llm","fingerprint":"0123456789abcdef"}""")]
    [InlineData("""{"answer":"{}","fingerprint":"0123456789abcdef"}""")]
    public async Task Manual_Fields_AreValidated(string json)
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);

        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(
            new Uri($"/jobs/{await SeedJobAsync()}/tailored-resumes", UriKind.Relative),
            content,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Manual_Answer_OverTheByteLimit_IsABadRequest()
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);

        // 32,769 characters, 65,538 bytes of UTF-8: under the column, over the byte limit.
        using var response = await PasteAsync(client, await SeedJobAsync(), new string('ç', 32_769), "0123456789abcdef");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"method":"magic"}""")]
    [InlineData("""{"method":"LLM"}""")]
    public async Task Post_UnknownMethod_IsABadRequest(string json)
    {
        using var factory = Host(await SeedUserWithResumeAsync());
        using var client = await SignedInClientAsync(factory);

        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(
            new Uri($"/jobs/{await SeedJobAsync()}/tailored-resumes", UriKind.Relative),
            content,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("None", false)]
    [InlineData("Anthropic", true)]
    public async Task The_List_Says_WhetherAModelIsAvailable(string? provider, bool available)
    {
        var user = await SeedUserWithResumeAsync();
        using var factory = Host(user);
        using var configured = factory.WithWebHostBuilder(builder =>
        {
            if (provider is not null)
            {
                builder.UseSetting("Llm:Provider", provider);
            }
        });
        using var client = await SignedInClientAsync(configured);

        var list = await GetJsonAsync(client, new Uri($"/jobs/{await SeedJobAsync()}/tailored-resumes", UriKind.Relative));

        Assert.Equal(available, list.GetProperty("llmAvailable").GetBoolean());
    }

    private static async Task<Guid> QueueAsync(HttpClient client, string slug)
    {
        using var response = await RequestAsync(client, slug);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        return (await ReadAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>What the worker does for a row, without the worker: the PDF on disk, the row ready.</summary>
    private async Task CompleteAsync(VagaLumiApiFactory factory, Guid user, Guid id, byte[] pdf)
    {
        var cancellation = TestContext.Current.CancellationToken;

        await new LocalFileStorage(factory.FilesRoot).WriteAsync(TailoredFileKey.For(id), pdf, cancellation);

        using var context = Context(user);

        var row = await context.TailoredResumes.SingleAsync(found => found.Id == id, cancellation);
        var resume = await context.ResumeVersions.SingleAsync(cancellation);

        row.Complete(
            ResumeTailor.ByRules(resume.Document, [SkillKey.From("postgres")]),
            TailoredFileKey.For(id),
            pdf.Length,
            DateTimeOffset.UtcNow);

        await context.SaveChangesAsync(cancellation);
    }

    private const string PastedAnswer = """{"bullets":[{"id":"b1","text":"Migrei o monólito para PostgreSQL"}]}""";

    private static Uri PromptRoute(string slug) => new($"/jobs/{slug}/tailored-resumes/prompt", UriKind.Relative);

    private static async Task<string> FingerprintAsync(HttpClient client, string slug) =>
        (await GetJsonAsync(client, PromptRoute(slug))).GetProperty("fingerprint").GetString()!;

    /// <summary>What a person takes from the screen: an assistant's answer to the prompt, and the fingerprint.</summary>
    private static async Task<(string Answer, string Fingerprint)> CopyAsync(HttpClient client, string slug)
    {
        var prompt = await GetJsonAsync(client, PromptRoute(slug));

        return (
            PastedAnswers.For(prompt.GetProperty("prompt").GetString()!),
            prompt.GetProperty("fingerprint").GetString()!);
    }

    private static async Task<HttpResponseMessage> PasteAsync(HttpClient client, string slug, string answer, string fingerprint)
    {
        using var content = new StringContent(
            JsonSerializer.Serialize(new { method = "manual", answer, fingerprint }),
            System.Text.Encoding.UTF8,
            "application/json");

        return await client.PostAsync(
            new Uri($"/jobs/{slug}/tailored-resumes", UriKind.Relative),
            content,
            TestContext.Current.CancellationToken);
    }

    private static Uri Pdf(Guid id) => new($"/tailored-resumes/{id}/pdf", UriKind.Relative);

    private static async Task<HttpResponseMessage> RequestAsync(HttpClient client, string slug, string? method = null)
    {
        using var content = method is null
            ? null
            : new StringContent($$"""{"method":"{{method}}"}""", System.Text.Encoding.UTF8, "application/json");

        return await client.PostAsync(
            new Uri($"/jobs/{slug}/tailored-resumes", UriKind.Relative),
            content,
            TestContext.Current.CancellationToken);
    }

    private VagaLumiApiFactory Host(Guid user) => new(_connectionString, signedInAs: user);

    private AppDbContext Context(Guid? user) => new(_options, new TestCurrentUser { Id = user });

    private static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<HttpClient> SignedInClientAsync(WebApplicationFactory<Program> factory)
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

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, Uri route)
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

    private async Task<string> SeedJobAsync()
    {
        var slug = $"job-{Guid.NewGuid():N}";

        using var context = Context(null);

        context.Jobs.Add(Job.FromCatalog(
            new CatalogJob { Slug = slug, Title = $"Job {slug}", Skills = ["postgres"] },
            DateTimeOffset.UtcNow));

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return slug;
    }

    private async Task<Guid> SeedUserWithResumeAsync()
    {
        var user = await SeedUserAsync();

        using var context = Context(user);

        context.ResumeVersions.Add(ResumeVersion.First(
            user,
            ResumeDocument.Create(
                ResumeHeader.Create("Ana Souza"),
                experience:
                [
                    ResumeExperience.Create(
                        "Acme",
                        "Desenvolvedora",
                        YearMonth.Of(2024, 3),
                        end: null,
                        [ResumeBullet.Create("Migrei o monólito", ["postgres"])]),
                ],
                skills: [ResumeSkill.Create("postgres")]),
            DateTimeOffset.UtcNow));

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user;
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
