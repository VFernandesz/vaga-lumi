# 10. The Rebase catalogue client

Date: 2026-12-06

## Status

Accepted. First item of phase 2.

## Context

The catalogue is the reason the project exists, and `GET /agent/jobs` is where it comes from. The
plan asks for a typed `IHttpClientFactory` client with Polly — timeout, exponential backoff with
jitter, circuit breaker — a local token bucket that keeps margin under the account's 60 calls a
minute, respect for `Retry-After`, and the 401/403 distinction. It also asks for an anti-corruption
layer around the contract and for everything from the API to be treated as untrusted input.

Three facts about the provider shaped the design more than the list of policies did.

**The budget belongs to the account, not to a client.** The limit is 60 calls a minute per account,
and the same account is also used from the Rebase panel by the person sitting in front of it. There
are already two typed clients against this API: the token probe from phase 1, and now the catalogue.

**The API refuses rather than clamps.** `por_pagina` above 50 or `pagina` above 500 answers 422 —
not a smaller page. A wrong parameter therefore returns nothing and still spends a call.

**The contract is beta.** `docs/PLAN.md` lists "the Rebase API may change or go down" as a risk,
with an anti-corruption layer as the control.

## Decision

### One call budget, shared, as a singleton

`RebaseCallBudget` is the only type that knows about the 60-a-minute limit, and it is a singleton
registered once and attached to every Rebase client through `RebaseBudgetHandler`. A limiter owned
by either typed client would let the pair spend 120.

It combines two mechanisms because they answer different questions. A `TokenBucketRateLimiter`
paces outgoing calls so the budget is never spent in a burst — a local guess, and the default of 50
calls a minute leaves the margin the plan asks for. The response headers then correct that guess
with what the provider actually counted: a 429, or an `X-RateLimit-Remaining` at or below a floor,
closes a gate until `X-RateLimit-Reset`. The local pacing alone cannot be enough, because this
application is not the only thing spending the account's calls.

The gate only ever moves outward. Two responses can be observed concurrently, and a compare-and-swap
loop keeps the shorter hold from undoing the longer one.

A hold is stored with a one-hour ceiling so a nonsensical `Retry-After` cannot park the client for a
day, but that is not what bounds any actual wait. Waiting is bounded by `MaxBudgetWait`, after which
the budget throws `RebaseBudgetExhaustedException` and the client reports a rate limit with how long
to wait. A worker is never parked for a whole rate-limit window: the round ends, says why, and
resumes later.

### The budget sits inside the resilience pipeline

Handler order is deliberate: the resilience handler is added first, so it is outer, and the budget
handler is closest to the network. A retry therefore passes through the budget again and costs a
call — which is the truth, because the provider counts retries against the same 60.

That has a consequence worth stating: the budget's wait happens inside the per-attempt timeout. If
the wait could exceed one attempt, a wait for the local budget would surface as an attempt timeout,
be retried as if it were a network failure, and spend the very calls the budget was holding back.
`RebaseOptions.IsValid` therefore refuses a configuration where `MaxBudgetWait` is not shorter than
`CatalogAttemptTimeout`.

### Retry only on 5xx and transport failures

Narrower than the defaults in `Microsoft.Extensions.Http.Resilience`, which also retry 429 and 408.

- **429 is excluded.** It means the budget is spent; retrying spends more of it, and the call budget
  already holds calls back after one, so a retry would be fighting it. It is kept out of the circuit
  breaker for a separate reason: being rate-limited is this client calling too often, not the
  provider being down, and tripping the breaker on it would punish the next round for this one's
  eagerness.
- **401, 403 and 422 are excluded.** They are verdicts about the token or the request. Repeating
  them changes nothing, and for 401 the repeat spends budget on a credential already known to be
  rejected.
- **`RebaseBudgetExhaustedException` is excluded**, which falls out of the predicate handling only
  `HttpRequestException` and `TimeoutRejectedException`.

The circuit breaker's `MinimumThroughput` is 5, far below the package default. The sync makes tens
of calls a round, not thousands, so a threshold tuned for a busy web service would never be reached
and the breaker would be decoration.

The probe gets **no** pipeline at all. It runs while a person waits on a form, where failing fast
beats being thorough, and a hidden retry would multiply every save of a token.

### `HttpClient.Timeout` is infinite on the catalogue client

Only because the pipeline sets both a per-attempt and a total timeout. `HttpClient.Timeout` applies
to the whole send, retries included, so leaving it at its default would cut a retry sequence short
and surface as a cancellation rather than as a timeout. The probe keeps its own short timeout, since
it has no pipeline to own one.

### An anti-corruption layer with two halves

`Vaga.Lumi.Infrastructure.Rebase.Contracts` mirrors the provider's JSON and nothing else:
snake_case, Portuguese field names, string enumerations. `Vaga.Lumi.Application.Rebase.RebaseJob` is
this application's own vocabulary. `RebaseJobMapper` is the only thing that crosses between them, so
a rename on the provider's side is a change to one file rather than to the sync job, the scoring
rules and the screens.

