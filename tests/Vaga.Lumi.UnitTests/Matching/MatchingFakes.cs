using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Profiles;

namespace Vaga.Lumi.UnitTests.Matching;

/// <summary>
/// A profile store holding one answer, counting how often it was asked.
/// </summary>
internal sealed class FakeProfileStore : IProfileStore
{
    private readonly Profile? _profile;

    public FakeProfileStore(Profile? profile) => _profile = profile;

    public int Reads { get; private set; }

    public Task<Profile?> GetAsync(CancellationToken cancellationToken)
    {
        Reads++;

        return Task.FromResult(_profile);
    }

    public Task<ProfileSaved> SaveAsync(ProfileDraft draft, CancellationToken cancellationToken) =>
        throw new NotSupportedException("A recalculation never writes the profile.");
}

/// <summary>
/// A catalogue that serves a fixed list in batches, recording the keyset it was asked from.
/// </summary>
/// <remarks>
/// The paging is implemented for real — ordered by id, everything after the cursor — because the
/// walk is the behaviour under test. A fake that ignored the cursor and returned the same page
/// twice would make an infinite loop look like a passing test.
/// </remarks>
internal sealed class FakeJobCatalogue : IJobCatalogStore
{
    private readonly List<Job> _jobs;

    public FakeJobCatalogue(IEnumerable<Job> jobs) => _jobs = [.. jobs.OrderBy(job => job.Id)];

    public List<Guid?> Cursors { get; } = [];

    public Task<IReadOnlyList<Job>> ListBatchAsync(
        Guid? after,
        int take,
        CancellationToken cancellationToken)
    {
        Cursors.Add(after);

        IReadOnlyList<Job> batch =
        [
            .. _jobs
                .Where(job => after is null || job.Id.CompareTo(after.Value) > 0)
                .Take(take),
        ];

        return Task.FromResult(batch);
    }

    public Task<JobUpsertCounts> UpsertAsync(
        IReadOnlyList<CatalogJob> jobs,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("A recalculation never writes the catalogue.");

    public Task<int> CloseJobsNotSeenAsync(
        DateTimeOffset seenAt,
        DateTimeOffset closedAt,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("A recalculation never closes a job.");
}

/// <summary>
/// A match store that remembers every score it was handed.
/// </summary>
/// <remarks>
/// Reports everything as created, which keeps the arithmetic in the tests obvious: the
/// insert-versus-update decision belongs to the real store and is tested against a real database.
/// </remarks>
internal sealed class RecordingJobMatchStore : IJobMatchStore
{
    public List<ScoredJob> Scores { get; } = [];

    public List<int> BatchSizes { get; } = [];

    public List<DateTimeOffset> ComputedAtPerCall { get; } = [];

    public Task<JobMatchCounts> UpsertAsync(
        IReadOnlyList<ScoredJob> scores,
        DateTimeOffset computedAt,
        CancellationToken cancellationToken)
    {
        Scores.AddRange(scores);
        BatchSizes.Add(scores.Count);
        ComputedAtPerCall.Add(computedAt);

        return Task.FromResult(new JobMatchCounts(scores.Count, 0, 0));
    }
}
