namespace Vaga.Lumi.Domain.Interests;

/// <summary>
/// Where one job stands in this person's pipeline.
/// </summary>
/// <remarks>
/// <para>
/// The provider's five, deliberately: <c>guardada</c>, <c>aplicada</c>, <c>processo</c>,
/// <c>oferta</c> and <c>encerrada</c>. Its <c>PUT /eu/vagas/{slug}</c> accepts exactly these, and
/// a sixth stage here would be a stage that cannot be forwarded — so the mapping stays an
/// identity and the panel and this application can never disagree about where a process is.
/// </para>
/// <para>
/// There is no stage for "not in the pipeline": that is <see cref="JobInterest.Stage"/> being
/// null, which matches the provider, where a job is either in "Minhas vagas" with a stage or not
/// in it at all. Following a job <em>is</em> putting it at <see cref="Saved"/>.
/// </para>
/// <para>
/// Any stage may follow any other. A process that was called off and reopened, an offer that
/// went back to interviews, a job saved again after being closed — all of them happen, and a
/// state machine that refused them would be a model of how hiring is supposed to work rather
/// than of how it does. What the stages buy is a column to draw and an order to draw them in,
/// which <see cref="PipelineStages.Board"/> owns.
/// </para>
/// </remarks>
public enum PipelineStage
{
    /// <summary>Kept for later, nothing done yet. The provider's <c>guardada</c>, "Salva".</summary>
    Saved = 1,

    /// <summary>Applied, waiting to hear back. <c>aplicada</c>.</summary>
    Applied = 2,

    /// <summary>Something is happening: a conversation, an interview, a take-home. <c>processo</c>.</summary>
    InProcess = 3,

    /// <summary>There is an offer on the table. <c>oferta</c>.</summary>
    Offer = 4,

    /// <summary>Over, however it ended. <c>encerrada</c>, and the only stage an outcome belongs to.</summary>
    Closed = 5,
}

/// <summary>
/// How a process ended.
/// </summary>
/// <remarks>
/// The provider's six, for the reason <see cref="PipelineStage"/> gives. Only meaningful with
/// <see cref="PipelineStage.Closed"/>: anywhere else it would claim an ending that has not
/// happened, which is why <see cref="JobInterest.MoveTo"/> refuses the combination rather than
/// storing it and hoping nobody reads it.
/// </remarks>
public enum PipelineOutcome
{
    /// <summary><c>aceitei_oferta</c>.</summary>
    OfferAccepted = 1,

    /// <summary><c>recusei_oferta</c>.</summary>
    OfferDeclined = 2,

    /// <summary><c>nao_passei</c>.</summary>
    NotSelected = 3,

    /// <summary><c>sem_resposta</c>. The commonest ending, and the one worth counting.</summary>
    NoReply = 4,

    /// <summary><c>desisti</c>.</summary>
    Withdrew = 5,

    /// <summary><c>vaga_fechada</c>: the advert came down mid-process.</summary>
    JobClosed = 6,
}

/// <summary>
/// The stages as a board shows them.
/// </summary>
/// <remarks>
/// The order is the provider's screen order and not the enum's. The enum counts forward through a
/// process; a board reads left to right from "nothing yet" to "over", which is the same order and
/// is only written out separately so that renumbering the enum cannot silently rearrange the
/// columns. <see cref="Board"/> is every stage, always: a column that disappears when it empties
/// makes the board jump about, and "no offers" is information.
/// </remarks>
public static class PipelineStages
{
    /// <summary>Every stage, in the order a board draws them.</summary>
    public static readonly IReadOnlyList<PipelineStage> Board =
    [
        PipelineStage.Saved,
        PipelineStage.Applied,
        PipelineStage.InProcess,
        PipelineStage.Offer,
        PipelineStage.Closed,
    ];

    /// <summary>The stages a process is still alive in — everything but <see cref="PipelineStage.Closed"/>.</summary>
    public static bool IsLive(PipelineStage stage) => stage != PipelineStage.Closed;
}
