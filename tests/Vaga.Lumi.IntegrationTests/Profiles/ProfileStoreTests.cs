using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Profiles;

/// <summary>
/// The profile against a real PostgreSQL: the <c>jsonb</c> column, the one-row-per-user index, and
/// the scoping that keeps one user's profile out of another's reach.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ProfileStoreTests : IAsyncLifetime
{
    private readonly DbContextOptions<AppDbContext> _options;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(
        2026, 12, 8, 12, 0, 0, TimeSpan.Zero));

    public ProfileStoreTests(PostgresFixture postgres)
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
    public async Task Get_Finds_NothingBeforeTheFirstSave()
    {
        var user = await SeedUserAsync();
        using var context = CreateContext(user);

        var profile = await CreateStore(context).GetAsync(TestContext.Current.CancellationToken);

        Assert.Null(profile);
    }

    [Fact]
    public async Task Save_Creates_TheProfileAndReadsItBack()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Draft());

        using var context = CreateContext(user);
        var profile = await CreateStore(context).GetAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(profile);
        Assert.Equal(user, profile.UserId);
        Assert.Equal(JobSeniority.Mid, profile.TargetSeniority);
        Assert.Equal([JobHiringModel.Pj, JobHiringModel.Eor], profile.PreferredHiringModels);
        Assert.Equal(_clock.GetUtcNow(), profile.CreatedAt);
    }

    /// <summary>
    /// The weighted skills survive the round trip through the JSON column with their canonical keys,
    /// their display names and their optional years — including the skill that has none.
    /// </summary>
    [Fact]
    public async Task Save_Stores_EverySkillWithItsWeightAndYears()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Draft());

        using var context = CreateContext(user);
        var profile = await CreateStore(context).GetAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(profile);
        Assert.Collection(
            profile.Skills,
            skill =>
            {
                Assert.Equal(SkillKey.From("C#"), skill.Key);
                Assert.Equal("C#", skill.DisplayName);
                Assert.Equal(5, skill.Weight);
                Assert.Equal(7, skill.Years);
            },
            skill =>
            {
                Assert.Equal(SkillKey.From("PostgreSQL"), skill.Key);
                Assert.Equal("PostgreSQL", skill.DisplayName);
                Assert.Equal(3, skill.Weight);
                Assert.Null(skill.Years);
            });
    }

    /// <summary>
    /// What actually landed in the column. A profile that round-tripped through the application
    /// would pass every other test here while writing the key as a nested object, which is a shape
    /// nothing else could read and a migration to undo later.
    /// </summary>
    [Fact]
    public async Task Save_Writes_TheSkillsAsAFlatJsonArray()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Draft());

        using var context = CreateContext(user);

        var json = await context.Database
            .SqlQuery<string>($"""
                SELECT "Skills"::text AS "Value" FROM "Profiles" WHERE "UserId" = {user}
                """)
            .SingleAsync(TestContext.Current.CancellationToken);

        // Compacted first: jsonb decides its own spacing when it renders back to text, and that
        // is not what this test is about.
        var compact = json.Replace(" ", string.Empty, StringComparison.Ordinal);

        Assert.Contains("\"Key\":\"csharp\"", compact, StringComparison.Ordinal);
        Assert.Contains("\"Weight\":5", compact, StringComparison.Ordinal);
        // The shape the converter exists to avoid: SkillKey written as {"Value":"csharp"}, a
        // wrapper in every row that no reader wants and a migration to undo later.
        Assert.DoesNotContain("Value", compact, StringComparison.Ordinal);
    }

    /// <summary>
    /// A save that changes nothing leaves the row alone, so <see cref="Profile.UpdatedAt"/> keeps
    /// meaning "when the profile last changed" rather than "when it was last submitted".
    /// </summary>
    [Fact]
    public async Task Save_Leaves_UpdatedAtAloneWhenNothingChanged()
    {
        var user = await SeedUserAsync();
        var first = await SaveAsync(user, Draft());

        _clock.Advance(TimeSpan.FromDays(1));
        var second = await SaveAsync(user, Draft());

        Assert.Equal(first.UpdatedAt, second.UpdatedAt);
    }

    [Fact]
    public async Task Save_Moves_UpdatedAtWhenSomethingChanged()
    {
        var user = await SeedUserAsync();
        var first = await SaveAsync(user, Draft());

        _clock.Advance(TimeSpan.FromDays(1));
        var second = await SaveAsync(
            user,
            Draft() with { Skills = [ProfileSkill.Create("Go", 4)] });

        Assert.Equal(_clock.GetUtcNow(), second.UpdatedAt);
        Assert.NotEqual(first.UpdatedAt, second.UpdatedAt);
        Assert.Equal(first.CreatedAt, second.CreatedAt);
        Assert.Equal(first.Id, second.Id);
    }

    /// <summary>
    /// The flag the caller recomputes the scores from.
    /// </summary>
    /// <remarks>
    /// Reported rather than inferred from <see cref="Profile.UpdatedAt"/>, which the caller would
    /// have to have remembered the previous value of. A first save counts as a change whatever the
    /// draft held: there was no profile before and there is one now.
    /// </remarks>
    [Fact]
    public async Task Save_Reports_WhetherAnythingChanged()
    {
        var user = await SeedUserAsync();

        var first = await SaveAndReportAsync(user, Draft());
        var repeat = await SaveAndReportAsync(user, Draft());
        var edited = await SaveAndReportAsync(
            user,
            Draft() with { Skills = [ProfileSkill.Create("Go", 4)] });

        Assert.True(first.Changed);
        Assert.False(repeat.Changed);
        Assert.True(edited.Changed);
    }

    /// <summary>
    /// A first save of an empty draft is still a change. Nothing moved inside the profile, but a
    /// profile now exists where none did, and what depends on one has nothing it is still right
    /// about.
    /// </summary>
    [Fact]
    public async Task Save_Reports_AChange_OnAFirstEmptyProfile()
    {
        var user = await SeedUserAsync();

        var saved = await SaveAndReportAsync(user, new ProfileDraft());

        Assert.True(saved.Changed);
    }

    /// <summary>
    /// A second save replaces the skills rather than appending to them. The JSON column is written
    /// whole, and a profile that accumulated every skill ever typed would be nobody's profile.
    /// </summary>
    [Fact]
    public async Task Save_Replaces_TheSkillsInsteadOfAddingToThem()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, Draft());

        var updated = await SaveAsync(
            user,
            new ProfileDraft { Skills = [ProfileSkill.Create("Go", 4)] });

        Assert.Equal(["go"], updated.Skills.Select(skill => skill.Key.Value));
        Assert.Null(updated.TargetSeniority);
        Assert.Empty(updated.PreferredHiringModels);
    }

    /// <summary>
    /// Security rule 3, for this entity: a profile belongs to exactly one user, and the other user
    /// cannot see it, cannot overwrite it, and gets a row of their own instead.
    /// </summary>
    [Fact]
    public async Task OneUsersProfile_Is_InvisibleToAnother()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        await SaveAsync(owner, Draft());

        using var context = CreateContext(other);
        var seen = await CreateStore(context).GetAsync(TestContext.Current.CancellationToken);

        Assert.Null(seen);
    }

    [Fact]
    public async Task EachUser_Gets_TheirOwnProfile()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();

        var mine = await SaveAsync(owner, Draft());
        var theirs = await SaveAsync(
            other,
            new ProfileDraft { Skills = [ProfileSkill.Create("Go", 2)] });

        Assert.NotEqual(mine.Id, theirs.Id);
        Assert.Equal(owner, mine.UserId);
        Assert.Equal(other, theirs.UserId);

        using var context = CreateContext(owner);
        var reread = await CreateStore(context).GetAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(reread);
        Assert.Equal(["csharp", "postgresql"], reread.Skills.Select(skill => skill.Key.Value));
    }

    /// <summary>
    /// With no authenticated user there is nobody to own the row, and the store says so rather than
    /// writing one that the filter would then hide from everyone.
    /// </summary>
    [Fact]
    public async Task Save_Refuses_WithoutAnAuthenticatedUser()
    {
        using var context = CreateContext(null);
        var store = CreateStore(context);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SaveAsync(Draft(), TestContext.Current.CancellationToken));
    }

    private static ProfileDraft Draft() => new()
    {
        TargetSeniority = JobSeniority.Mid,
        PreferredHiringModels = [JobHiringModel.Pj, JobHiringModel.Eor],
        Skills = [ProfileSkill.Create("C#", 5, 7), ProfileSkill.Create("postgres", 3)],
    };

    private async Task<Profile> SaveAsync(Guid user, ProfileDraft draft) =>
        (await SaveAndReportAsync(user, draft)).Profile;

    private async Task<ProfileSaved> SaveAndReportAsync(Guid user, ProfileDraft draft)
    {
        using var context = CreateContext(user);

        return await CreateStore(context).SaveAsync(draft, TestContext.Current.CancellationToken);
    }

    private ProfileStore CreateStore(AppDbContext context) => new(context, _clock);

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
