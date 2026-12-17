using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Catalog;
using Vaga.Lumi.Infrastructure.Llm;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Tailoring;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Tailoring;

/// <summary>
/// The worker's half, wired as the worker wires it: the lock, a scope per person, the rules, the
/// real renderer and a real directory — from a pending row to a PDF on disk and a ready row.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class TailoringRunnerTests : IAsyncLifetime, IDisposable
{
    private static readonly MarkdownSanitizer Sanitizer = new(NullLogger<MarkdownSanitizer>.Instance);

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vaga-lumi-tailoring-");

    public TailoringRunnerTests(PostgresFixture postgres)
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

    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>
    /// One pass, two people: each one's row becomes ready under their own identity, with the PDF at
    /// the key the row names and the document tailored to that job.
    /// </summary>
    [Fact]
    public async Task A_Pass_Turns_PendingRows_IntoPdfs()
    {
        var alice = await SeedUserWithResumeAsync();
        var bob = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync(["postgres"]);
        var hers = await QueueAsync(alice, slug);
        var his = await QueueAsync(bob, slug);

        using var provider = Build();

        var visited = await provider.GetRequiredService<TailoringRunner>()
            .RunPassAsync(TestContext.Current.CancellationToken);

        Assert.True(visited >= 2);

        foreach (var (user, id) in new[] { (alice, hers), (bob, his) })
        {
            using var context = Context(user);
            var row = await context.TailoredResumes.SingleAsync(
                found => found.Id == id,
                TestContext.Current.CancellationToken);

            Assert.Equal(TailoringStatus.Ready, row.Status);
            Assert.Equal(TailoredFileKey.For(id), row.FileKey);
            Assert.Equal([SkillKey.From("postgres")], row.Matched);

            // The bullet about React is dropped: it speaks only of a skill this job does not ask for.
            Assert.Equal(1, row.DroppedBullets);
            Assert.DoesNotContain(
                row.Document!.Experience[0].Bullets,
                bullet => bullet.Text.Contains("front", StringComparison.Ordinal));

            var path = Path.Join(_root.FullName, row.FileKey);
            var pdf = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);

            Assert.Equal(row.FileSize, pdf.Length);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
        }
    }

    /// <summary>
    /// A résumé the font cannot draw fails with a reason and leaves no file, and the pass carries
    /// on: the next row in the backlog is not held up by it.
    /// </summary>
    [Fact]
    public async Task A_DocumentThatCannotBeDrawn_Fails_AndThePassCarriesOn()
    {
        var user = await SeedUserWithResumeAsync(bullet: "Entreguei 🚀 em produção");
        var broken = await QueueAsync(user, await SeedJobAsync(["postgres"]));

        using var provider = Build();

        await provider.GetRequiredService<TailoringRunner>()
            .RunPassAsync(TestContext.Current.CancellationToken);

        using var context = Context(user);
        var row = await context.TailoredResumes.SingleAsync(
            found => found.Id == broken,
            TestContext.Current.CancellationToken);

        Assert.Equal(TailoringStatus.Failed, row.Status);
        Assert.Equal(TailoringFailure.RenderFailed, row.Failure);
        Assert.Null(row.FileKey);
        Assert.False(File.Exists(Path.Join(_root.FullName, TailoredFileKey.For(broken))));
    }

    [Fact]
    public void Registration_Refuses_APolicyThatCannotWork()
    {
        using var provider = Build(new Dictionary<string, string?> { ["Tailoring:DailyLimit"] = "0" });

        Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<TailoringPolicy>>().Value);
    }

    [Fact]
    public void Registration_Refuses_AHostWithNoFileStorageRoot() =>
        Assert.Throws<InvalidOperationException>(
            () => Build(new Dictionary<string, string?> { ["FileStorage:Root"] = null }));

    /// <summary>
    /// A model row end to end, through the real rewriter over a stand-in chat client: the advert
    /// reaches the model as plain text, the answer is checked, and the reworded line is printed.
    /// </summary>
    [Fact]
    public async Task A_ModelRow_IsReworded_Checked_AndPrinted()
    {
        var user = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync(["postgres"], advert: "**Vaga** para _APIs_ de pedidos");
        var id = await QueueModelRowAsync(user, slug);
        var chat = new StandInChatClient(
            """{"bullets":[{"id":"b1","text":"Migrei o monólito para PostgreSQL"}]}""");

        using var provider = Build(ModelSettings, chat);

        await provider.GetRequiredService<TailoringRunner>()
            .RunPassAsync(TestContext.Current.CancellationToken);

        using var context = Context(user);
        var row = await context.TailoredResumes.SingleAsync(
            found => found.Id == id,
            TestContext.Current.CancellationToken);

        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Equal(
            ["Migrei o monólito para PostgreSQL"],
            row.Document!.Experience[0].Bullets.Select(bullet => bullet.Text));
        Assert.Equal(1, row.RewrittenBullets);
        Assert.Equal("stand-in", row.Model);
        Assert.Equal(700, row.InputTokens);
        Assert.Equal(70, row.OutputTokens);
        Assert.True(File.Exists(Path.Join(_root.FullName, row.FileKey!)));

        // The pass serves every pending row in the shared database, and other classes leave model
        // rows pending; this row's prompt is the one carrying this job's advert.
        var sent = chat.Messages
            .Where(message => message.Role == ChatRole.User)
            .Select(message => message.Text)
            .Single(text => text.Contains("Vaga para APIs de pedidos", StringComparison.Ordinal));
        Assert.DoesNotContain("**", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("Ana Souza", sent, StringComparison.Ordinal);
    }

    /// <summary>A pasted answer goes through the real database, envelope and all, to a PDF.</summary>
    [Fact]
    public async Task A_ManualRow_IsChecked_AndPrinted()
    {
        var user = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync(["postgres"]);
        var id = await QueueManualRowAsync(user, slug, answer => "Aqui está:\n```json\n" + answer + "\n```");

        using var provider = Build();

        await provider.GetRequiredService<TailoringRunner>()
            .RunPassAsync(TestContext.Current.CancellationToken);

        using var context = Context(user);
        var row = await context.TailoredResumes.SingleAsync(
            found => found.Id == id,
            TestContext.Current.CancellationToken);

        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Equal(
            ["Migrei o monólito para PostgreSQL"],
            row.Document!.Experience[0].Bullets.Select(bullet => bullet.Text));
        Assert.Equal(1, row.RewrittenBullets);
        Assert.Null(row.ManualAnswer);
        Assert.Null(row.Model);
        Assert.True(File.Exists(Path.Join(_root.FullName, row.FileKey!)));
    }

    /// <summary>
    /// The API and the worker each rebuild the prompt, the advert converted from Markdown by both:
    /// an answer the API took for a Markdown advert is one the worker prints, not one it refuses as
    /// a changed selection.
    /// </summary>
    [Fact]
    public async Task A_ManualRow_ForAMarkdownAdvert_IsTakenByTheApi_AndPrintedByTheWorker()
    {
        var user = await SeedUserWithResumeAsync();
        var slug = await SeedJobAsync(
            ["postgres"],
            advert: "## Sobre\n\n**Vaga** para _APIs_ de pedidos:\n\n- [PostgreSQL](https://example.com)\n- `C#`");
        var cancellation = TestContext.Current.CancellationToken;

        using (var context = Context(user))
        {
            var store = new TailoredResumeStore(
                context,
                new TestCurrentUser { Id = user },
                new TailoringPolicy(),
                new LlmPolicy(),
                Sanitizer,
                TimeProvider.System);

            var prompt = (await store.GetManualPromptAsync(slug, cancellation)).Prompt!;

            Assert.DoesNotContain("**", prompt.Text, StringComparison.Ordinal);

            var request = await store.RequestManualAsync(slug, PastedAnswers.For(prompt.Text), prompt.Fingerprint, cancellation);

            Assert.Equal(TailoringRequestOutcome.Queued, request.Outcome);
        }

        using var provider = Build();

        await provider.GetRequiredService<TailoringRunner>().RunPassAsync(cancellation);

        using var after = Context(user);
        var row = await after.TailoredResumes.SingleAsync(cancellation);

        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Equal(TailoringMethod.Manual, row.Method);
        Assert.Equal([PastedAnswers.FirstLine], row.Document!.Experience[0].Bullets.Select(bullet => bullet.Text));
    }

    /// <summary>A host with no provider starts, and a model row left in the queue ends rather than waits.</summary>
    [Fact]
    public async Task With_NoProvider_TheWorkerStarts_AndAModelRow_Fails()
    {
        var user = await SeedUserWithResumeAsync();
        var id = await QueueModelRowAsync(user, await SeedJobAsync(["postgres"]));

        using var provider = Build();

        Assert.False(provider.GetRequiredService<IBulletRewriter>().IsConfigured);
        Assert.False(provider.GetRequiredService<LlmPolicy>().Enabled);

        await provider.GetRequiredService<TailoringRunner>()
            .RunPassAsync(TestContext.Current.CancellationToken);

        using var context = Context(user);
        var row = await context.TailoredResumes.SingleAsync(
            found => found.Id == id,
            TestContext.Current.CancellationToken);

        Assert.Equal(TailoringFailure.ModelUnavailable, row.Failure);
    }

    [Fact]
    public void With_AProvider_ThePolicy_IsEnabled()
    {
        using var provider = Build(ModelSettings, new StandInChatClient("{}"));

        Assert.True(provider.GetRequiredService<LlmPolicy>().Enabled);
        Assert.True(provider.GetRequiredService<IBulletRewriter>().IsConfigured);
    }

    /// <summary>
    /// Compose passes LLM_ENDPOINT through as an empty string when it is unset. That means the
    /// provider's own address, not an invalid one, or the worker would not start.
    /// </summary>
    [Fact]
    public void Registration_Reads_AnEmptyEndpoint_AsNone()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAI",
            ["Llm:Model"] = "m",
            ["Llm:ApiKey"] = "not-a-real-key",
            ["Llm:Endpoint"] = "",
        });

        Assert.Null(provider.GetRequiredService<IOptions<LlmConnectionOptions>>().Value.Endpoint);
        Assert.True(provider.GetRequiredService<IBulletRewriter>().IsConfigured);
    }

    [Fact]
    public void Registration_Refuses_OpenAI_WithNoKey()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAI",
            ["Llm:Model"] = "m",
        });

        Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<LlmConnectionOptions>>().Value);
    }

    [Fact]
    public void Registration_Refuses_ABudgetThatCannotWork()
    {
        using var provider = Build(new Dictionary<string, string?> { ["Llm:DailyTokenLimit"] = "10" });

        Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<LlmPolicy>>().Value);
    }

    private static Dictionary<string, string?> ModelSettings => new()
    {
        ["Llm:Provider"] = "Ollama",
        ["Llm:Model"] = "stand-in",
        ["Llm:Endpoint"] = "http://ollama.invalid:11434",
    };

    private async Task<Guid> QueueModelRowAsync(Guid user, string slug)
    {
        using var context = Context(user);
        var job = await context.Jobs.SingleAsync(found => found.Slug == slug, TestContext.Current.CancellationToken);
        var row = TailoredResume.Request(user, job.Id, ResumeVersion.FirstVersion, TailoringMethod.Llm, Now);

        context.TailoredResumes.Add(row);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return row.Id;
    }

    /// <summary>Queues a manual row with the assistant's answer to the prompt, in the envelope given.</summary>
    private async Task<Guid> QueueManualRowAsync(Guid user, string slug, Func<string, string> envelope)
    {
        using var context = Context(user);
        var job = await context.Jobs.SingleAsync(found => found.Slug == slug, TestContext.Current.CancellationToken);
        var version = await context.ResumeVersions.SingleAsync(TestContext.Current.CancellationToken);

        // The fingerprint the screen would hold for this job and résumé (no advert, so no conversion).
        var selected = ResumeTailor.ByRules(version.Document, job.SkillKeys).Document;
        var prompt = ManualPrompt.For(
            job.Title,
            job.SkillKeys,
            null,
            BulletIds.Enumerate(selected, BulletIds.TagFor(selected)));
        var row = TailoredResume.RequestManual(
            user,
            job.Id,
            ResumeVersion.FirstVersion,
            envelope(PastedAnswers.For(prompt.Text)),
            prompt.Fingerprint,
            Now);

        context.TailoredResumes.Add(row);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return row.Id;
    }

    private ServiceProvider Build(Dictionary<string, string?>? overrides = null, IChatClient? chat = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _connectionString,
            ["DataProtection:KeysDirectory"] = Path.Join(_root.FullName, ".keys"),
            ["FileStorage:Root"] = _root.FullName,
            ["Rebase:BaseAddress"] = "https://rebase.invalid/api/v1/",
        };

        foreach (var (key, value) in overrides ?? [])
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();

        services.AddLogging();

        if (chat is not null)
        {
            services.AddSingleton(chat);
        }

        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        services.AddInfrastructure(configuration);
        services.AddCatalogSync(configuration);
        services.AddTailoring(configuration);

        return services.BuildServiceProvider();
    }

    private async Task<Guid> QueueAsync(Guid user, string slug)
    {
        using var context = Context(user);

        var request = await new TailoredResumeStore(
                context,
                new TestCurrentUser { Id = user },
                new TailoringPolicy(),
                new LlmPolicy(),
                Sanitizer,
                new FakeTimeProvider(Now))
            .RequestAsync(slug, TailoringMethod.Rules, TestContext.Current.CancellationToken);

        Assert.Equal(TailoringRequestOutcome.Queued, request.Outcome);

        return request.Resume!.Id;
    }

    private AppDbContext Context(Guid? user) => new(_options, new TestCurrentUser { Id = user });

    private async Task<string> SeedJobAsync(IReadOnlyList<string> skills, string? advert = null)
    {
        var slug = $"job-{Guid.NewGuid():N}";

        using var context = Context(null);

        context.Jobs.Add(Job.FromCatalog(
            new CatalogJob { Slug = slug, Title = $"Job {slug}", Skills = skills, DescriptionMarkdown = advert },
            Now));

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return slug;
    }

    private async Task<Guid> SeedUserWithResumeAsync(string bullet = "Migrei o monólito")
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", Now);

        using (var context = Context(null))
        {
            context.Users.Add(user);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using (var context = Context(user.Id))
        {
            context.ResumeVersions.Add(ResumeVersion.First(
                user.Id,
                ResumeDocument.Create(
                    ResumeHeader.Create("Ana Souza", headline: "Desenvolvedora backend"),
                    experience:
                    [
                        ResumeExperience.Create(
                            "Acme",
                            "Desenvolvedora",
                            YearMonth.Of(2024, 3),
                            end: null,
                            [
                                ResumeBullet.Create(bullet, ["postgres"]),
                                ResumeBullet.Create("Escrevi o front", ["react"]),
                            ]),
                    ],
                    skills: [ResumeSkill.Create("postgres"), ResumeSkill.Create("react")]),
                Now));

            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        return user.Id;
    }

    /// <summary>A chat client that answers one fixed text and remembers what it was sent.</summary>
    private sealed class StandInChatClient(string answer) : IChatClient
    {
        public List<ChatMessage> Messages { get; } = [];

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Messages.AddRange(messages);

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer))
            {
                Usage = new UsageDetails { InputTokenCount = 700, OutputTokenCount = 70 },
            });
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The rewriter never streams.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
