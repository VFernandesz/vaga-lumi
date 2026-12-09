# 21. The hidden-job outbox

Date: 2026-12-09

## Status

Accepted. Completes phase 3's third item, after
[adr/0020](0020-following-and-hiding-a-job.md), which recorded the decision locally and said
forwarding it would be a change of its own.

## Context

[adr/0020](0020-following-and-hiding-a-job.md) left `JobInterest` holding two decisions that
nobody outside this instance knows about. The provider keeps the same two: a hidden list, and a
"Minhas vagas" pipeline. A person reading the Rebase panel, or a second instance of this
application, sees neither of our decisions, and a job hidden here goes on appearing there.

Forwarding is not merely "call the API when the button is pressed". The call can fail while the
person is already looking at a page that says the job is hidden, the API allows sixty calls a
minute per account and the sync already spends some of them, and the request has to go out under
the token of the account that made the decision — which the API process holds a session for but
the worker does not.

Reading the provider's OpenAPI document settled a question the prose documentation had left
contradictory, and one it had not raised at all.

| call | success | what 404 means |
| --- | --- | --- |
| `PUT /eu/ocultas/{slug}` | 200, idempotent | the slug is in neither the catalogue nor the hidden list |
| `DELETE /eu/ocultas/{slug}` | 200, idempotent | the same |
| `PUT /eu/vagas/{slug}` | 200, **requires a body** with `etapa` | the same |
| `DELETE /eu/vagas/{slug}` | 204, idempotent | the same |

So 404 never means "already in that state" — both pairs answer 200 or 204 for a job already as
asked — it means the provider does not know the slug.

And the second finding: following is not the bodiless pair this application's own routes are.
`PUT /eu/vagas/{slug}` puts a job into a pipeline *with a stage*, and its `DELETE` takes the
process history with it.

## Decision

### Only hiding is forwarded

`PUT`/`DELETE /eu/ocultas/{slug}` and nothing else. Following stays local.

Hiding is inert: the worst a wrong call can do is hide or unhide a job, and both are one click to
undo in either system. Unfollowing is not. A local "deixar de seguir" forwarded as
`DELETE /eu/vagas/{slug}` would delete, from a real account, the history of a process that may be
at the offer stage — a record this application cannot yet even display, since the pipeline is
phase 4. The stage is phase 4's to own, and the call that writes it belongs there with it, able to
send the right one.

The asymmetry is in the entity rather than in a comment: there is a `HiddenDelivered` column and no
`TrackedDelivered`, so following has nowhere to be queued even by accident. Two tests exist only to
fail if that changes — one on the entity, one on the outbox query.

### Reconciliation, not a log of events

The outbox is two columns on the row the decision already lives on, not a table of messages:

- `HiddenDelivered` — what the provider was last told, starting false
- `DeliveryDueAt`, `DeliveryAttempts`, `DeliveryFailure`, `DeliveredAt` — the bookkeeping

What has to go out is the difference, `Hidden != HiddenDelivered`. Three things follow, and they
are the reason for the shape:

- **Hiding and unhiding before the worker wakes up is nothing to send.** An event log would hold
  two messages that cancel out and would spend two calls proving it.
- **A retry needs no deduplication.** The thing being sent is a state and the provider's calls are
  idempotent, so there is no request id, no exactly-once story and no ordering guarantee to keep.
- **A decision that moves mid-flight is not lost.** `RecordDelivered` is told what was *sent*
  rather than reading what the row says on return, so a button pressed again during the call
  leaves the delivery true and the new decision queued behind it.

`HiddenDelivered` starting false is a claim about the provider, and a true one: a job nobody has
hidden here is a job this instance has never written about. It is not nullable, because "never
told" and "told it is not hidden" lead to the same call.

### One nullable column is the whole queue

`DeliveryDueAt` is null when nothing is scheduled and holds a time when something is. The worker's
query is therefore a range scan of a partial index — `WHERE "DeliveryDueAt" IS NOT NULL` — whose
size is the size of the backlog rather than the size of every decision anybody ever made.

