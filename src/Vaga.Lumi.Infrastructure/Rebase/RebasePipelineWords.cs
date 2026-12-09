using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// The provider's words for the stages and the outcomes.
/// </summary>
/// <remarks>
/// <para>
/// The one place the two vocabularies meet, and it is the last step before the wire rather than
/// something the domain carries. The stages were named after the provider's own five on purpose
/// (<c>docs/adr/0022</c>), so what happens here is a translation of a word and never of a meaning
/// — and keeping it in the adapter is what lets the domain, the API and the screens speak English
/// without any of them knowing that <c>processo</c> exists.
/// </para>
/// <para>
/// Switch expressions rather than dictionaries. A missing case is then a compile error on the day
/// a stage is added, instead of a <c>KeyNotFoundException</c> on the day one is delivered.
/// </para>
/// </remarks>
internal static class RebasePipelineWords
{
    /// <summary>The provider's slug for a stage.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A stage this mapping does not know, which can only mean the enum grew and this did not.
    /// Thrown rather than defaulted: sending the wrong stage is worse than sending none, because
    /// the row would then record a delivery of something the person never decided.
    /// </exception>
    public static string Of(PipelineStage stage) => stage switch
    {
        PipelineStage.Saved => "guardada",
        PipelineStage.Applied => "aplicada",
        PipelineStage.InProcess => "processo",
        PipelineStage.Offer => "oferta",
        PipelineStage.Closed => "encerrada",
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown stage."),
    };

    /// <summary>The provider's slug for an outcome.</summary>
    /// <exception cref="ArgumentOutOfRangeException">An outcome this mapping does not know.</exception>
    public static string Of(PipelineOutcome outcome) => outcome switch
    {
        PipelineOutcome.OfferAccepted => "aceitei_oferta",
        PipelineOutcome.OfferDeclined => "recusei_oferta",
        PipelineOutcome.NotSelected => "nao_passei",
        PipelineOutcome.NoReply => "sem_resposta",
        PipelineOutcome.Withdrew => "desisti",
        PipelineOutcome.JobClosed => "vaga_fechada",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown outcome."),
    };
}
