using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Resumes;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Resumes;

/// <summary>
/// The base résumé against a real PostgreSQL: the <c>jsonb</c> document, the per-user version
/// numbering with the index that makes it safe, and the scoping that keeps one person's history out
/// of another's reach.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ResumeStoreTests : IAsyncLifetime
{
    private static readonly YearMonth March = YearMonth.Of(2024, 3);

    private readonly DbContextOptions<AppDbContext> _options;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(
        2026, 12, 9, 12, 0, 0, TimeSpan.Zero));

    public ResumeStoreTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.ConnectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = CreateContext(null);
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task There_Is_NoResumeBeforeTheFirstSave()
    {
        var user = await SeedUserAsync();

        Assert.Null(await CurrentAsync(user));
        Assert.Empty((await ListAsync(user)).Versions);
    }

    [Fact]
    public async Task The_FirstSave_Stores_VersionOne()
    {
        var user = await SeedUserAsync();

        var saved = await SaveAsync(user, Document());

        Assert.True(saved.Changed);
        Assert.Equal(1, saved.Version.Version);
        Assert.Equal(user, saved.Version.UserId);
        Assert.Equal(_clock.GetUtcNow(), saved.Version.CreatedAt);
    }

    /// <summary>
    /// The whole document survives the round trip through the JSON column: the months as months,
    /// the skill tags as canonical keys, the bullets in order, and the nulls as nulls.
    /// </summary>
    [Fact]
    public async Task The_WholeDocument_Survives_TheRoundTrip()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Document());

        var current = await CurrentAsync(user);

        Assert.NotNull(current);

        var document = current.Document;

        Assert.Equal("Ana Souza", document.Header.FullName);
        Assert.Equal("Backend developer", document.Header.Headline);
        Assert.Equal("Rio de Janeiro", document.Header.Location);
        Assert.Null(document.Header.Phone);
        Assert.Equal("Backend em .NET", document.Summary);

        var job = Assert.Single(document.Experience);

        Assert.Equal("Acme", job.Company);
        Assert.Equal(March, job.Start);
        Assert.Null(job.End);
        Assert.True(job.IsCurrent);
        Assert.Equal(
            ["Migrei o monólito", "Subi a cobertura"],
            job.Bullets.Select(bullet => bullet.Text));
        Assert.Equal(
            ["csharp", "postgresql"],
            job.Bullets[0].Skills.Select(skill => skill.Value));
        Assert.Empty(job.Bullets[1].Skills);

        var course = Assert.Single(document.Education);

        Assert.Equal("UFRJ", course.Institution);
        Assert.Equal(YearMonth.Of(2014, 2), course.Start);
        Assert.Equal(YearMonth.Of(2018, 12), course.End);

        Assert.Equal(["csharp", "postgresql"], document.Skills.Select(skill => skill.Key.Value));
        Assert.Equal(["C#", "PostgreSQL"], document.Skills.Select(skill => skill.DisplayName));
    }

    /// <summary>
    /// A document that round-tripped would pass every other test here while storing a month as
    /// <c>{"Year":2024,"Month":3}</c> and a skill key as <c>{"Value":"csharp"}</c> — shapes nothing
    /// else can read and a migration to undo later.
    /// </summary>
    [Fact]
    public async Task The_Column_Holds_MonthsAndKeysAsText()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Document());

        using var context = CreateContext(user);

        var json = await context.Database
            .SqlQuery<string>($"""
                SELECT "Document"::text AS "Value" FROM "ResumeVersions" WHERE "UserId" = {user}
                """)
            .SingleAsync(TestContext.Current.CancellationToken);

        // Compacted first: jsonb decides its own spacing when it renders back to text, and that is
        // not what this test is about.
        var compact = json.Replace(" ", string.Empty, StringComparison.Ordinal);

        Assert.Contains("\"Start\":\"2024-03\"", compact, StringComparison.Ordinal);
        Assert.Contains("\"End\":\"2018-12\"", compact, StringComparison.Ordinal);
        Assert.Contains("\"Skills\":[\"csharp\",\"postgresql\"]", compact, StringComparison.Ordinal);
        Assert.Contains("\"Key\":\"csharp\"", compact, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Year\":", compact, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Value\":", compact, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same résumé is not a new version. A screen that submitted without editing, or a
    /// double-clicked save, must not fill the history with identical rows.
    /// </summary>
    [Fact]
    public async Task Saving_TheSameDocument_Writes_Nothing()
    {
        var user = await SeedUserAsync();
        var first = await SaveAsync(user, Document());

        _clock.Advance(TimeSpan.FromDays(1));
        var repeat = await SaveAsync(user, Document());

        Assert.False(repeat.Changed);
        Assert.Equal(1, repeat.Version.Version);
        Assert.Equal(first.Version.Id, repeat.Version.Id);
        Assert.Equal(first.Version.CreatedAt, repeat.Version.CreatedAt);
        Assert.Equal(1, (await ListAsync(user)).Total);
    }

    /// <summary>
    /// An edit anywhere in the document is a version, including one as deep as a bullet's tag —
    /// stored as a no-op it would be silently lost.
    /// </summary>
    [Theory]
    [InlineData("name")]
    [InlineData("summary")]
    [InlineData("bullet")]
    [InlineData("tag")]
    [InlineData("skill")]
    public async Task An_Edit_Anywhere_Writes_ANewVersion(string field)
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Document());

        _clock.Advance(TimeSpan.FromDays(1));
        var saved = await SaveAsync(user, Edited(field));

        Assert.True(saved.Changed);
        Assert.Equal(2, saved.Version.Version);
        Assert.Equal(_clock.GetUtcNow(), saved.Version.CreatedAt);
    }

    /// <summary>
    /// The point of versions: the old document is still readable, exactly as it was saved. The
    /// archive in the next change names the base version a PDF came from.
    /// </summary>
    [Fact]
    public async Task An_OldVersion_StaysReadable()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Document());
        await SaveAsync(user, Edited("name"));

        var first = await GetAsync(user, 1);
        var second = await GetAsync(user, 2);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal("Ana Souza", first.Document.Header.FullName);
        Assert.Equal("Ana Souza Lima", second.Document.Header.FullName);
        Assert.Equal(2, (await CurrentAsync(user))!.Version);
    }

    [Fact]
    public async Task A_VersionThatDoesNotExist_IsNotFound()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Document());

        Assert.Null(await GetAsync(user, 2));
        Assert.Null(await GetAsync(user, 0));
        Assert.Null(await GetAsync(user, -3));
        Assert.Null(await GetAsync(user, int.MaxValue));
    }

    /// <summary>
    /// The list is newest first, with the counts that make a line recognisable and the flag that
    /// says which one is current.
    /// </summary>
    [Fact]
    public async Task The_History_Reads_NewestFirst()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Document());
        await SaveAsync(user, Edited("name"));

        var history = await ListAsync(user);

        Assert.Equal(2, history.Total);
        Assert.Collection(
            history.Versions,
            version =>
            {
                Assert.Equal(2, version.Version);
                Assert.True(version.IsCurrent);
                Assert.Equal("Ana Souza Lima", version.FullName);
                Assert.Equal("Backend developer", version.Headline);
                Assert.Equal(1, version.ExperienceCount);
                Assert.Equal(2, version.SkillCount);
            },
            version =>
            {
                Assert.Equal(1, version.Version);
                Assert.False(version.IsCurrent);
                Assert.Equal("Ana Souza", version.FullName);
            });
    }

    /// <summary>
    /// Paging counts every version and hands out one page of them, so a long history does not
    /// become a long response (security rule 5).
    /// </summary>
    [Fact]
    public async Task The_History_IsPaged()
    {
        var user = await SeedUserAsync();

        for (var edit = 0; edit < 5; edit++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            await SaveAsync(user, Document($"Ana {edit}"));
        }

        var first = await ListAsync(user, new ResumeHistoryQuery { Page = 1, PageSize = 2 });
        var second = await ListAsync(user, new ResumeHistoryQuery { Page = 2, PageSize = 2 });
        var past = await ListAsync(user, new ResumeHistoryQuery { Page = 9, PageSize = 2 });

        Assert.Equal(5, first.Total);
        Assert.Equal([5, 4], first.Versions.Select(version => version.Version));
        Assert.Equal([3, 2], second.Versions.Select(version => version.Version));
        Assert.Empty(past.Versions);
        Assert.Equal(5, past.Total);
    }

    /// <summary>
    /// The key on <c>(UserId, Version)</c>, doing what it is there for: two saves that both read
    /// version 1 as current end in one of them being refused, not in two rows both claiming to be
    /// version 2.
    /// </summary>
    /// <remarks>
    /// Two contexts, as two requests would have. In one context EF Core's identity map would refuse
    /// the second row itself, before the database is asked — which proves nothing about the race.
    /// </remarks>
    [Fact]
    public async Task Two_SavesRacingForOneNumber_End_InARefusal()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Document());

        using var first = CreateContext(user);
        using var second = CreateContext(user);
        var cancellation = TestContext.Current.CancellationToken;
        var now = _clock.GetUtcNow();

        var seenByFirst = await first.ResumeVersions.SingleAsync(cancellation);
        var seenBySecond = await second.ResumeVersions.SingleAsync(cancellation);

        first.ResumeVersions.Add(seenByFirst.Next(Edited("name"), now));
        second.ResumeVersions.Add(seenBySecond.Next(Edited("summary"), now));

        await first.SaveChangesAsync(cancellation);

        await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync(cancellation));

        Assert.Equal(2, (await ListAsync(user)).Total);
    }

    /// <summary>
    /// Security rule 3, for this entity: one person's résumé history is invisible to another, by
    /// the current version, by number and by the list.
    /// </summary>
    [Fact]
    public async Task OneUsersResume_Is_InvisibleToAnother()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        await SaveAsync(owner, Document());

        Assert.Null(await CurrentAsync(other));
        Assert.Null(await GetAsync(other, 1));

        var history = await ListAsync(other);

        Assert.Equal(0, history.Total);
        Assert.Empty(history.Versions);
    }

    /// <summary>
    /// And a write cannot reach across either: the other user's first save is version 1 of their
    /// own history, not version 2 of the owner's.
    /// </summary>
    [Fact]
    public async Task Another_UsersSave_Starts_TheirOwnHistory()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        await SaveAsync(owner, Document());
        await SaveAsync(owner, Edited("name"));

        var theirs = await SaveAsync(other, Document("Bruno Dias"));

        Assert.Equal(1, theirs.Version.Version);
        Assert.Equal(other, theirs.Version.UserId);
        Assert.Equal("Bruno Dias", (await CurrentAsync(other))!.Document.Header.FullName);
        Assert.Equal("Ana Souza Lima", (await CurrentAsync(owner))!.Document.Header.FullName);
        Assert.Equal(2, (await ListAsync(owner)).Total);
        Assert.Equal(1, (await ListAsync(other)).Total);
    }

    /// <summary>
    /// With no authenticated user there is nobody to own the row, and the store says so rather than
    /// writing one the filter would then hide from everyone.
    /// </summary>
    [Fact]
    public async Task Saving_Refuses_WithoutASignedInUser()
    {
        using var context = CreateContext(null);
        var store = CreateStore(context, null);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SaveAsync(Document(), TestContext.Current.CancellationToken));
    }

    private static ResumeDocument Document(string name = "Ana Souza") =>
        ResumeDocument.Create(
            ResumeHeader.Create(
                name,
                headline: "Backend developer",
                location: "Rio de Janeiro",
                email: "ana@example.com"),
            "Backend em .NET",
            [
                ResumeExperience.Create(
                    "Acme",
                    "Desenvolvedora",
                    March,
                    end: null,
                    [
                        ResumeBullet.Create("Migrei o monólito", ["C#", "postgres"]),
                        ResumeBullet.Create("Subi a cobertura"),
                    ]),
            ],
            [ResumeEducation.Create("UFRJ", "Ciência da Computação", YearMonth.Of(2014, 2), YearMonth.Of(2018, 12))],
            [ResumeSkill.Create("C#"), ResumeSkill.Create("postgres")]);

    /// <summary>The sample with one field changed, named by the field.</summary>
    private static ResumeDocument Edited(string field)
    {
        var sample = Document();
        var header = field == "name"
            ? ResumeHeader.Create(
                "Ana Souza Lima",
                headline: sample.Header.Headline,
                location: sample.Header.Location,
                email: sample.Header.Email)
            : sample.Header;

        var job = sample.Experience[0];

        var bullets = field switch
        {
            "bullet" => new[] { ResumeBullet.Create("Outra linha"), job.Bullets[1] },
            "tag" => [ResumeBullet.Create("Migrei o monólito", ["Go"]), job.Bullets[1]],
            _ => [.. job.Bullets],
        };

        return ResumeDocument.Create(
            header,
            field == "summary" ? "Outro resumo" : sample.Summary,
            [ResumeExperience.Create(job.Company, job.Role, job.Start, job.End, bullets)],
            sample.Education,
            field == "skill" ? [ResumeSkill.Create("Go")] : sample.Skills);
    }

    private async Task<ResumeVersion?> CurrentAsync(Guid user)
    {
        using var context = CreateContext(user);

        return await CreateStore(context, user)
            .GetCurrentAsync(TestContext.Current.CancellationToken);
    }

    private async Task<ResumeVersion?> GetAsync(Guid user, int version)
    {
        using var context = CreateContext(user);

        return await CreateStore(context, user)
            .GetAsync(version, TestContext.Current.CancellationToken);
    }

    private async Task<ResumeHistory> ListAsync(Guid user, ResumeHistoryQuery? query = null)
    {
        using var context = CreateContext(user);

        return await CreateStore(context, user)
            .ListAsync(query ?? new ResumeHistoryQuery(), TestContext.Current.CancellationToken);
    }

    private async Task<ResumeSaved> SaveAsync(Guid user, ResumeDocument document)
    {
        using var context = CreateContext(user);

        return await CreateStore(context, user)
            .SaveAsync(document, TestContext.Current.CancellationToken);
    }

    private ResumeStore CreateStore(AppDbContext context, Guid? user) =>
        new(context, new TestCurrentUser { Id = user }, _clock);

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", _clock.GetUtcNow());

        using var context = CreateContext(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }
}
