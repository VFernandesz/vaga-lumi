using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// A generation's one-step life: asked for, then ready or failed, once.
/// </summary>
public sealed class TailoredResumeTests
{
    private static readonly Guid User = Guid.Parse("2f4b2f8a-6c0f-4f7a-9f1a-0a6d1e3c5b70");
    private static readonly Guid Job = Guid.Parse("7a1c9e40-3b2d-4f6e-8a5b-1c2d3e4f5a6b");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_Request_IsPending_AndRemembers_TheVersionItWasAskedFrom()
    {
        var tailored = Requested();

        Assert.Equal(TailoringStatus.Pending, tailored.Status);
        Assert.Equal(User, tailored.UserId);
        Assert.Equal(Job, tailored.JobId);
        Assert.Equal(3, tailored.BaseVersion);
        Assert.Equal(TailoringMethod.Rules, tailored.Method);
        Assert.Equal(Now, tailored.RequestedAt);
        Assert.Null(tailored.CompletedAt);
        Assert.Null(tailored.Document);
        Assert.Null(tailored.FileKey);
        Assert.NotEqual(Guid.Empty, tailored.Id);
    }

    [Fact]
    public void A_Request_Without_AnOwner_OrAJob_IsRefused()
    {
        Assert.Throws<ArgumentException>(() =>
            TailoredResume.Request(Guid.Empty, Job, 1, TailoringMethod.Rules, Now));
        Assert.Throws<ArgumentException>(() =>
            TailoredResume.Request(User, Guid.Empty, 1, TailoringMethod.Rules, Now));
    }