Null means one of two things, told apart by whether the row still differs from the provider:
nothing to send, or something to send that this instance has stopped trying to send. The second is
`DeliveryGaveUp`, and it is the one state a screen has to show.

### A poll, not a schedule and not a queue

The catalogue sync runs twice a day at times the provider publishes. This runs every thirty
seconds, because hiding a job is something a person does and then expects to have happened. A poll
that finds nothing costs one indexed read.

Not a message from the API to the worker, either. They are separate processes, so that would mean
a queue or a channel to run and configure — and it would still need this loop underneath it, for
the decisions made while the worker was down.

Its own advisory lock, not the catalogue's. `ISyncLock` now takes a `SyncLockName`; the two keys
differ by their last byte. Sharing one would mean a sync round holding the hidden list up for the
length of a round, and a delivery pass refusing a round every thirty seconds.

### What each failure costs the decision

| answer | what it is | what the row records |
| --- | --- | --- |
| 2xx | delivered | settled; re-queued if the decision moved mid-flight |
| 404 | the provider does not know the slug | given up, with the reason |
| 422, other 4xx | the request is wrong — a bug here | given up, with the reason |
| 5xx, timeout, open circuit | somebody else's outage | counted, retried with backoff |
| 429 | the minute's budget is spent | deferred for `Retry-After`, **not** counted |
| 401, 403, no stored token | the account cannot write at all | deferred, **not** counted |

The split between counted and deferred is the substance. An attempt budget exists so an outage
eventually becomes something a person is told about rather than a retry that runs for ever — and a
rate limit or a token somebody will replace in an hour is not that. Counting those would let one
busy minute exhaust the budget of every decision in the batch, for a problem none of them caused.

The three account-wide answers also stop the pass and defer the rest of the batch: nothing can be
delivered for this account right now, and learning it twenty-five more times costs twenty-five
calls. `Unavailable` stops the pass too but defers nothing — the rows behind it stay due, and the
one that failed has moved to the back of the queue by its own backoff, so the next poll makes
progress instead of hammering the same entry.

### No retry inside the HTTP client

The delivery client gets a circuit breaker and no retry strategy, which is the opposite of the
catalogue client's pipeline and the one decision here most worth arguing with.

The outbox *is* the retry. A Polly retry underneath it would spend two or three calls inside what
the row records as one attempt, so `DeliveryAttempts` — the number the give-up rule is built on —
would stop meaning anything, and discovering that the provider is down would cost three times the
budget. The breaker stays, because it is the opposite: it is what stops a pass making the same
doomed call once per row.

### The screen is told

`JobInterestResponse` carries `sync` (`Settled`, `Pending` or `Failed`) and `syncFailure`. The web
parser refuses a response without it, as strictly as it refuses one without `hidden`.

A hide button that quietly failed to reach the provider is a lie, and the Rebase panel is where
the person would find out. Only `Failed` is drawn: a pending delivery resolves itself inside the
poll interval, and a badge on every freshly hidden job would be noise that teaches people to
ignore the one that matters. No retry is offered with it, because none of the three reasons a
delivery is abandoned is fixed by pressing a button again.

### Existing rows are queued, not declared delivered

The migration ends with `UPDATE "JobInterests" SET "DeliveryDueAt" = now() WHERE "Hidden"`.
Everything hidden before this change was hidden only here, so each of those rows genuinely differs
from what the provider holds. Leaving them differing with nothing scheduled would have read as a
delivery this instance had given up on — the worst of the three states, and the wrong one.

## Consequences

- A job hidden here is hidden in the Rebase panel within about half a minute, and unhiding is the
  same in reverse.
- Following is still local, and the pipeline screen in phase 4 inherits both the unfinished half
  and the column names left for it.
- Each account's deliveries spend that account's own call budget, under its own token, in a scope
  opened per user — the same arrangement the sync uses, and the thing
  `Each_AccountsDecision_GoesOutUnderItsOwnToken` exists to prove.
- A decision can end in a state no retry will clear. That is on purpose and it is visible: the
  alternative is a queue that never drains and nobody is told about.
- `ISyncLock` has a parameter it did not have. Adding a third background job is adding an enum
  member and a key that differs in its last byte.