Two choices inside the wire contracts are worth recording.

**Every scalar is nullable, including the ones the OpenAPI document marks as required.** A contract
is a promise about a normal day; this client has to survive an abnormal one without discarding a
page of jobs. The mapper decides what a missing value means, field by field.

**Timestamps are strings.** Bound to `DateTimeOffset`, one unparseable date anywhere in the array
aborts the deserialization of the whole page. As a string it costs exactly one job's date.

Reading is done through a source-generated `JsonSerializerContext`, so the shape of what this client
accepts is fixed at build time, and it keeps working under trimming.

### The mapper degrades; it does not throw

Only two things can cost an entry: a slug that cannot serve as a key, and a missing title. The slug
is the one string that is dropped rather than truncated when over-long — it is the natural key and a
unique index, so two long slugs sharing a prefix would collapse onto one row and overwrite each
other on every sync. Everything else degrades: a bad date becomes no date, an unknown work mode
becomes no work mode, an over-long title is truncated. A job with a usable key and title is still
worth showing to its reader.

Refused entries are counted on the page and logged as a warning rather than swallowed, because a
non-zero count is the first sign of a contract change and the sort of thing that otherwise runs for
weeks while jobs quietly vanish.

Two rules there are security rules rather than robustness ones. URLs are kept only if they are
absolute `http` or `https`: these are rendered as links, so a `javascript:` value from a third party
reaching an `href` is stored XSS, and the front end should not be the only thing in the way. And
every string is bounded, every list capped, so an unbounded field cannot become an unbounded column
or an unbounded LLM prompt in a later phase.

### The response body is read under a ceiling

`Content-Length` is checked first because it is free, but it is a claim by the sender and is absent
on a chunked response. The copy loop is what enforces the bound. A body over the ceiling is an
unexpected response, not an empty page.

### A result type, not exceptions

`RebaseCatalogResult` carries one of six outcomes. Every failure the provider can hand out is an
ordinary day for a sync job, and the sync has to branch on which it was; exceptions would make that
a catch ladder and would make it easy to let one escape a round that should have ended with a
`SyncRun` row.

The outcome that needed the most care is the one that does not exist: there is no "empty page". A
body this client cannot read returns `UnexpectedResponse`, and `RebaseJobMapper.MapPage` returns
`null` rather than an empty page when the envelope is missing. The sync closes every job it did not
see in a round, so reading "I could not parse this" as "there are no jobs" would close the whole
catalogue.

`TokenInvalid` is the only outcome that may mark a stored credential as broken. `AccountWithoutAccess`
leaves it valid, because the provider documents that generating another token does not fix it.

## Consequences

- Nothing above the infrastructure layer has seen the provider's JSON, and nothing below the
  `IRebaseCatalog` port can bypass the shared budget.
- A sync round against a rate-limited account ends in seconds with a `RetryAfter` hint instead of
  blocking a worker, so the scheduled job in the next task can treat it as a normal early exit.
- The circuit breaker is shared across rounds. Twelve hours apart that is irrelevant; within one
  round it is what stops the sync keeping a dead API company for the length of its total timeout.
- `Microsoft.Extensions.Http.Resilience` 10.11.1 and `System.Threading.RateLimiting` 10.0.15 are new
  dependencies. The first is first-party, built on Polly v8, and the supported way to attach a
  strategy to a typed client; wiring Polly by hand would mean owning the handler lifetime too. The
  second arrives transitively through Polly anyway, but the code names its types directly, and a
  package whose API is used deserves to be declared rather than inherited.
- The Markdown in `DescriptionMarkdown` is bounded but **not** sanitised. That is the next-but-one
  item of phase 2, and until it lands nothing renders the field.
- `RebaseClientRegistration` is internal and visible to the integration tests. The order of the
  handlers and the shape of the retry predicate are the substance of this work, and a test that
  rebuilt the chain by hand would be asserting against its own copy of the thing under test.

## Alternatives considered

**`AddStandardResilienceHandler`.** One line instead of four strategies, and wrong in two ways here:
it retries 429, which fights the call budget, and its rate limiter is a concurrency limiter per
client rather than a call budget per account.

**A rate limiter as a Polly strategy inside the pipeline.** Tidier on paper. It cannot be shared
across two typed clients, which is the one property the budget has to have.

**Having the budget wait out a 429 in full and then retry.** It honours `Retry-After` most literally
and blocks a worker for up to a minute inside a `DelegatingHandler`, where nothing can see why.
Reporting the wait to the caller keeps the decision where the `SyncRun` row is written.

**Rejecting a job whose description is over the ceiling.** Truncating loses the tail of one advert;
rejecting loses the job, and a job nobody can see is worse than an advert with a missing paragraph.

**Keeping the provider's field names and Portuguese enumerations.** Cheaper now, and it would put
accented string literals in the scoring rules of phase 3, where a single mis-encoded hop turns every
`sênior` into no seniority at all. The mapper accepts both spellings for exactly that reason.
