using System.Text.Json.Serialization;

namespace Vaga.Lumi.Infrastructure.Rebase.Contracts;

/// <summary>
/// The body of <c>PUT /eu/vagas/{slug}</c> for a job that is not closed.
/// </summary>
/// <remarks>
/// Only the field being written. The provider answers 422 for an unknown field in the body rather
/// than ignoring it, which is a contract worth respecting in the other direction too: this client
/// sends the stage and nothing else, so the summary fields it does not model — <c>proximo_passo</c>,
/// <c>prazo</c>, <c>vez</c> and the rest — keep whatever the person set on the Rebase site. A
/// payload built from a full object with nulls in it would quietly erase all of them.
/// </remarks>
internal sealed record FollowPayload
{
    [JsonPropertyName("etapa")]
    public required string Stage { get; init; }
}

/// <summary>
/// The body for a closed process, which is the only one the provider accepts an outcome with.
/// </summary>
/// <remarks>
/// <c>desfecho</c> is always written, including as <c>null</c>, which is how an ending is cleared:
/// somebody who recorded "não passei" and then decided it was really "sem resposta" produces a
/// change in the outcome alone, and omitting the field would send that change as nothing at all.
/// Outside <c>encerrada</c> the field is not sent at all — see <see cref="FollowPayload"/> — since
/// the provider refuses it there and clears it by itself when the stage leaves.
/// </remarks>
internal sealed record ClosePayload
{
    [JsonPropertyName("etapa")]
    public required string Stage { get; init; }

    [JsonPropertyName("desfecho")]
    public string? Outcome { get; init; }
}
