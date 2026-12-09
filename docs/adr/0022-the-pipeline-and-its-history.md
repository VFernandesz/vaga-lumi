# 0022 — The pipeline, and the history under it

Status: accepted · 2026-12-09

## Context

Phase 4 opens with the kanban. Until now a job could be *followed* — a boolean on `JobInterest`,
recorded locally and deliberately never forwarded, because the provider's equivalent call carries
a stage this application did not have (`docs/adr/0021`).

Reading the provider's OpenAPI document rather than its prose settled the shape of the thing:

| What the provider has | Where |
| --- | --- |
| Five stages: `guardada`, `aplicada`, `processo`, `oferta`, `encerrada` | `PUT /eu/vagas/{slug}` |
| Six outcomes, valid only with `encerrada` | the same body's `desfecho` |
| A history of events, each with a note, a date and a type | `historico`, and `/historico/{evento}` |
| Five note types: `nota`, `entrevista`, `take_home`, `follow_up`, `oferta` | the same body's `tipo` |

Two facts in it decided more than the rest. **A job in "Minhas vagas" always has a stage** — there
is no state matching a bare "followed". And **`etapa=encerrada` also hides the job from the
catalogue**, which is an interaction with the outbox that already exists.

## Decision

### The stages are the provider's, under English names

`Saved`, `Applied`, `InProcess`, `Offer`, `Closed`, and the six outcomes beside them, map one to
one onto the provider's vocabulary. Nothing is lost in translation because there is no
translation: only the word changes, and only at the edge.

A sixth stage here would be a stage that cannot be forwarded. A subset would be a process that
cannot be described. Either would turn the delivery that comes next into a negotiation between two
models.

Any stage may follow any other. A process called off and reopened, an offer that went back to
interviews, a job saved again after being closed — all of them happen, and a state machine that
refused them would be a model of how hiring is supposed to work rather than of how it does.

### Following *is* the first stage

`JobInterest.Tracked` stops being a column and becomes `Stage is not null`. The migration gives
every followed job `Stage = 'Saved'`, dated from when it was followed.

The alternative was keeping both: a boolean beside a stage. It would have allowed a followed job
with nowhere to be and a stage nobody follows, and the first thing any reader of the pair would
have to do is decide which of the two to believe. It would also have left the delivery in the next
change with a question nobody can answer — what to send for a job that is followed and has no
stage.

The word survives where people use it. The API still answers `tracked`, derived from the stage, so
a client drawing a filled-in button needs no table of stages; the button itself now says
**Salvar**, because that is what it does.

`TrackedAt` stays, beside a new `StageSince`. They answer different questions: how long the job
has been on the board at all, which does not reset when it moves, and how long it has been in the
column it is in, which is what a live column sorts by.

### The history is rows, and it is append-only

`JobInterestEvent` is one row per thing that happened: a stage change (with the stage left and the
stage reached, either of which may be null — entering has no "from", leaving has no "to") or a
note of one of the five kinds. Each carries `OccurredAt`, which may be back-dated or scheduled,
and `RecordedAt`, which is the clock's.

A stage is a single value and says only where a process stands now. The questions worth asking of
a job search — how long an application sat before anybody replied, which stage processes die at,
what was said in the screening call — are questions about the changes.

It carries its own `UserId`, not only its parent's. A child reachable only through its parent is a
row the global query filter cannot see, which is the shape of every one of these mistakes
(security rule 3).

Editing and deleting a note are the provider's `/historico/{evento}` shape and are not here yet;
for now a mistake is corrected by another note, which is the behaviour that cannot lose anything.

**The history survives leaving the pipeline.** The provider does not document what its
`DELETE /eu/vagas/{slug}` does with the process history, and an undocumented answer is not one to
build on. This side keeps its own either way: the only thing standing between a misclick and the
record of four interviews should not be how carefully somebody aimed.

### A note is not a move

`PUT /jobs/{slug}/stage` moves a process; `POST /jobs/{slug}/events` writes in its history without
moving it. Sending the current stage again *with* a note records the note and leaves the column's
clock alone — the same reading the provider gives it, and the one that keeps the history from
filling with "Aplicada → Aplicada" every time somebody writes down a phone call.

One exception is recorded as a move with the same stage on both sides: correcting the outcome of a
closed process. "Sem resposta" turning out to have been "não passei" moves nothing and is still
worth a row, because the two are different endings and the row is the only thing that remembers
the first.

A note about a job that is not on the board is a 409, not a 404 and not a row: the job exists, and
"save it first" is a different sentence from "no such job". It is the one write here that refuses
rather than creating the interest row it is missing.

### The board is read in two directions

Live columns read oldest first; `Closed` reads newest first. A live column is a queue — the
application nobody has answered for three weeks is the one worth a nudge — and the closed column
is a log, where the useful end is the recent one. The provider's own list is newest-first
throughout; this disagrees on the four live stages on purpose, because a board is read to decide
what to do next and a list is read to see what happened.

The board is capped at 500 cards across every column, with the total counted before the cap and
sent beside it (security rule 5). A personal pipeline does not reach it; a board that was cut says
so rather than quietly being a different board.

### The stage stays local in this change

> Superseded by [0023](0023-delivering-the-pipeline-stage.md), which delivers it.

`PUT`/`DELETE /eu/vagas/{slug}` is not called yet. The queue for the stage needs a shape of its
own — `HiddenDelivered` reconciles one boolean, and a stage is five values plus an outcome — and
it brings an interaction worth handling deliberately rather than in passing: **`encerrada` hides
the job at the provider**, so delivering it changes what `HiddenDelivered` means. The screen says
the stage is local, which is the one thing a half-delivered feature must not be silent about.

## Consequences

- The provider's panel and this board agree stage for stage now that the delivery has landed
  ([0023](0023-delivering-the-pipeline-stage.md)), with no mapping table to keep in step.
- A dropped column in a migration, which is cheap now and would not be after the first release.
- Moving a process writes two rows in one transaction, which is the same discipline the audit
  trail uses (`docs/adr/0008`): there is no stage that moved without the history saying when.
- Rows that existed before this change have a stage and no history. An empty history for an old
  row is honest — nothing was recorded, because there was nothing recording — and inventing
  arrival events would have written history that never happened.
- The board is a read model over three tables and is not the same query as the job list, which
  starts from the catalogue. Two queries, two screens, one vocabulary.
