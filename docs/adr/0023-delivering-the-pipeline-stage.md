# 0023 — Delivering the pipeline stage

- Status: accepted
- Date: 2026-12-09
- Supersedes nothing. Finishes what [0021](0021-the-hidden-job-outbox.md) started and
  [0022](0022-the-pipeline-and-its-history.md) deferred.

## Context

[0022](0022-the-pipeline-and-its-history.md) built the board and said the stage would stay local,
for two reasons: the queue for a stage is not the queue for a boolean, and `etapa=encerrada` hides
the job at the provider as a side effect. Both are now dealt with. This records how.

The provider's contract, read from `openapi.json` rather than from prose:

| Call | What it does |
| --- | --- |
| `PUT /eu/vagas/{slug}` with `{"etapa": …}` | puts the job on the list, or moves it. Idempotent — repeating a stage changes nothing, *not even* `atualizada_em` |
| `desfecho` in the same body | how it ended. Valid only with `encerrada`; 422 anywhere else; `null` clears it |
| `DELETE /eu/vagas/{slug}` | takes it off the list. 204 even when it was not on it. Explicitly **does not touch** the hiding |
| 409 on the `PUT` | the account's list has reached its ceiling |
| The documented side effect | *"A etapa `encerrada` também oculta a vaga do seu catálogo, e voltar a etapa não desoculta"* |

One correction to 0022 while we are here. It claimed that `DELETE /eu/vagas/{slug}` destroys the
process history. The specification says no such thing — it says the call is idempotent and leaves
the hiding alone, and is silent about the history. The inference was reasonable and it was still
an inference stated as a fact, in three source comments and in that ADR. All four now say what the
document says. The behaviour it was used to justify does not change: this side keeps its own
history either way, because an undocumented answer from a third party is not a thing to put a
misclick's worth of trust in.

## Decision

### The stage is a state, so it reconciles

`StageDelivered` and `OutcomeDelivered` sit beside `HiddenDelivered`, and `DeliveryPending` is the
difference in any of the three. Nothing else about the queue changes: one `DeliveryDueAt`, one
attempt counter, one failure, one partial index.

This is the shape 0021 chose and the reason it chose it. A job moved from Saved to Applied to
Closed while the worker slept is one call carrying the last of the three, not three calls replayed
in order. A delivery that lands twice is the same delivery. Nothing needs a request id, a dedup
table or an ordering guarantee between rows.

The outcome is kept as its own column rather than folded into the stage because correcting how a
process ended without moving a column is a real edit — "sem resposta" to "não passei" — and a
reconciliation comparing stages alone would read it as nothing to do.

Both columns start null for every existing row, which is the truthful value: this instance has
never told the provider a stage, so the provider's list holds nothing it put there. The migration
therefore queues every row that has a stage, and the first pass after the upgrade catches the
backlog up rather than waiting for somebody to touch each card.

### The history is not delivered

A stage is a state; a note is an event. Delivering events needs per-event delivery rows and a dedup
rule, and the provider's guarantee here is thin — only that the same note repeated *immediately*
is not stored twice, which is not enough to make a retry safe. Mixing an event stream into a state
reconciliation would give one pass two jobs and two failure modes. The history stays local and
complete, which the screens say, and the delivery of it is a change of its own.

### Stage before hiding, inside the row

A pass brings one row fully in line, and the order within it is fixed. `etapa=encerrada` hides the
job at the far end, so `RecordStageDelivered` writes `HiddenDelivered = true` after delivering
`Closed`: the provider really does hold it hidden then, and a row claiming otherwise would be a
difference nothing could ever notice, because nothing would know of it.

What happens next is the reconciliation doing its ordinary job rather than a special case. If
nobody hid the job here, `Hidden` and `HiddenDelivered` now differ and the same pass unhides it at
the provider. That costs one extra call per close, and it buys the property the whole feature rests
on: **hiding is a decision this person makes, and closing a process is not a way of making it.**
The alternative — setting `Hidden` locally to match — would have been free and would have had the
application deciding something on the person's behalf, in the one model that keeps the two facts
separate on purpose.

Unhiding *first* would have been the bug: the next call would re-hide the job, the pass would
report success over a row it had just put out of line, and the following pass would do it again,
for ever. The order is asserted by name in `A_ClosedProcess_Sends_TheStageBeforeTheHiding`.

### A full list is deferred, not given up on

409 is the only failure this route adds, and reading it as "refused" — which is what every other
unexpected 4xx means — would make the row give up on a stage somebody chose, over a condition that
fixes itself the moment they prune their Rebase list. So `ListFull` joins the account-wide reasons:
it defers the rest of the batch, costs no attempt, and stays on the row as the reason.

It is also the one deferred reason a screen names. The others resolve themselves or are about a
token the settings page already talks about; a full list never becomes `Failed`, because waiting is
the right response — but waiting alone will not fix it, and nobody would guess that from silence.

### The words are translated at the edge

`RebasePipelineWords` maps the five stages and six outcomes to the provider's slugs, in the
adapter, as the last step before the wire. The enum names were chosen in 0022 to match one for one,
so this is a translation of a word and never of a meaning — and keeping it here is what lets the
domain, the API and the screens speak English without any of them knowing that `processo` exists.
Switch expressions rather than dictionaries: a missing case is a compile error the day a stage is
added, not a `KeyNotFoundException` the day one is delivered.

The body carries only the field being written. The provider answers 422 for an unknown field rather
than ignoring it, which is a contract worth respecting in the other direction too: a payload built
from a full object with nulls in it would silently erase `proximo_passo`, `prazo`, `vez` and
everything else somebody set on the Rebase site. `desfecho` is sent only with `encerrada`, and
there it is sent even as `null`, because that is how an ending is cleared.

## Consequences

- The board here and "Minhas vagas" there agree stage for stage, which is the point: they were
  always the same list read in two places.
- Closing a process costs two calls instead of one, unless the job was already hidden here.
- Every row already on a board is delivered on the first pass after the upgrade. With a batch of 25
  and a 60-call-a-minute budget shared with the catalogue, a large board takes a few passes — which
  is what the queue is for.
- `sync` on the wire now answers for the row rather than for hiding alone. One badge, because the
  two halves share a queue and are nearly always in the same state.
- A note no longer queues anything, and no longer clears a failing delivery's backoff. That is a
  behaviour change inside `MoveTo`, tested by name.
- The history is the remaining asymmetry, and it is stated in the README, the architecture document
  and the port's own comment rather than left to be discovered.