    [Fact]
    public void A_Request_From_AVersionThatCannotExist_IsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TailoredResume.Request(User, Job, 0, TailoringMethod.Rules, Now));

    [Fact]
    public void A_Request_With_AnUnknownMethod_IsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TailoredResume.Request(User, Job, 1, (TailoringMethod)99, Now));

    /// <summary>
    /// Completing stores the document that was printed beside the PDF, so the row can say what the
    /// file shows without reading it — and without recomputing it under rules that may have moved.
    /// </summary>
    [Fact]
    public void Completing_Keeps_TheDocument_WhatMatched_AndWhereThePdfIs()
    {
        var tailored = Requested();
        var result = Result();

        tailored.Complete(result, "tailored/abc.pdf", 18_198, Now.AddSeconds(4));

        Assert.Equal(TailoringStatus.Ready, tailored.Status);
        Assert.Equal(result.Document, tailored.Document);
        Assert.Equal([SkillKey.From("C#")], tailored.Matched);
        Assert.Equal(1, tailored.KeptBullets);
        Assert.Equal(2, tailored.DroppedBullets);
        Assert.Equal("tailored/abc.pdf", tailored.FileKey);
        Assert.Equal(18_198, tailored.FileSize);
        Assert.Equal(Now.AddSeconds(4), tailored.CompletedAt);
        Assert.Null(tailored.Failure);
    }

    [Fact]
    public void Failing_Records_Why()
    {
        var tailored = Requested();

        tailored.Fail(TailoringFailure.RenderFailed, Now.AddSeconds(1));

        Assert.Equal(TailoringStatus.Failed, tailored.Status);
        Assert.Equal(TailoringFailure.RenderFailed, tailored.Failure);
        Assert.Equal(Now.AddSeconds(1), tailored.CompletedAt);
        Assert.Null(tailored.FileKey);
    }

    /// <summary>
    /// A generation ends once. A ready one keeps pointing at the PDF it produced, and a failed one
    /// stays a record of that attempt — asking again is a new row, not a rewrite of this one.
    /// </summary>
    [Fact]
    public void A_Generation_CannotEnd_Twice()
    {
        var ready = Requested();
        ready.Complete(Result(), "tailored/abc.pdf", 10, Now);

        Assert.Throws<InvalidOperationException>(() =>
            ready.Complete(Result(), "tailored/def.pdf", 10, Now));
        Assert.Throws<InvalidOperationException>(() =>
            ready.Fail(TailoringFailure.RenderFailed, Now));
        Assert.Equal("tailored/abc.pdf", ready.FileKey);

        var failed = Requested();
        failed.Fail(TailoringFailure.RenderFailed, Now);

        Assert.Throws<InvalidOperationException>(() =>
            failed.Complete(Result(), "tailored/abc.pdf", 10, Now));
        Assert.Equal(TailoringStatus.Failed, failed.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Completing_Without_AFileKey_IsRefused(string key) =>
        Assert.ThrowsAny<ArgumentException>(() => Requested().Complete(Result(), key, 10, Now));

    [Fact]
    public void Completing_With_AnEmptyFile_IsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Requested().Complete(Result(), "tailored/abc.pdf", 0, Now));

    [Fact]
    public void Completing_With_AKeyOverTheBound_IsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Requested().Complete(
            Result(),
            new string('a', TailoredResume.FileKeyMaxLength + 1),
            10,
            Now));

    [Fact]
    public void Failing_With_AnUnknownReason_IsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Requested().Fail((TailoringFailure)99, Now));

    [Fact]
    public void A_ModelRow_Records_WhichModel_AndWhatItCost()
    {
        var row = TailoredResume.Request(User, Job, 3, TailoringMethod.Llm, Now);

        row.RecordModelUse("claude-opus-5-5", 3_000, 900, estimated: true);

        Assert.Equal("claude-opus-5-5", row.Model);
        Assert.Equal(3_000, row.InputTokens);
        Assert.Equal(900, row.OutputTokens);
        Assert.True(row.TokensEstimated);
    }

    [Fact]
    public void RecordModelUse_OnRulesRow_Throws() =>
        Assert.Throws<InvalidOperationException>(() =>
            Requested().RecordModelUse("m", 1, 1, estimated: false));

    [Fact]
    public void RecordModelUse_AfterCompletion_Throws()
    {
        var row = TailoredResume.Request(User, Job, 3, TailoringMethod.Llm, Now);
        row.Fail(TailoringFailure.ModelUnavailable, Now);

        Assert.Throws<InvalidOperationException>(() => row.RecordModelUse("m", 1, 1, estimated: false));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    public void RecordModelUse_NegativeTokens_Throws(int input, int output) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TailoredResume.Request(User, Job, 3, TailoringMethod.Llm, Now)
                .RecordModelUse("m", input, output, estimated: false));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void RecordModelUse_WithoutAModelName_Throws(string model) =>
        Assert.ThrowsAny<ArgumentException>(() =>
            TailoredResume.Request(User, Job, 3, TailoringMethod.Llm, Now)
                .RecordModelUse(model, 1, 1, estimated: false));

    [Fact]
    public void RecordModelUse_WithAModelNameOverTheBound_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TailoredResume.Request(User, Job, 3, TailoringMethod.Llm, Now)
                .RecordModelUse(new string('m', TailoredResume.ModelMaxLength + 1), 1, 1, estimated: false));

    [Fact]
    public void Complete_StoresRewrittenCount()
    {
        var row = TailoredResume.Request(User, Job, 3, TailoringMethod.Llm, Now);

        row.Complete(Result(), "tailored/x.pdf", 10, Now, rewrittenBullets: 4);

        Assert.Equal(4, row.RewrittenBullets);
    }

    [Fact]
    public void Complete_OnRulesRow_LeavesRewrittenEmpty()
    {
        var row = Requested();

        row.Complete(Result(), "tailored/x.pdf", 10, Now);

        Assert.Null(row.RewrittenBullets);
    }

    private const string Fingerprint = "0123456789abcdef";

    [Fact]
    public void RequestManual_Keeps_TheAnswer_AndFingerprint()
    {
        var row = Manual();

        Assert.Equal(TailoringMethod.Manual, row.Method);
        Assert.Equal(TailoringStatus.Pending, row.Status);
        Assert.Equal(3, row.BaseVersion);
        Assert.Equal("{\"bullets\":[]}", row.ManualAnswer);
        Assert.Equal(Fingerprint, row.ManualFingerprint);
    }

    [Fact]
    public void Request_Refuses_TheManualMethod() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TailoredResume.Request(User, Job, 1, TailoringMethod.Manual, Now));

    [Fact]
    public void RequestManual_Refuses_AnEmptyAnswer() =>
        Assert.ThrowsAny<ArgumentException>(() =>
            TailoredResume.RequestManual(User, Job, 1, "  ", Fingerprint, Now));

    [Fact]
    public void RequestManual_Refuses_AnAnswerLongerThanTheColumn() =>
        Assert.ThrowsAny<ArgumentException>(() =>
            TailoredResume.RequestManual(
                User, Job, 1, new string('a', TailoredResume.ManualAnswerMaxLength + 1), Fingerprint, Now));

    [Fact]
    public void RequestManual_Refuses_ANulCharacter() =>
        Assert.ThrowsAny<ArgumentException>(() =>
            TailoredResume.RequestManual(User, Job, 1, "{\0}", Fingerprint, Now));

    [Theory]
    [InlineData("ABCDEF0123456789")]
    [InlineData("0123456789abcde")]
    [InlineData("0123456789abcdeg")]
    [InlineData("")]
    public void RequestManual_Refuses_AFingerprintOfTheWrongShape(string fingerprint) =>
        Assert.ThrowsAny<ArgumentException>(() =>
            TailoredResume.RequestManual(User, Job, 1, "{}", fingerprint, Now));

    [Fact]
    public void Complete_Clears_TheManualAnswer()
    {
        var row = Manual();

        row.Complete(Result(), "tailored/x.pdf", 10, Now, rewrittenBullets: 1);

        Assert.Null(row.ManualAnswer);
        Assert.Equal(Fingerprint, row.ManualFingerprint);
    }

    [Fact]
    public void Fail_Clears_TheManualAnswer()
    {
        var row = Manual();

        row.Fail(TailoringFailure.SelectionChanged, Now);

        Assert.Null(row.ManualAnswer);
        Assert.Equal(Fingerprint, row.ManualFingerprint);
    }

    [Fact]
    public void RecordModelUse_Refuses_AManualRow() =>
        Assert.Throws<InvalidOperationException>(() =>
            Manual().RecordModelUse("m", 1, 1, estimated: false));

    private static TailoredResume Manual() =>
        TailoredResume.RequestManual(User, Job, 3, "{\"bullets\":[]}", Fingerprint, Now);

    private static TailoredResume Requested() =>
        TailoredResume.Request(User, Job, 3, TailoringMethod.Rules, Now);

    private static TailoredDocument Result() => new(
        ResumeDocument.Create(ResumeHeader.Create("Ana Souza")),
        [SkillKey.From("C#")],
        Kept: 1,
        Dropped: 2);
}
