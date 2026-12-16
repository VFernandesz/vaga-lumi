using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Resumes;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// One pass of the generator for one account: what it makes, what it records when it cannot, and
/// that one bad row does not cost the others their turn.
/// </summary>
public sealed class TailoringDispatcherTests
{
    private static readonly Guid User = Guid.Parse("2f4b2f8a-6c0f-4f7a-9f1a-0a6d1e3c5b70");
    private static readonly Guid Job = Guid.Parse("7a1c9e40-3b2d-4f6e-8a5b-1c2d3e4f5a6b");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly SkillKey CSharp = SkillKey.From("C#");

    [Fact]
    public async Task A_Pending_Generation_Becomes_APdf()
    {
        var world = new World();
        var row = world.Pending(baseVersion: 1, jobSkills: [CSharp]);

        var report = await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TailoringReport(Ready: 1, Failed: 0), report);
        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Equal(TailoredFileKey.For(row.Id), row.FileKey);
        Assert.Equal(World.Pdf.Length, row.FileSize);
        Assert.Equal(World.Pdf, world.Files.Written[TailoredFileKey.For(row.Id)]);
        Assert.Equal(Now, row.CompletedAt);
    }

    /// <summary>
    /// The generation is tailored, not copied: the row keeps the document the rule produced, with
    /// the line about the job's skill first and the line about nothing it asks for left out.
    /// </summary>
    [Fact]
    public async Task What_IsPrinted_IsTheTailoredDocument()
    {
        var world = new World();
        var row = world.Pending(baseVersion: 1, jobSkills: [CSharp]);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["Subi a API em C#", "Liderei a migração"],
            row.Document!.Experience[0].Bullets.Select(bullet => bullet.Text));
        Assert.Equal(row.Document, world.Renderer.Drawn.Single());
        Assert.Equal([CSharp], row.Matched);
        Assert.Equal(1, row.DroppedBullets);
    }

    /// <summary>
    /// The version recorded when the request was made, not whatever is current when the worker
    /// gets to it: somebody asked to tailor the résumé they were looking at.
    /// </summary>
    [Fact]
    public async Task It_Tailors_TheVersionThatWasAskedFor_NotTheCurrentOne()
    {
        var world = new World();
        world.Resumes.Add(2, "Ana Souza Lima");
        var row = world.Pending(baseVersion: 1, jobSkills: [CSharp]);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Ana Souza", row.Document!.Header.FullName);
    }

    /// <summary>
    /// A foreign key makes this unreachable against the real database. The state exists so a row
    /// that somehow lost its version ends, rather than being picked up again at every poll.
    /// </summary>
    [Fact]
    public async Task A_BaseVersionThatIsGone_Ends_TheGeneration()
    {
        var world = new World();
        var row = world.Pending(baseVersion: 7, jobSkills: [CSharp]);

        var report = await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TailoringReport(Ready: 0, Failed: 1), report);
        Assert.Equal(TailoringFailure.BaseResumeMissing, row.Failure);
        Assert.Empty(world.Renderer.Drawn);
        Assert.Empty(world.Files.Written);
    }

    /// <summary>
    /// A document the renderer cannot draw fails that row and only that row: the next one in the
    /// batch still gets its PDF.
    /// </summary>
    [Fact]
    public async Task A_RenderFailure_Ends_OneRow_AndThePassGoesOn()
    {
        var world = new World();
        var broken = world.Pending(baseVersion: 1, jobSkills: [CSharp]);
        var fine = world.Pending(baseVersion: 1, jobSkills: [CSharp]);
        world.Renderer.FailFor = 1;

        var report = await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TailoringReport(Ready: 1, Failed: 1), report);
        Assert.Equal(TailoringFailure.RenderFailed, broken.Failure);
        Assert.False(world.Files.Written.ContainsKey(TailoredFileKey.For(broken.Id)));
        Assert.Equal(TailoringStatus.Ready, fine.Status);
    }

    [Fact]
    public async Task A_VolumeThatCannotBeWritten_Ends_TheGeneration()
    {
        var world = new World();
        var row = world.Pending(baseVersion: 1, jobSkills: [CSharp]);
        world.Files.Throw = new IOException("No space left on device");

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TailoringFailure.StorageFailed, row.Failure);
        Assert.Null(row.FileKey);
    }

    /// <summary>
    /// Only storage conditions are recorded as a storage failure. Anything else is a bug, and it
    /// reaches the runner — which logs it — with the row still pending for the next pass, rather
    /// than being filed under a reason that is not true.
    /// </summary>
    [Fact]
    public async Task An_UnexpectedStorageError_Leaves_TheRowPending()
    {
        var world = new World();
        var row = world.Pending(baseVersion: 1, jobSkills: [CSharp]);
        world.Files.Throw = new InvalidOperationException("not a storage condition");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken));

        Assert.Equal(TailoringStatus.Pending, row.Status);
    }

    /// <summary>
    /// Saved as each one ends, so a later row throwing cannot cost the earlier ones their work.
    /// </summary>
    [Fact]
    public async Task Each_Generation_IsSaved_AsItEnds()
    {
        var world = new World();
        world.Pending(baseVersion: 1, jobSkills: [CSharp]);
        world.Pending(baseVersion: 7, jobSkills: [CSharp]);
        world.Pending(baseVersion: 1, jobSkills: [CSharp]);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, world.Backlog.Saves);
    }

    [Fact]
    public async Task It_Asks_ForNoMoreThanTheBatch()
    {
        var world = new World();
        world.Policy.BatchSize = 2;

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, world.Backlog.LimitAsked);
    }

    [Fact]
    public async Task Nothing_Pending_IsAnEmptyPass()
    {
        var world = new World();

        var report = await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.True(report.IsEmpty);
        Assert.Equal(0, world.Backlog.Saves);
    }

    private sealed class World
    {
        public static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D];

        public World() => Resumes.Add(1, "Ana Souza");

        public FakeBacklog Backlog { get; } = new();

        public FakeResumes Resumes { get; } = new();

        public FakeRenderer Renderer { get; } = new();

        public FakeFiles Files { get; } = new();

        public TailoringPolicy Policy { get; } = new();

        public TailoredResume Pending(int baseVersion, IReadOnlyList<SkillKey> jobSkills)
        {
            var row = TailoredResume.Request(User, Job, baseVersion, TailoringMethod.Rules, Now);
            Backlog.Rows.Add(new PendingTailoring(row, jobSkills, "Dev", null));

            return row;
        }

        public TailoringDispatcher Dispatcher() =>
            new(Backlog, Resumes, Renderer, Files, Policy, new FixedTime(Now));
    }

    private sealed class FakeBacklog : ITailoringBacklog
    {
        public List<PendingTailoring> Rows { get; } = [];

        public int Saves { get; private set; }

        public int LimitAsked { get; private set; }

        public Task<IReadOnlyList<PendingTailoring>> ListPendingAsync(
            int limit,
            CancellationToken cancellationToken)
        {
            LimitAsked = limit;

            return Task.FromResult<IReadOnlyList<PendingTailoring>>([.. Rows.Take(limit)]);
        }

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            Saves++;

            return Task.CompletedTask;
        }
    }

    private sealed class FakeResumes : IResumeStore
    {
        private readonly Dictionary<int, ResumeVersion> _versions = [];

        public void Add(int version, string name)
        {
            var document = ResumeDocument.Create(
                ResumeHeader.Create(name),
                experience:
                [
                    ResumeExperience.Create(
                        "Acme",
                        "Dev",
                        YearMonth.Of(2024, 3),
                        end: null,
                        [
                            ResumeBullet.Create("Escrevi o serviço em Go", ["Go"]),
                            ResumeBullet.Create("Liderei a migração"),
                            ResumeBullet.Create("Subi a API em C#", ["C#"]),
                        ]),
                ]);

            var first = ResumeVersion.First(User, document, Now);
            var numbered = first;

            for (var step = 1; step < version; step++)
            {
                numbered = numbered.Next(document, Now);
            }

            _versions[version] = numbered;
        }

        public Task<ResumeVersion?> GetAsync(int version, CancellationToken cancellationToken) =>
            Task.FromResult(_versions.GetValueOrDefault(version));

        public Task<ResumeVersion?> GetCurrentAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ResumeVersion?>(_versions.MaxBy(entry => entry.Key).Value);

        public Task<ResumeHistory> ListAsync(ResumeHistoryQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The generator never lists versions.");

        public Task<ResumeSaved> SaveAsync(ResumeDocument document, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The generator never writes a résumé.");
    }

    private sealed class FakeRenderer : IResumeRenderer
    {
        private int _calls;

        public List<ResumeDocument> Drawn { get; } = [];

        /// <summary>Which call, counting from 1, throws. Zero for none.</summary>
        public int FailFor { get; set; }

        public byte[] Render(ResumeDocument document)
        {
            _calls++;

            if (_calls == FailFor)
            {
                throw new InvalidOperationException("Glyph not available in any font.");
            }

            Drawn.Add(document);

            return World.Pdf;
        }
    }

    private sealed class FakeFiles : IFileStorage
    {
        public Dictionary<string, byte[]> Written { get; } = [];

        public Exception? Throw { get; set; }

        public Task WriteAsync(string key, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Written[key] = content.ToArray();

            return Task.CompletedTask;
        }

        // The dispatcher only writes; a read from it would be a bug worth failing on.
        public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The dispatcher never reads a file back.");
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
