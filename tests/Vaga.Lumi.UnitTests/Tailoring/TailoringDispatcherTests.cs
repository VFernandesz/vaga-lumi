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

    private const string GoodAnswer =
        """{"bullets":[{"id":"b1","text":"Desenvolvi a API em C#"},{"id":"b2","text":"Conduzi a migração"}]}""";

    [Fact]
    public async Task Manual_Rewords_FromThePastedAnswer_AndNeverCallsTheModel()
    {
        var world = new World();
        world.Rewriter.Configured = false;
        var row = await world.PendingManual("Aqui está:\n```json\n" + GoodAnswer + "\n```\nBoa sorte!", jobSkills: [CSharp]);

        var report = await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TailoringReport(Ready: 1, Failed: 0), report);
        Assert.Empty(world.Rewriter.Prompts);
        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Equal(
            ["Desenvolvi a API em C#", "Conduzi a migração"],
            row.Document!.Experience[0].Bullets.Select(bullet => bullet.Text));
        Assert.Equal(2, row.RewrittenBullets);
        Assert.Null(row.Model);
        Assert.Null(row.ManualAnswer);
    }

    [Fact]
    public async Task Manual_FailsAsSelectionChanged_WhenTheJobChangedAfterThePaste()
    {
        var world = new World();
        var row = await world.PendingManual(GoodAnswer, jobSkills: [CSharp, SkillKey.From("Go")], pastedFor: [CSharp]);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TailoringStatus.Failed, row.Status);
        Assert.Equal(TailoringFailure.SelectionChanged, row.Failure);
        Assert.Empty(world.Renderer.Drawn);
        Assert.Null(row.ManualAnswer);
    }

    [Theory]
    [InlineData("não sei")]
    [InlineData("""{"bullets":[{"id":"b1","text":"só uma"}]}""")]
    public async Task Manual_FailsAsOutputInvalid_WhenTheAnswerIsNotTheShape(string answer)
    {
        var world = new World();
        var row = await world.PendingManual(answer, jobSkills: [CSharp]);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TailoringFailure.ModelOutputInvalid, row.Failure);
        Assert.Null(row.ManualAnswer);
        Assert.Empty(world.Renderer.Drawn);
    }

    /// <summary>
    /// An answer about other lines — plain ids, or ids tagged for other text — is not used, even
    /// when it names as many lines as were sent.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("0000")]
    public async Task Manual_FailsAsOutputInvalid_ForAnAnswerAboutOtherLines(string tagAs)
    {
        var world = new World();
        var row = await world.PendingManual(GoodAnswer, jobSkills: [CSharp], tagAs: tagAs);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TailoringFailure.ModelOutputInvalid, row.Failure);
        Assert.Empty(world.Renderer.Drawn);
    }

    [Fact]
    public async Task Manual_KeepsTheOriginal_OfALineThatFailsTheCheck()
    {
        var world = new World();
        var row = await world.PendingManual(
            """{"bullets":[{"id":"b1","text":"Desenvolvi a API em C# para 3 milhões de pedidos"},{"id":"b2","text":"Conduzi a migração"}]}""",
            jobSkills: [CSharp]);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Equal(
            ["Subi a API em C#", "Conduzi a migração"],
            row.Document!.Experience[0].Bullets.Select(bullet => bullet.Text));
        Assert.Equal(1, row.RewrittenBullets);
    }

    [Fact]
    public async Task Llm_GoodAnswer_IsReadyWithRewrittenText()
    {
        var world = new World();
        var row = world.PendingLlm(jobSkills: [CSharp]);
        world.Rewriter.Answers.Enqueue(Answered(GoodAnswer, new ModelUsage(300, 40, Estimated: false)));

        var report = await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TailoringReport(Ready: 1, Failed: 0), report);
        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Equal(
            ["Desenvolvi a API em C#", "Conduzi a migração"],
            row.Document!.Experience[0].Bullets.Select(bullet => bullet.Text));
        Assert.Equal(row.Document, world.Renderer.Drawn.Single());
        Assert.Equal(2, row.RewrittenBullets);
        Assert.Equal("test-model", row.Model);
        Assert.Equal(300, row.InputTokens);
        Assert.Equal(40, row.OutputTokens);
        Assert.False(row.TokensEstimated);
    }

    [Fact]
    public async Task Llm_Prompt_Carries_TheRulesSelection_TheTitle_AndTheAdvert()
    {
        var world = new World();
        world.PendingLlm(jobSkills: [CSharp], advert: "Vaga para APIs");
        world.Rewriter.Answers.Enqueue(Answered(GoodAnswer, new ModelUsage(1, 1, Estimated: false)));

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        var prompt = world.Rewriter.Prompts.Single();
        Assert.Contains("Subi a API em C#", prompt.User, StringComparison.Ordinal);
        Assert.Contains("Liderei a migração", prompt.User, StringComparison.Ordinal);
        Assert.DoesNotContain("Escrevi o serviço em Go", prompt.User, StringComparison.Ordinal);
        Assert.Contains("Desenvolvedora", prompt.User, StringComparison.Ordinal);
        Assert.Contains("Vaga para APIs", prompt.User, StringComparison.Ordinal);
        Assert.DoesNotContain("Ana Souza", prompt.User, StringComparison.Ordinal);
    }

    /// <summary>
    /// Only the kept lines leave the server. Everything else in the résumé is personal or copied by
    /// code, and a provider has no use for it.
    /// </summary>
    [Fact]
    public async Task Llm_Prompt_Carries_Nothing_Of_TheResume_But_TheKeptLines()
    {
        var world = new World();
        world.PendingLlm(jobSkills: [CSharp]);
        world.Rewriter.Answers.Enqueue(Answered(GoodAnswer, new ModelUsage(1, 1, Estimated: false)));

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        var prompt = world.Rewriter.Prompts.Single();
        var sent = prompt.System + prompt.User;

        foreach (var secret in new[]
        {
            "Ana Souza", "Cabeçalho Sigiloso", "Recife", "ana@example.invalid", "0000-0000",
            "Resumo que fica em casa", "Acme Pagamentos", "Engenheira Plena",
            "Universidade Federal", "Ciência da Computação", "2015", "2024",
        })
        {
            Assert.DoesNotContain(secret, sent, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Llm_OneBadLine_KeepsItsOriginal()
    {
        var world = new World();
        var row = world.PendingLlm(jobSkills: [CSharp]);
        world.Rewriter.Answers.Enqueue(Answered(
            """{"bullets":[{"id":"b1","text":"Desenvolvi a API em C#"},{"id":"b2","text":"Conduzi a migração para PostgreSQL"}]}""",
            new ModelUsage(1, 1, Estimated: false)));

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Equal(
            ["Desenvolvi a API em C#", "Liderei a migração"],
            row.Document!.Experience[0].Bullets.Select(bullet => bullet.Text));
        Assert.Equal(1, row.RewrittenBullets);
    }

    [Theory]
    [InlineData("não é JSON")]
    [InlineData("""{"bullets":[{"id":"b1","text":"só uma"}]}""")]
    public async Task Llm_UnusableAnswer_FailsModelOutputInvalid_AndRecordsUsage(string answer)
    {
        var world = new World();
        var row = world.PendingLlm(jobSkills: [CSharp]);
        world.Rewriter.Answers.Enqueue(Answered(answer, new ModelUsage(100, 10, Estimated: false)));

        var report = await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TailoringReport(Ready: 0, Failed: 1), report);
        Assert.Equal(TailoringFailure.ModelOutputInvalid, row.Failure);
        Assert.Equal(100, row.InputTokens);
        Assert.Equal(10, row.OutputTokens);
        Assert.Empty(world.Renderer.Drawn);
        Assert.Empty(world.Files.Written);
    }

    [Fact]
    public async Task Llm_Unavailable_FailsModelUnavailable_AndNextRowRuns()
    {
        var world = new World();
        var first = world.PendingLlm(jobSkills: [CSharp]);
        var second = world.PendingLlm(jobSkills: [CSharp]);
        world.Rewriter.Answers.Enqueue(new BulletRewriteResult(BulletRewriteStatus.Unavailable, "test-model", null, ModelUsage.None));
        world.Rewriter.Answers.Enqueue(Answered(GoodAnswer, new ModelUsage(1, 1, Estimated: false)));

        var report = await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TailoringReport(Ready: 1, Failed: 1), report);
        Assert.Equal(TailoringFailure.ModelUnavailable, first.Failure);
        Assert.Equal(0, first.InputTokens);
        Assert.Equal(0, first.OutputTokens);
        Assert.Equal(TailoringStatus.Ready, second.Status);
    }

    /// <summary>
    /// A rules row stays pending on an unexpected error and is tried again. A model row cannot:
    /// every try is a paid call, and the next pass would make it again, every few seconds.
    /// </summary>
    [Fact]
    public async Task Llm_AnUnexpectedErrorAfterTheCall_EndsTheRow_SoTheModelIsNotAskedAgain()
    {
        var world = new World();
        var row = world.PendingLlm(jobSkills: [CSharp]);
        world.Rewriter.Answers.Enqueue(Answered(GoodAnswer, new ModelUsage(300, 40, Estimated: false)));
        world.Files.Throw = new InvalidOperationException("not a storage condition");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken));

        Assert.Equal(TailoringStatus.Failed, row.Status);
        Assert.Equal(TailoringFailure.Interrupted, row.Failure);
        Assert.Equal(300, row.InputTokens);
        Assert.Equal(1, world.Backlog.Saves);

        world.Files.Throw = null;
        world.Backlog.Rows.RemoveAll(item => item.Row.Status != TailoringStatus.Pending);
        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Single(world.Rewriter.Prompts);
    }

    [Fact]
    public async Task Llm_NotConfigured_FailsPendingRows()
    {
        var world = new World { Rewriter = { Configured = false } };
        var row = world.PendingLlm(jobSkills: [CSharp]);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TailoringStatus.Failed, row.Status);
        Assert.Equal(TailoringFailure.ModelUnavailable, row.Failure);
        Assert.Empty(world.Rewriter.Prompts);
    }

    [Fact]
    public async Task Llm_NoUsage_RecordsEstimate()
    {
        var world = new World();
        var row = world.PendingLlm(jobSkills: [CSharp]);
        world.Rewriter.Answers.Enqueue(Answered(GoodAnswer, new ModelUsage(500, 60, Estimated: true)));

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.True(row.TokensEstimated);
        Assert.Equal(500, row.InputTokens);
    }

    [Fact]
    public async Task Rules_Row_NeverCallsRewriter()
    {
        var world = new World();
        var row = world.Pending(baseVersion: 1, jobSkills: [CSharp]);

        await world.Dispatcher().GenerateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TailoringStatus.Ready, row.Status);
        Assert.Empty(world.Rewriter.Prompts);
        Assert.Null(row.Model);
        Assert.Null(row.RewrittenBullets);
    }

    private static BulletRewriteResult Answered(string answer, ModelUsage usage) =>
        new(BulletRewriteStatus.Answered, "test-model", answer, usage);

    private sealed class World
    {
        public static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D];

        public World() => Resumes.Add(1, "Ana Souza");

        public FakeBacklog Backlog { get; } = new();

        public FakeResumes Resumes { get; } = new();

        public FakeRenderer Renderer { get; } = new();

        public FakeFiles Files { get; } = new();

        public TailoringPolicy Policy { get; } = new();

        public FakeRewriter Rewriter { get; } = new();

        public TailoredResume PendingLlm(IReadOnlyList<SkillKey> jobSkills, string? advert = null)
        {
            var row = TailoredResume.Request(User, Job, 1, TailoringMethod.Llm, Now);
            Backlog.Rows.Add(new PendingTailoring(row, jobSkills, "Desenvolvedora Backend", advert));

            return row;
        }

        public async Task<TailoredResume> PendingManual(
            string answer,
            IReadOnlyList<SkillKey> jobSkills,
            IReadOnlyList<SkillKey>? pastedFor = null,
            string? tagAs = null)
        {
            // The fingerprint the screen would have been given for the skills the job had when the
            // prompt was copied, which is what the API checked before creating the row.
            var version = await Resumes.GetAsync(1, CancellationToken.None);
            var selected = ResumeTailor.ByRules(version!.Document, pastedFor ?? jobSkills).Document;
            var tag = BulletIds.TagFor(selected);
            var prompt = ManualPrompt.For("Desenvolvedora Backend", pastedFor ?? jobSkills, null, BulletIds.Enumerate(selected, tag));

            // The answers below are written with plain ids; an assistant answers with the ids the
            // prompt showed, so they are tagged the way it would — or, for a test, some other way.
            var suffix = (tagAs ?? tag) is { Length: > 0 } used ? "-" + used : string.Empty;
            var tagged = System.Text.RegularExpressions.Regex.Replace(answer, "\"id\":\"(b\\d+)\"", "\"id\":\"$1" + suffix + "\"");

            var row = TailoredResume.RequestManual(User, Job, 1, tagged, prompt.Fingerprint, Now);
            Backlog.Rows.Add(new PendingTailoring(row, jobSkills, "Desenvolvedora Backend", null));

            return row;
        }

        public TailoredResume Pending(int baseVersion, IReadOnlyList<SkillKey> jobSkills)
        {
            var row = TailoredResume.Request(User, Job, baseVersion, TailoringMethod.Rules, Now);
            Backlog.Rows.Add(new PendingTailoring(row, jobSkills, "Dev", null));

            return row;
        }

        public TailoringDispatcher Dispatcher() =>
            new(Backlog, Resumes, Renderer, Files, Rewriter, Policy, new FixedTime(Now));
    }

    private sealed class FakeRewriter : IBulletRewriter
    {
        public bool Configured { get; set; } = true;

        public Queue<BulletRewriteResult> Answers { get; } = new();

        public List<ChatPrompt> Prompts { get; } = [];

        public bool IsConfigured => Configured;

        public Task<BulletRewriteResult> RewriteAsync(ChatPrompt prompt, CancellationToken cancellationToken)
        {
            Prompts.Add(prompt);

            return Task.FromResult(Answers.Dequeue());
        }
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
                ResumeHeader.Create(name, "Cabeçalho Sigiloso", "Recife", "ana@example.invalid", "+55 81 0000-0000"),
                summary: "Resumo que fica em casa",
                experience:
                [
                    ResumeExperience.Create(
                        "Acme Pagamentos",
                        "Engenheira Plena",
                        YearMonth.Of(2024, 3),
                        end: null,
                        [
                            ResumeBullet.Create("Escrevi o serviço em Go", ["Go"]),
                            ResumeBullet.Create("Liderei a migração"),
                            ResumeBullet.Create("Subi a API em C#", ["C#"]),
                        ]),
                ],
                education: [ResumeEducation.Create("Universidade Federal", "Ciência da Computação", YearMonth.Of(2015, 2))]);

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
