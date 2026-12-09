using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.UnitTests.Catalog;

namespace Vaga.Lumi.UnitTests.Interests;

/// <summary>
/// What a delivery pass does with each answer the provider can give.
/// </summary>
/// <remarks>
/// The rules being checked are the ones that decide how much of somebody's budget a bad minute
/// costs, and whether a decision is ever quietly dropped. Fakes rather than a database: none of
/// this is about storage, and a test that needed a container to assert "a 404 is not retried"
/// would be asserting the container.
/// </remarks>
public sealed class InterestDispatcherTests
{
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task An_EmptyOutbox_IsNotSaved()
    {
        var outbox = new FakeOutbox();
        var publisher = new FakePublisher();

        var report = await DispatchAsync(outbox, publisher);

        Assert.True(report.IsEmpty);
        Assert.Equal(0, outbox.Saves);
        Assert.Empty(publisher.Sent);
    }

    [Fact]
    public async Task A_HiddenJob_IsSentAsAPut()
    {
        var outbox = new FakeOutbox(Hidden("dotnet-dev"));
        var publisher = new FakePublisher();

        var report = await DispatchAsync(outbox, publisher);

        Assert.Equal(("dotnet-dev", true), Assert.Single(publisher.Sent));
        Assert.Equal(1, report.Delivered);
        Assert.Equal(1, outbox.Saves);
        Assert.True(outbox.Rows[0].Interest.HiddenDelivered);
        Assert.False(outbox.Rows[0].Interest.DeliveryPending);
    }

    /// <summary>
    /// The undo has to go out too. A pass that only ever sent "hide" would leave the provider
    /// holding a job the person has already put back on their list.
    /// </summary>
    [Fact]
    public async Task An_UnhiddenJob_IsSentAsAWithdrawal()
    {
        var row = Hidden("go-dev");
        row.Interest.RecordDelivered(hiddenAsSent: true, Now);
        row.Interest.Apply(JobInterestAction.Unhide, Now.AddMinutes(1));

        var publisher = new FakePublisher();

        await DispatchAsync(new FakeOutbox(row), publisher);

        Assert.Equal(("go-dev", false), Assert.Single(publisher.Sent));
        Assert.False(row.Interest.HiddenDelivered);
    }

    /// <summary>
    /// A slug the provider does not know cannot become one by being asked again, and it says
    /// nothing about the next row. The pass gives up on it and carries on.
    /// </summary>
    [Theory]
    [InlineData(JobInterestDeliveryFailure.JobUnknown)]
    [InlineData(JobInterestDeliveryFailure.Refused)]
    public async Task A_PermanentFailure_StopsThatRowAndNothingElse(
        JobInterestDeliveryFailure failure)
    {
        var outbox = new FakeOutbox(Hidden("gone"), Hidden("fine"));
        var publisher = new FakePublisher();
        publisher.Answer("gone", InterestDeliveryResult.Failed(failure));

        var report = await DispatchAsync(outbox, publisher);

        Assert.Equal(2, publisher.Sent.Count);
        Assert.Equal(1, report.GaveUp);
        Assert.Equal(1, report.Delivered);
        Assert.True(outbox.Rows[0].Interest.DeliveryGaveUp);
        Assert.Equal(failure, outbox.Rows[0].Interest.DeliveryFailure);
    }

    /// <summary>
    /// The provider being unreachable for one row means it is unreachable for the next, so the
    /// pass stops rather than spending a call per row to find out. What is left stays due.
    /// </summary>
    [Fact]
    public async Task An_UnreachableProvider_EndsThePassAfterOneCall()
    {
        var outbox = new FakeOutbox(Hidden("first"), Hidden("second"));
        var publisher = new FakePublisher();
        publisher.Answer("first", InterestDeliveryResult.Failed(
            JobInterestDeliveryFailure.Unavailable));

        var report = await DispatchAsync(outbox, publisher);

        Assert.Single(publisher.Sent);
        Assert.Equal(1, report.Retrying);
        Assert.Equal(1, outbox.Rows[0].Interest.DeliveryAttempts);
        Assert.NotNull(outbox.Rows[0].Interest.DeliveryDueAt);

        // Untouched, and still due: the next poll finds it where it was.
        Assert.Equal(0, outbox.Rows[1].Interest.DeliveryAttempts);
        Assert.Equal(Now, outbox.Rows[1].Interest.DeliveryDueAt);
    }

