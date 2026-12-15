using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

    private ServiceProvider Build(Dictionary<string, string?>? overrides = null)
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
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        services.AddInfrastructure(configuration);
        services.AddCatalogSync(configuration);
        services.AddTailoring();

        return services.BuildServiceProvider();
    }

    private async Task<Guid> QueueAsync(Guid user, string slug)
    {
        using var context = Context(user);

        var request = await new TailoredResumeStore(
                context,
                new TestCurrentUser { Id = user },
                new TailoringPolicy(),
                new FakeTimeProvider(Now))
            .RequestAsync(slug, TestContext.Current.CancellationToken);

        Assert.Equal(TailoringRequestOutcome.Queued, request.Outcome);

        return request.Resume!.Id;
    }

    private AppDbContext Context(Guid? user) => new(_options, new TestCurrentUser { Id = user });

    private async Task<string> SeedJobAsync(IReadOnlyList<string> skills)
    {
        var slug = $"job-{Guid.NewGuid():N}";

        using var context = Context(null);

        context.Jobs.Add(Job.FromCatalog(
            new CatalogJob { Slug = slug, Title = $"Job {slug}", Skills = skills },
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
}
