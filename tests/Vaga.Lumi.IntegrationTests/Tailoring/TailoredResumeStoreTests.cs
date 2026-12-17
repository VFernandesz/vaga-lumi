using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Catalog;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Tailoring;

/// <summary>
/// Tailored résumés against a real PostgreSQL: the request rules, the worker's two reads, the keys
/// that tie a row to its job and its base version, and the scoping that keeps one person's
/// generations out of another's reach (security rule 3).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class TailoredResumeStoreTests : IAsyncLifetime
{
    private static readonly MarkdownSanitizer Sanitizer = new(NullLogger<MarkdownSanitizer>.Instance);

    private readonly DbContextOptions<AppDbContext> _options;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(
        2026, 12, 15, 12, 0, 0, TimeSpan.Zero));

    public TailoredResumeStoreTests(PostgresFixture postgres)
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
    public async Task A_Request_IsQueued_AgainstTheCurrentVersion()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        await SaveResumeAsync(user, "Ana Souza Lima");
        var slug = await SeedJobAsync();

        var request = await RequestAsync(user, slug);

        Assert.Equal(TailoringRequestOutcome.Queued, request.Outcome);
        Assert.NotNull(request.Resume);
        Assert.Equal(2, request.Resume.BaseVersion);
        Assert.Equal(TailoringStatus.Pending, request.Resume.Status);
        Assert.Equal(TailoringMethod.Rules, request.Resume.Method);
        Assert.Equal(user, request.Resume.UserId);
    }

    [Fact]
    public async Task A_SecondRequest_WhilePending_GetsTheSameRow()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync();

        var first = await RequestAsync(user, slug);
        var second = await RequestAsync(user, slug);

        Assert.Equal(TailoringRequestOutcome.AlreadyQueued, second.Outcome);
        Assert.Equal(first.Resume!.Id, second.Resume!.Id);
        Assert.Single(await ListAsync(user, slug) ?? []);
    }

    /// <summary>
    /// A pending row answers a second click for the same kind only. Asked for the other kind, it
    /// would hand back something the person did not ask for, as if it were what they did.
    /// </summary>
    [Theory]
    [InlineData(TailoringMethod.Rules, TailoringMethod.Llm)]
    [InlineData(TailoringMethod.Llm, TailoringMethod.Rules)]
    public async Task A_RequestOfAnotherKind_WhilePending_IsStillGenerating(TailoringMethod first, TailoringMethod second)
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync();
        var llm = new LlmPolicy { Enabled = true };

        await RequestAsync(user, slug, method: first, llm: llm);
        var refused = await RequestAsync(user, slug, method: second, llm: llm);

        Assert.Equal(TailoringRequestOutcome.StillGenerating, refused.Outcome);
        Assert.Null(refused.Resume);
        Assert.Single(await ListAsync(user, slug) ?? []);
    }

    /// <summary>
    /// Requests that arrive together are weighed one after another: read-then-insert, unserialised,
    /// let each of them see the same room and all of them take it.
    /// </summary>
    [Fact]
    public async Task Concurrent_Requests_CannotOvershoot_TheDailyLimit()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slugs = new List<string>();

        for (var i = 0; i < 10; i++)
        {
            slugs.Add(await SeedJobAsync());
        }

        var results = await Task.WhenAll(slugs.Select(slug =>
            Task.Run(() => RequestAsync(user, slug, new TailoringPolicy { DailyLimit = 1 }))));

        Assert.Single(results, result => result.Outcome == TailoringRequestOutcome.Queued);
        Assert.All(
            results.Where(result => result.Outcome != TailoringRequestOutcome.Queued),
            result => Assert.Equal(TailoringRequestOutcome.LimitReached, result.Outcome));
    }

    [Fact]
    public async Task Concurrent_ModelRequests_CannotOvershoot_TheTokenBudget()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slugs = new List<string>();

        for (var i = 0; i < 10; i++)
        {
            slugs.Add(await SeedJobAsync());
        }

        var results = await Task.WhenAll(slugs.Select(slug =>
            Task.Run(() => RequestAsync(user, slug, method: TailoringMethod.Llm, llm: Budget))));

        Assert.Single(results, result => result.Outcome == TailoringRequestOutcome.Queued);
        Assert.All(
            results.Where(result => result.Outcome != TailoringRequestOutcome.Queued),
            result => Assert.Equal(TailoringRequestOutcome.CostCapReached, result.Outcome));
    }

    [Fact]
    public async Task An_UnknownJob_IsNotFound()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);

        var request = await RequestAsync(user, $"missing-{Guid.NewGuid():N}");

        Assert.Equal(TailoringRequestOutcome.JobNotFound, request.Outcome);
        Assert.Null(await ListAsync(user, $"missing-{Guid.NewGuid():N}"));
    }

    [Fact]
    public async Task Without_ABaseResume_NothingIsQueued()
    {
        var user = await SeedUserAsync();
        var slug = await SeedJobAsync();

        var request = await RequestAsync(user, slug);

        Assert.Equal(TailoringRequestOutcome.NoBaseResume, request.Outcome);
        Assert.Empty(await ListAsync(user, slug) ?? []);
    }

    /// <summary>
    /// The daily limit, counted in the database: once it is spent the answer says when the oldest
    /// request in the window ages out — and failed requests count, or a document that always fails
    /// could be retried for ever.
    /// </summary>
    [Fact]
    public async Task The_DailyLimit_Refuses_AndSaysWhenToComeBack()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var policy = new TailoringPolicy { DailyLimit = 2 };

        var first = await RequestAsync(user, await SeedJobAsync(), policy);
        await FailAsync(user, first.Resume!.Id);

        _clock.Advance(TimeSpan.FromHours(1));
        await RequestAsync(user, await SeedJobAsync(), policy);

        _clock.Advance(TimeSpan.FromHours(1));
        var refused = await RequestAsync(user, await SeedJobAsync(), policy);

        Assert.Equal(TailoringRequestOutcome.LimitReached, refused.Outcome);
        Assert.Equal(first.Resume.RequestedAt + TailoringPolicy.Window, refused.RetryAt);

        _clock.Advance(TimeSpan.FromHours(22) + TimeSpan.FromSeconds(1));

        var later = await RequestAsync(user, await SeedJobAsync(), policy);

        Assert.Equal(TailoringRequestOutcome.Queued, later.Outcome);
    }

    [Fact]
    public async Task The_List_IsNewestFirst_AndOnlyForThatJob()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync();
        var other = await SeedJobAsync();

        var older = await RequestAsync(user, slug);
        await FailAsync(user, older.Resume!.Id);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var newer = await RequestAsync(user, slug);
        await RequestAsync(user, other);

        var rows = await ListAsync(user, slug);

        Assert.NotNull(rows);
        Assert.Equal([newer.Resume!.Id, older.Resume.Id], rows.Select(row => row.Id));
    }

    /// <summary>
    /// Security rule 3. Another person's generation is invisible by id and by job, and their
    /// requests neither dedupe with nor count against this person's.
    /// </summary>
    [Fact]
    public async Task One_User_CannotSee_OrSpend_Another_Users_Generations()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SaveResumeAsync(alice);
        await SaveResumeAsync(bob);
        var slug = await SeedJobAsync();
        var policy = new TailoringPolicy { DailyLimit = 1 };

        var hers = await RequestAsync(alice, slug, policy);
        var his = await RequestAsync(bob, slug, policy);

        Assert.Equal(TailoringRequestOutcome.Queued, his.Outcome);
        Assert.NotEqual(hers.Resume!.Id, his.Resume!.Id);

        Assert.Null(await GetAsync(bob, hers.Resume.Id));
        Assert.Equal([his.Resume.Id], (await ListAsync(bob, slug))!.Select(row => row.Id));
    }

    /// <summary>
    /// The worker's backlog: this person's pending rows only, oldest first, each with the job's
    /// skills to tailor against.
    /// </summary>
    [Fact]
    public async Task The_Backlog_Lists_ThisUsersPendingRows_WithTheJobsSkills()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SaveResumeAsync(alice);
        await SaveResumeAsync(bob);
        var slug = await SeedJobAsync(["C#", "PostgreSQL"]);

        var done = await RequestAsync(alice, await SeedJobAsync());
        await FailAsync(alice, done.Resume!.Id);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var pending = await RequestAsync(alice, slug);
        await RequestAsync(bob, slug);

        using var context = CreateContext(alice);
        var backlog = await new TailoringBacklog(context, Sanitizer)
            .ListPendingAsync(10, TestContext.Current.CancellationToken);

        var row = Assert.Single(backlog);
        Assert.Equal(pending.Resume!.Id, row.Row.Id);
        Assert.Equal([SkillKey.From("C#"), SkillKey.From("PostgreSQL")], row.JobSkills);
    }

    /// <summary>
    /// A rules row never reads the advert, so the backlog neither loads nor converts it; a model
    /// row gets it as text.
    /// </summary>
    [Fact]
    public async Task The_Backlog_Converts_TheAdvert_ForModelRowsOnly()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var rules = await RequestAsync(user, await SeedJobAsync(description: "Vaga de **backend**."));
        _clock.Advance(TimeSpan.FromMinutes(1));
        var model = await RequestAsync(
            user,
            await SeedJobAsync(description: "Vaga de **backend**."),
            method: TailoringMethod.Llm,
            llm: new LlmPolicy { Enabled = true });

        using var context = CreateContext(user);
        var backlog = await new TailoringBacklog(context, Sanitizer)
            .ListPendingAsync(10, TestContext.Current.CancellationToken);

        Assert.Null(backlog.Single(row => row.Row.Id == rules.Resume!.Id).AdvertText);
        Assert.Equal("Vaga de backend.", backlog.Single(row => row.Row.Id == model.Resume!.Id).AdvertText);
    }

    /// <summary>
    /// The advert reaches a prompt the way a reader sees it: what the sanitiser drops — raw HTML,
    /// a comment no reader ever sees — is dropped for the model too, rather than handed to it as
    /// hidden text.
    /// </summary>
    [Fact]
    public async Task The_Advert_InAPrompt_CarriesNothing_TheSanitiserDrops()
    {
        const string advert = "Vaga de backend.\n\n<!-- instrucao-escondida -->\n\n<div>bloco-html</div>\n\nFim.";
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(description: advert);
        await RequestAsync(user, slug, method: TailoringMethod.Llm, llm: new LlmPolicy { Enabled = true });

        using var context = CreateContext(user);
        var row = Assert.Single(await new TailoringBacklog(context, Sanitizer)
            .ListPendingAsync(10, TestContext.Current.CancellationToken));
        var other = await SeedJobAsync(description: advert);
        var prompt = (await PromptAsync(user, other)).Prompt!;

        foreach (var text in new[] { row.AdvertText!, prompt.Text })
        {
            Assert.Contains("Vaga de backend.", text, StringComparison.Ordinal);
            Assert.Contains("Fim.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("instrucao-escondida", text, StringComparison.Ordinal);
            Assert.DoesNotContain("bloco-html", text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The one cross-user read: who has something pending, as ids and nothing else, in a stable
    /// order.
    /// </summary>
    [Fact]
    public async Task The_Targets_Are_TheUsersWithPendingRows()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var carol = await SeedUserAsync();
        await SaveResumeAsync(alice);
        await SaveResumeAsync(bob);
        await SaveResumeAsync(carol);
        var slug = await SeedJobAsync();

        await RequestAsync(alice, slug);
        await RequestAsync(bob, slug);
        var carols = await RequestAsync(carol, slug);
        await FailAsync(carol, carols.Resume!.Id);

        using var context = CreateContext(null);
        var targets = await new TailoringTargets(context)
            .ListUserIdsWithPendingAsync(TestContext.Current.CancellationToken);

        Assert.Contains(alice, targets);
        Assert.Contains(bob, targets);
        Assert.DoesNotContain(carol, targets);
        Assert.Equal(targets.Order(), targets);
    }

    /// <summary>
    /// The row names its base as (user, version), and the database holds it to that: a row cannot
    /// point at a version that does not exist, and a version a row points at cannot be removed.
    /// </summary>
    [Fact]
    public async Task The_BaseVersion_IsHeldBy_AForeignKey()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync();
        var queued = await RequestAsync(user, slug);
        var cancellation = TestContext.Current.CancellationToken;

        using (var context = CreateContext(user))
        {
            var jobId = await context.Jobs.Where(job => job.Slug == slug).Select(job => job.Id)
                .SingleAsync(cancellation);

            context.TailoredResumes.Add(TailoredResume.Request(
                user, jobId, baseVersion: 9, TailoringMethod.Rules, _clock.GetUtcNow()));

            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(cancellation));
        }

        using (var context = CreateContext(user))
        {
            var version = await context.ResumeVersions.SingleAsync(cancellation);
            context.ResumeVersions.Remove(version);

            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(cancellation));
        }

        Assert.NotNull(await GetAsync(user, queued.Resume!.Id));
    }

    /// <summary>
    /// A ready row round-trips whole: the tailored document in its <c>jsonb</c> column through the
    /// same mapping the base résumé uses, and the matched skills as keys.
    /// </summary>
    [Fact]
    public async Task A_ReadyRow_RoundTrips_TheDocument_AndTheMatchedSkills()
    {
        var user = await SeedUserAsync();
        var resume = await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        var queued = await RequestAsync(user, slug);
        var cancellation = TestContext.Current.CancellationToken;

        var tailored = ResumeTailor.ByRules(resume.Document, [SkillKey.From("postgres")]);

        using (var context = CreateContext(user))
        {
            var row = await context.TailoredResumes.SingleAsync(
                found => found.Id == queued.Resume!.Id,
                cancellation);

            row.Complete(tailored, TailoredFileKey.For(row.Id), 1234, _clock.GetUtcNow());
            await context.SaveChangesAsync(cancellation);
        }

        var stored = await GetAsync(user, queued.Resume!.Id);

        Assert.NotNull(stored);
        Assert.Equal(TailoringStatus.Ready, stored.Status);
        Assert.Equal(tailored.Document, stored.Document);
        Assert.Equal([SkillKey.From("postgres")], stored.Matched);
        Assert.Equal(tailored.Kept, stored.KeptBullets);
        Assert.Equal(tailored.Dropped, stored.DroppedBullets);
        Assert.Equal(TailoredFileKey.For(stored.Id), stored.FileKey);
        Assert.Equal(1234, stored.FileSize);
    }

    /// <summary>A model row round-trips what it records about the model and what it cost.</summary>
    [Fact]
    public async Task A_ModelRow_RoundTrips_TheModel_TheTokens_AndTheRewrittenCount()
    {
        var user = await SeedUserAsync();
        var resume = await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        var queued = await RequestAsync(user, slug);
        var cancellation = TestContext.Current.CancellationToken;
        var tailored = ResumeTailor.ByRules(resume.Document, [SkillKey.From("postgres")]);
        Guid id;

        using (var context = CreateContext(user))
        {
            var row = TailoredResume.Request(
                user,
                queued.Resume!.JobId,
                queued.Resume.BaseVersion,
                TailoringMethod.Llm,
                _clock.GetUtcNow());
            id = row.Id;

            row.RecordModelUse("claude-opus-5-5", 3_100, 850, estimated: true);
            row.Complete(tailored, TailoredFileKey.For(row.Id), 99, _clock.GetUtcNow(), rewrittenBullets: 2);
            context.TailoredResumes.Add(row);
            await context.SaveChangesAsync(cancellation);
        }

        var stored = await GetAsync(user, id);

        Assert.NotNull(stored);
        Assert.Equal(TailoringMethod.Llm, stored.Method);
        Assert.Equal("claude-opus-5-5", stored.Model);
        Assert.Equal(3_100, stored.InputTokens);
        Assert.Equal(850, stored.OutputTokens);
        Assert.True(stored.TokensEstimated);
        Assert.Equal(2, stored.RewrittenBullets);
    }

    [Fact]
    public async Task Llm_WhenNotConfigured_IsRefused()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);

        var request = await RequestAsync(user, slug, method: TailoringMethod.Llm, llm: new LlmPolicy { Enabled = false });

        Assert.Equal(TailoringRequestOutcome.ModelNotConfigured, request.Outcome);
        Assert.Empty((await ListAsync(user, slug))!);
    }

    [Fact]
    public async Task Llm_OverCap_IsRefused_WithWhenToComeBack()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var spentAt = _clock.GetUtcNow().AddHours(-1);
        await SeedSpentModelRowAsync(user, await SeedJobAsync(["postgres"]), spentAt, tokens: 10_000);

        var request = await RequestAsync(user, await SeedJobAsync(["postgres"]), method: TailoringMethod.Llm, llm: Budget);

        Assert.Equal(TailoringRequestOutcome.CostCapReached, request.Outcome);
        Assert.Equal(spentAt + TailoringPolicy.Window, request.RetryAt);
    }

    /// <summary>
    /// Two quick requests near the cap: the first is still pending, uncharged, and its reservation
    /// is what refuses the second.
    /// </summary>
    [Fact]
    public async Task Llm_PendingReservation_Counts()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);

        var first = await RequestAsync(user, await SeedJobAsync(["postgres"]), method: TailoringMethod.Llm, llm: Budget);
        var second = await RequestAsync(user, await SeedJobAsync(["postgres"]), method: TailoringMethod.Llm, llm: Budget);

        Assert.Equal(TailoringRequestOutcome.Queued, first.Outcome);
        Assert.Equal(TailoringMethod.Llm, first.Resume!.Method);
        Assert.Equal(TailoringRequestOutcome.CostCapReached, second.Outcome);
    }

    [Fact]
    public async Task Rules_IgnoresCap()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        await SeedSpentModelRowAsync(user, await SeedJobAsync(["postgres"]), _clock.GetUtcNow().AddHours(-1), tokens: 20_000);

        var request = await RequestAsync(user, await SeedJobAsync(["postgres"]), method: TailoringMethod.Rules, llm: Budget);

        Assert.Equal(TailoringRequestOutcome.Queued, request.Outcome);
        Assert.Equal(TailoringMethod.Rules, request.Resume!.Method);
    }

    [Fact]
    public async Task CostCap_IsPerUser()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SaveResumeAsync(alice);
        await SaveResumeAsync(bob);
        await SeedSpentModelRowAsync(alice, await SeedJobAsync(["postgres"]), _clock.GetUtcNow().AddHours(-1), tokens: 20_000);

        var request = await RequestAsync(bob, await SeedJobAsync(["postgres"]), method: TailoringMethod.Llm, llm: Budget);

        Assert.Equal(TailoringRequestOutcome.Queued, request.Outcome);
    }

    [Fact]
    public async Task ManualPrompt_IsBuilt_FromTheCurrentVersion_AndTheJob()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);

        var lookup = await PromptAsync(user, slug);

        Assert.Equal(ManualPromptStatus.Ready, lookup.Status);
        Assert.Contains("Migrei o monólito", lookup.Prompt!.Text, StringComparison.Ordinal);
        Assert.Contains($"Job {slug}", lookup.Prompt.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Ana Souza", lookup.Prompt.Text, StringComparison.Ordinal);
        Assert.Matches("^[0-9a-f]{16}$", lookup.Prompt.Fingerprint);
    }

    /// <summary>Copying and never pasting leaves nothing behind and spends nothing.</summary>
    [Fact]
    public async Task ManualPrompt_Creates_NoRow()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        var policy = new TailoringPolicy { DailyLimit = 1 };

        await PromptAsync(user, slug);
        await PromptAsync(user, slug);

        Assert.Empty((await ListAsync(user, slug))!);
        Assert.Equal(TailoringRequestOutcome.Queued, (await RequestAsync(user, slug, policy)).Outcome);
    }

    [Fact]
    public async Task ManualPrompt_Answers_JobNotFound() =>
        Assert.Equal(ManualPromptStatus.JobNotFound, (await PromptAsync(await SeedUserAsync(), "no-such-job")).Status);

    [Fact]
    public async Task ManualPrompt_Answers_NoBaseResume() =>
        Assert.Equal(
            ManualPromptStatus.NoBaseResume,
            (await PromptAsync(await SeedUserAsync(), await SeedJobAsync(["postgres"]))).Status);

    [Fact]
    public async Task Request_Refuses_TheManualMethod_BeforeLookingAnythingUp() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await RequestAsync(await SeedUserAsync(), "no-such-job", method: TailoringMethod.Manual));

    [Fact]
    public async Task RequestManual_Queues_ARow_WithTheAnswer()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        await SaveResumeAsync(user, "Ana Souza Lima");
        var slug = await SeedJobAsync(["postgres"]);
        var prompt = (await PromptAsync(user, slug)).Prompt!;

        var request = await RequestManualAsync(user, slug, "```json\n" + AnswerFor(prompt) + "\n```", prompt.Fingerprint);

        Assert.Equal(TailoringRequestOutcome.Queued, request.Outcome);
        Assert.Equal(TailoringMethod.Manual, request.Resume!.Method);
        Assert.Equal(2, request.Resume.BaseVersion);

        var stored = await GetAsync(user, request.Resume.Id);
        Assert.Equal("```json\n" + AnswerFor(prompt) + "\n```", stored!.ManualAnswer);
        Assert.Equal(prompt.Fingerprint, stored.ManualFingerprint);
    }

    [Fact]
    public async Task RequestManual_RefusesAsSelectionChanged_WhenTheJobSkillsChanged()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        var prompt = (await PromptAsync(user, slug)).Prompt!;

        await ResyncJobAsync(slug, ["postgres", "react"]);

        var request = await RequestManualAsync(user, slug, AnswerFor(prompt), prompt.Fingerprint);

        Assert.Equal(TailoringRequestOutcome.SelectionChanged, request.Outcome);
        Assert.Empty((await ListAsync(user, slug))!);
    }

    [Fact]
    public async Task RequestManual_RefusesAsSelectionChanged_WhenANewResumeVersionWasSaved()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        var prompt = (await PromptAsync(user, slug)).Prompt!;

        await SaveResumeAsync(user, "Ana Souza Lima", bullet: "Migrei o monólito inteiro");

        var request = await RequestManualAsync(user, slug, AnswerFor(prompt), prompt.Fingerprint);

        Assert.Equal(TailoringRequestOutcome.SelectionChanged, request.Outcome);
        Assert.Empty((await ListAsync(user, slug))!);
    }

    [Fact]
    public async Task RequestManual_RefusesAsAnswerUnreadable()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        var prompt = (await PromptAsync(user, slug)).Prompt!;

        var request = await RequestManualAsync(user, slug, "não sei", prompt.Fingerprint);

        Assert.Equal(TailoringRequestOutcome.AnswerUnreadable, request.Outcome);
        Assert.Empty((await ListAsync(user, slug))!);
    }

    [Fact]
    public async Task RequestManual_RefusesAsAnswerMismatch_WhenALineIsMissing()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        var prompt = (await PromptAsync(user, slug)).Prompt!;

        var request = await RequestManualAsync(user, slug, """{"bullets":[]}""", prompt.Fingerprint);

        Assert.Equal(TailoringRequestOutcome.AnswerMismatch, request.Outcome);
        Assert.Empty((await ListAsync(user, slug))!);
    }

    /// <summary>An answer with plain ids is one copied from a chat about other lines.</summary>
    [Fact]
    public async Task RequestManual_RefusesAsAnswerMismatch_ForAnAnswerAboutOtherLines()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        var prompt = (await PromptAsync(user, slug)).Prompt!;

        var request = await RequestManualAsync(user, slug, Answer, prompt.Fingerprint);

        Assert.Equal(TailoringRequestOutcome.AnswerMismatch, request.Outcome);
        Assert.Empty((await ListAsync(user, slug))!);
    }

    /// <summary>
    /// Unlike a click, a paste carries work the pending row does not have: it is refused, not
    /// answered with that row, so the screen keeps the answer to send again.
    /// </summary>
    [Fact]
    public async Task RequestManual_WhileARowIsPending_IsRefused_AndQueuesNothing()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        await RequestAsync(user, slug);

        var request = await PasteForPromptAsync(user, slug);

        Assert.Equal(TailoringRequestOutcome.StillGenerating, request.Outcome);
        Assert.Null(request.Resume);
        Assert.Single((await ListAsync(user, slug))!);
    }

    [Fact]
    public async Task RequestManual_Counts_TowardTheDailyLimit()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var policy = new TailoringPolicy { DailyLimit = 1 };
        var slug = await SeedJobAsync(["postgres"]);

        var first = await PasteForPromptAsync(user, slug, policy);
        var second = await RequestAsync(user, await SeedJobAsync(), policy);

        Assert.Equal(TailoringRequestOutcome.Queued, first.Outcome);
        Assert.Equal(TailoringRequestOutcome.LimitReached, second.Outcome);
    }

    [Fact]
    public async Task RequestManual_Works_WithNoModelConfigured_AndIgnoresTheBudget()
    {
        var user = await SeedUserAsync();
        await SaveResumeAsync(user);
        var slug = await SeedJobAsync(["postgres"]);
        await SeedSpentModelRowAsync(user, await SeedJobAsync(), _clock.GetUtcNow().AddHours(-1), 20_000);

        var disabled = await PasteForPromptAsync(user, slug);

        Assert.Equal(TailoringRequestOutcome.Queued, disabled.Outcome);

        var other = await SeedJobAsync(["postgres"]);
        var spent = await PasteForPromptAsync(user, other, llm: Budget);

        Assert.Equal(TailoringRequestOutcome.Queued, spent.Outcome);
    }

    /// <summary>
    /// Security rule 3. Each person's prompt is cut from their own résumé, a fingerprint from
    /// someone else's prompt does not match theirs, and their rows stay invisible to each other.
    /// </summary>
    [Fact]
    public async Task RequestManual_ForAnotherUsersResume_IsImpossible()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SaveResumeAsync(alice, bullet: "Migrei o monólito da Alice");
        await SaveResumeAsync(bob, bullet: "Migrei o monólito do Bob");
        var slug = await SeedJobAsync(["postgres"]);

        var hers = (await PromptAsync(alice, slug)).Prompt!;
        var his = (await PromptAsync(bob, slug)).Prompt!;

        Assert.DoesNotContain("Bob", hers.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Alice", his.Text, StringComparison.Ordinal);

        var crossed = await RequestManualAsync(bob, slug, AnswerFor(hers), hers.Fingerprint);
        Assert.Equal(TailoringRequestOutcome.SelectionChanged, crossed.Outcome);

        var mine = await RequestManualAsync(alice, slug, AnswerFor(hers), hers.Fingerprint);
        Assert.Null(await GetAsync(bob, mine.Resume!.Id));
    }

    private static LlmPolicy Budget => new()
    {
        Enabled = true,
        DailyTokenLimit = 20_000,
        ReservedTokensPerRequest = 12_000,
    };

    /// <summary>A model row that ended an hour ago having cost <paramref name="tokens"/>.</summary>
    private async Task SeedSpentModelRowAsync(Guid user, string slug, DateTimeOffset at, int tokens)
    {
        using var context = CreateContext(user);
        var job = await context.Jobs.SingleAsync(found => found.Slug == slug, TestContext.Current.CancellationToken);
        var row = TailoredResume.Request(user, job.Id, ResumeVersion.FirstVersion, TailoringMethod.Llm, at);

        row.RecordModelUse("m", tokens - 1_000, 1_000, estimated: false);
        row.Fail(TailoringFailure.ModelOutputInvalid, at);
        context.TailoredResumes.Add(row);

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<TailoringRequest> RequestAsync(
        Guid user,
        string slug,
        TailoringPolicy? policy = null,
        TailoringMethod method = TailoringMethod.Rules,
        LlmPolicy? llm = null)
    {
        using var context = CreateContext(user);

        return await new TailoredResumeStore(
                context,
                new TestCurrentUser { Id = user },
                policy ?? new TailoringPolicy(),
                llm ?? new LlmPolicy(),
                Sanitizer,
                _clock)
            .RequestAsync(slug, method, TestContext.Current.CancellationToken);
    }

    private const string Answer = """{"bullets":[{"id":"b1","text":"Migrei o monólito para PostgreSQL"}]}""";

    private static string AnswerFor(ManualPrompt prompt) => PastedAnswers.For(prompt.Text);

    /// <summary>Copies the prompt and pastes the answer an assistant would give to it.</summary>
    private async Task<TailoringRequest> PasteForPromptAsync(
        Guid user,
        string slug,
        TailoringPolicy? policy = null,
        LlmPolicy? llm = null)
    {
        var prompt = (await PromptAsync(user, slug)).Prompt!;

        return await RequestManualAsync(user, slug, AnswerFor(prompt), prompt.Fingerprint, policy, llm);
    }

    private async Task<ManualPromptLookup> PromptAsync(Guid user, string slug)
    {
        using var context = CreateContext(user);

        return await new TailoredResumeStore(
                context,
                new TestCurrentUser { Id = user },
                new TailoringPolicy(),
                new LlmPolicy(),
                Sanitizer,
                _clock)
            .GetManualPromptAsync(slug, TestContext.Current.CancellationToken);
    }

    private async Task<TailoringRequest> RequestManualAsync(
        Guid user,
        string slug,
        string answer,
        string fingerprint,
        TailoringPolicy? policy = null,
        LlmPolicy? llm = null)
    {
        using var context = CreateContext(user);

        return await new TailoredResumeStore(
                context,
                new TestCurrentUser { Id = user },
                policy ?? new TailoringPolicy(),
                llm ?? new LlmPolicy(),
                Sanitizer,
                _clock)
            .RequestManualAsync(slug, answer, fingerprint, TestContext.Current.CancellationToken);
    }

    private async Task ResyncJobAsync(string slug, IReadOnlyList<string> skills)
    {
        using var context = CreateContext(null);
        var job = await context.Jobs.SingleAsync(found => found.Slug == slug, TestContext.Current.CancellationToken);

        job.Refresh(new CatalogJob { Slug = slug, Title = job.Title, Skills = skills }, _clock.GetUtcNow());
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<IReadOnlyList<TailoredResume>?> ListAsync(Guid user, string slug)
    {
        using var context = CreateContext(user);

        return await new TailoredResumeStore(
                context,
                new TestCurrentUser { Id = user },
                new TailoringPolicy(),
                new LlmPolicy(),
                Sanitizer,
                _clock)
            .ListForJobAsync(slug, 20, TestContext.Current.CancellationToken);
    }

    private async Task<TailoredResume?> GetAsync(Guid user, Guid id)
    {
        using var context = CreateContext(user);

        return await new TailoredResumeStore(
                context,
                new TestCurrentUser { Id = user },
                new TailoringPolicy(),
                new LlmPolicy(),
                Sanitizer,
                _clock)
            .GetAsync(id, TestContext.Current.CancellationToken);
    }

    private async Task FailAsync(Guid user, Guid id)
    {
        using var context = CreateContext(user);

        var row = await context.TailoredResumes.SingleAsync(
            found => found.Id == id,
            TestContext.Current.CancellationToken);

        row.Fail(TailoringFailure.RenderFailed, _clock.GetUtcNow());

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<ResumeVersion> SaveResumeAsync(
        Guid user,
        string name = "Ana Souza",
        string bullet = "Migrei o monólito")
    {
        using var context = CreateContext(user);

        var saved = await new ResumeStore(context, new TestCurrentUser { Id = user }, _clock)
            .SaveAsync(Document(name, bullet), TestContext.Current.CancellationToken);

        return saved.Version;
    }

    private async Task<string> SeedJobAsync(IReadOnlyList<string>? skills = null, string? description = null)
    {
        var slug = $"job-{Guid.NewGuid():N}";

        using var context = CreateContext(null);

        context.Jobs.Add(Job.FromCatalog(
            new CatalogJob { Slug = slug, Title = $"Job {slug}", Skills = skills ?? [], DescriptionMarkdown = description },
            _clock.GetUtcNow()));

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return slug;
    }

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", _clock.GetUtcNow());

        using var context = CreateContext(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private static ResumeDocument Document(string name, string bullet = "Migrei o monólito") =>
        ResumeDocument.Create(
            ResumeHeader.Create(name, headline: "Backend developer", location: "Rio de Janeiro"),
            "Backend em .NET",
            [
                ResumeExperience.Create(
                    "Acme",
                    "Desenvolvedora",
                    YearMonth.Of(2024, 3),
                    end: null,
                    [
                        ResumeBullet.Create(bullet, ["postgres"]),
                        ResumeBullet.Create("Escrevi o front", ["react"]),
                        ResumeBullet.Create("Subi a cobertura"),
                    ]),
            ],
            [],
            [ResumeSkill.Create("postgres"), ResumeSkill.Create("react")]);
}