    /// <summary>
    /// The attempt budget is what turns an outage into a decision somebody has to be told about,
    /// rather than a retry that runs for ever.
    /// </summary>
    [Fact]
    public async Task The_LastAllowedAttempt_GivesUp()
    {
        var row = Hidden("stubborn");

        for (var attempt = 1; attempt < Policy.MaxAttempts; attempt++)
        {
            row.Interest.RecordDeliveryFailure(
                JobInterestDeliveryFailure.Unavailable,
                Now,
                TimeSpan.FromMinutes(1));
        }

        var outbox = new FakeOutbox(row);
        var publisher = new FakePublisher();
        publisher.Answer("stubborn", InterestDeliveryResult.Failed(
            JobInterestDeliveryFailure.Unavailable));

        var report = await DispatchAsync(outbox, publisher);

        Assert.Equal(1, report.GaveUp);
        Assert.Equal(0, report.Retrying);
        Assert.True(row.Interest.DeliveryGaveUp);
    }

    /// <summary>
    /// Nothing can be delivered for this account, so the rest of the batch is put off instead of
    /// spending a call each to learn the same thing — and none of it counts against the rows.
    /// </summary>
    [Theory]
    [InlineData(JobInterestDeliveryFailure.TokenRejected)]
    [InlineData(JobInterestDeliveryFailure.AccountWithoutAccess)]
    [InlineData(JobInterestDeliveryFailure.NoCredential)]
    public async Task An_AccountWideFailure_PutsTheWholeBatchOff(
        JobInterestDeliveryFailure failure)
    {
        var outbox = new FakeOutbox(Hidden("one"), Hidden("two"), Hidden("three"));
        var publisher = new FakePublisher();
        publisher.Answer("one", InterestDeliveryResult.Failed(failure));

        var report = await DispatchAsync(outbox, publisher);

        Assert.Single(publisher.Sent);
        Assert.Equal(3, report.Deferred);
        Assert.Equal(1, outbox.Saves);

        foreach (var row in outbox.Rows)
        {
            Assert.Equal(0, row.Interest.DeliveryAttempts);
            Assert.Equal(failure, row.Interest.DeliveryFailure);
            Assert.Equal(Now.Add(Policy.BlockedDelay), row.Interest.DeliveryDueAt);
            Assert.False(row.Interest.DeliveryGaveUp);
        }
    }

    /// <summary>
    /// A rate limit is the provider asking for a specific pause, and ignoring it is how a client
    /// turns one 429 into several.
    /// </summary>
    [Fact]
    public async Task A_RateLimit_WaitsAsLongAsItWasAskedTo()
    {
        var outbox = new FakeOutbox(Hidden("one"), Hidden("two"));
        var publisher = new FakePublisher();
        publisher.Answer("one", InterestDeliveryResult.Failed(
            JobInterestDeliveryFailure.RateLimited,
            TimeSpan.FromSeconds(90)));

        var report = await DispatchAsync(outbox, publisher);

        Assert.Equal(2, report.Deferred);
        Assert.Equal(Now.AddSeconds(90), outbox.Rows[0].Interest.DeliveryDueAt);
        Assert.Equal(Now.AddSeconds(90), outbox.Rows[1].Interest.DeliveryDueAt);
    }

    /// <summary>
    /// A 429 without a usable hint still has to wait for something rather than for nothing.
    /// </summary>
    [Fact]
    public async Task A_RateLimitWithNoHint_FallsBackToTheBaseDelay()
    {
        var outbox = new FakeOutbox(Hidden("one"));
        var publisher = new FakePublisher();
        publisher.Answer("one", InterestDeliveryResult.Failed(
            JobInterestDeliveryFailure.RateLimited));

        await DispatchAsync(outbox, publisher);

        Assert.Equal(Now.Add(Policy.BaseDelay), outbox.Rows[0].Interest.DeliveryDueAt);
    }

    /// <summary>
    /// Everything the pass learned is written once, at the end, including when it stopped early.
    /// A give-up that was not saved would be tried again for ever.
    /// </summary>
    /// <summary>
    /// The button is pressed again while the request is out.
    /// </summary>
    /// <remarks>
    /// What is recorded has to be what was <em>sent</em>, not what the row says when the answer
    /// comes back. Reading the row instead would write down a delivery of the new value that
    /// never happened, leave nothing pending, and let the provider sit one decision behind for
    /// ever with every column claiming it was up to date.
    /// </remarks>
    [Fact]
    public async Task A_DecisionChangedDuringTheCall_IsNotClaimedAsDelivered()
    {
        var row = Hidden("racing");
        var publisher = new FakePublisher
        {
            // Runs between the call going out and its answer being recorded.
            WhileInFlight = () => row.Interest.Apply(JobInterestAction.Unhide, Now),
        };

        await DispatchAsync(new FakeOutbox(row), publisher);

        Assert.Equal(("racing", true), Assert.Single(publisher.Sent));

        // The provider was told "hidden" and it is true that it was told so.
        Assert.True(row.Interest.HiddenDelivered);

        // And the decision that overtook it is queued rather than lost.
        Assert.False(row.Interest.Hidden);
        Assert.True(row.Interest.DeliveryPending);
        Assert.Equal(Now, row.Interest.DeliveryDueAt);
    }

    [Fact]
    public async Task A_PassThatStoppedEarly_IsStillSaved()
    {
        var outbox = new FakeOutbox(Hidden("one"), Hidden("two"));
        var publisher = new FakePublisher();
        publisher.Answer("one", InterestDeliveryResult.Failed(
            JobInterestDeliveryFailure.Unavailable));

        await DispatchAsync(outbox, publisher);

        Assert.Equal(1, outbox.Saves);
    }

    [Fact]
    public async Task The_BatchSize_IsTheOneThePolicySets()
    {
        var outbox = new FakeOutbox(Hidden("one"));

        await DispatchAsync(outbox, new FakePublisher());

        Assert.Equal(Policy.BatchSize, outbox.AskedFor);
    }

    [Fact]
    public void The_Dispatcher_RefusesMissingDependencies()
    {
        var outbox = new FakeOutbox();
        var publisher = new FakePublisher();

        Assert.Throws<ArgumentNullException>(
            () => new InterestDispatcher(null!, publisher, Policy, TimeProvider.System));
        Assert.Throws<ArgumentNullException>(
            () => new InterestDispatcher(outbox, null!, Policy, TimeProvider.System));
        Assert.Throws<ArgumentNullException>(
            () => new InterestDispatcher(outbox, publisher, null!, TimeProvider.System));
        Assert.Throws<ArgumentNullException>(
            () => new InterestDispatcher(outbox, publisher, Policy, null!));
    }

    private static readonly InterestDeliveryPolicy Policy = new();

    private static Task<InterestDeliveryReport> DispatchAsync(
        FakeOutbox outbox,
        FakePublisher publisher) =>
        new InterestDispatcher(
            outbox,
            publisher,
            Policy,

            // Frozen, so every due time in an assertion is an offset from one readable instant.
            new AdvancingTimeProvider(Now, TimeSpan.Zero))
            .DeliverAsync(TestContext.Current.CancellationToken);

    /// <summary>A job hidden just now and never delivered, which is what being due looks like.</summary>
    private static DueInterestDelivery Hidden(string slug)
    {
        var interest = JobInterest.For(User, Guid.CreateVersion7(Now), Now);
        interest.Apply(JobInterestAction.Hide, Now);

        return new DueInterestDelivery(interest, slug);
    }

    private sealed class FakeOutbox : IInterestOutbox
    {
        public FakeOutbox(params DueInterestDelivery[] rows) => Rows = rows;

        public DueInterestDelivery[] Rows { get; }

        public int Saves { get; private set; }

        public int AskedFor { get; private set; }

        public Task<IReadOnlyList<DueInterestDelivery>> ListDueAsync(
            int limit,
            CancellationToken cancellationToken)
        {
            AskedFor = limit;

            return Task.FromResult<IReadOnlyList<DueInterestDelivery>>(Rows);
        }

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            Saves++;

            return Task.CompletedTask;
        }
    }

    private sealed class FakePublisher : IInterestPublisher
    {
        private readonly Dictionary<string, InterestDeliveryResult> _answers = [];

        public List<(string Slug, bool Hidden)> Sent { get; } = [];

        /// <summary>What happens between the call going out and its answer arriving.</summary>
        public Action? WhileInFlight { get; init; }

        public void Answer(string slug, InterestDeliveryResult result) => _answers[slug] = result;

        public Task<InterestDeliveryResult> PublishHiddenAsync(
            string slug,
            bool hidden,
            CancellationToken cancellationToken)
        {
            Sent.Add((slug, hidden));

            WhileInFlight?.Invoke();

            return Task.FromResult(_answers.TryGetValue(slug, out var answer)
                ? answer
                : InterestDeliveryResult.Delivered);
        }
    }
}
