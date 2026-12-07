# 12. Scheduling the sync round

Date: 2026-12-07

## Status

Accepted. Closes phase 2's second item, whose first half is
[adr/0011](0011-the-local-catalogue-and-the-sync-round.md).

## Context

A sync round exists and is idempotent. Nothing triggers one. The worker host starts, logs, and stops.

Three things stand between those two facts, and none of them is about the round itself:

1. **Identity.** Every personal read goes through a global query filter rooted at `ICurrentUser`, and
   a background job has no request to read an identity from. `AddInfrastructure` registers no
   `ICurrentUser` at all, on purpose, so the worker has to supply one.
2. **Time.** The provider refreshes its catalogue at 06:00 and 18:00 in São Paulo. Saying that in
   code is the obvious part; saying it in a way that works in both places this solution runs is not.
3. **More than one of us.** Two containers of the same image come up with the same schedule. Nothing
   in the round stops them both running at 09:15 and spending twice the account's calls to write the
   same rows.

## Decision

### The worker declares an identity per scope

`WorkerCurrentUser` is an `ICurrentUser` with a `Become(Guid)` that may be called once. The runner
opens a scope per user, declares whose data that scope is for before resolving anything from it, and
lets everything inside behave exactly as it does for a request: the same filter, the same credential
lookup, the same ownership guard on writes.

Once, not once-per-call: the context in a scope has already resolved its filter and may be tracking
one user's rows, so a scope that changed hands would answer the second user's questions with the
first one's data. Trying it is a bug, so it throws.

It is registered by `AddCatalogSync`, never by `AddInfrastructure`, and `AddCatalogSync` refuses to
run in a host that already has an `ICurrentUser`. That guard is there because the failure it prevents
is silent: registrations of the same service override each other, so an API that also called this
would serve requests scoped to whatever a background scope last declared, with nothing in a log to
say so.

The alternative was to pass user ids down through the use case as parameters. It works, and it
creates a second code path for every personal read — the one where the `WHERE UserId` is the caller's
responsibility. That is the path a missing filter eventually hides in.

### Finding whose credentials to use is the one query that ignores the filter

`CatalogSyncTargets` calls `IgnoreQueryFilters()`. It has to: before the worker can scope anything by
`UserId` it has to learn which ids exist, and that question cannot be asked from inside a per-user
scope.

What makes the exception safe is how little it reads. It projects `UserId` alone, so no ciphertext,
key version or timestamp is ever materialised, and the ids it returns are used only to open scopes
where the filter applies again. The filter is skipped to decide who to become, never to read across
users. It is internal, in the persistence layer, and nothing the API can reach resolves it.

### One round per pass, not one per account

The catalogue belongs to the provider, so a second round in the same pass would re-read the same
pages and write the same rows, paying another account's share of sixty calls a minute to learn
nothing. The pass therefore stops at the first round that succeeds.

The other credentials are for failure. A revoked token makes its round fail, and the pass moves on
to the next one rather than leaving the catalogue stale until somebody reads a log. The order is
stable and sorted, which means the same account pays for the sync every time — the right trade for
an instance that is normally one person's, and stated here because it is a choice and not an
accident.

### Times are UTC, not a named zone

The schedule is a list of `HH:mm` times in UTC, defaulting to `09:15` and `21:15`.

`TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")` throws `TimeZoneNotFoundException` under
`InvariantGlobalization`, which is how every project here builds. It works on the Linux container
and throws on a Windows developer machine, which is the worst of both: the scheduler would be
correct in production and unrunnable where it is written. Checked before writing any of this, with a
scratch project, rather than assumed.

Brazil has had no daylight saving since 2019, so UTC minus three is a constant and those two times
are 06:15 and 18:15 in São Paulo — a quarter of an hour after the provider refreshes, so the round
reads a catalogue that has finished changing. If the country reintroduces DST, the configured times
move by an hour and the ADR is wrong in a way somebody will notice twice a year. The alternative was
`InvariantGlobalization=false` plus an ICU dependency in every image for one lookup, or bundling
`TimeZoneInfo` data, to express two numbers that are constant in practice.

`SyncSchedule.Next` is a pure function of the clock and that list, kept apart from the service that
waits on it. A scheduler that computes its own delays inside a loop can only be tested by waiting for
it; this way midnight, a slot just passed and a slot landed on exactly are unit tests, and the loop
has nothing left to get wrong.

### The lock is a PostgreSQL advisory lock, taken and never waited for

`pg_try_advisory_lock` on a dedicated connection. No table, no row, no lease to tune: the lock
belongs to the session, so a container killed mid-round loses the session and the lock with it. A
lock row cannot offer that without a lease, a clock, and an answer to what happens when the lease
expires while the work is still running.

Its own connection, because the lock lives as long as the session does. Borrowing the `AppDbContext`
connection would tie the lock's lifetime to what the context does with it between queries — and the
context is scoped per user inside the very pass the lock protects.

Try, never wait. A pass that cannot get the lock has nothing useful to wait for: the instance holding
it is doing the same work against the same catalogue. So it skips the slot and comes back at the
next one.

### The scheduler is a `BackgroundService`, and nothing more

No Hangfire, no Quartz. Two fixed times a day need neither a job store nor a dashboard, and the
distributed half of the problem is already answered by a lock in the database both instances share.
`CLAUDE.md` holds Hangfire in reserve "if scheduling needs grow"; they have not.

A pass that throws is caught and logged, and the schedule is kept. An exception escaping
`ExecuteAsync` stops the host, which would mean one bad round takes the worker down and the next slot
never arrives. A round is idempotent, so the honest response to a failure is to record it and wait.

A failed pass is not retried before its next slot either. The hint the provider sends with a rate
limit is recorded, not acted on: a round that failed at 09:15 is picked up at 21:15, and a catalogue
that refreshes twice a day does not need more than that. Retrying sooner is a change to make when
there is evidence it is needed.

`RunOnStartup` is off by default. A container restarting in a loop would otherwise spend the
account's call budget on a round per restart. It exists because a first run after
`docker compose up` otherwise waits up to twelve hours to show anything.

### The worker mounts the API's key ring

`compose.yaml` now passes `DataProtection__KeysDirectory` to `worker` and mounts the same `dpkeys`
volume the API uses. Not a convenience: the worker decrypts the token the API encrypted, and Data
Protection cannot read a payload written by another key ring. `AddInfrastructure` already refuses to
start without the setting, which is what turned this from a silent "no credential found" into a
start-up failure.

## Consequences

- The worker is no longer a shell. It has a database, a key ring, the Rebase clients and a schedule,
  and it fails at start-up if any of the three settings it needs is missing.
- Infrastructure now references `Microsoft.Extensions.Hosting`, which was already there transitively
  through Serilog. No new package enters the lockfile.
- One `IgnoreQueryFilters()` exists in the solution. Its tests pin what it may see, and security
  rule 3 keeps its scope: ids, to decide who to become.
- The hosted service lives in Infrastructure rather than in the worker's entry point. That keeps the
  entry point to composition and lets the integration tests drive the real service against a real
  database instead of a copy of it.
- The sorted order of accounts is a contract in the query rather than a tested behaviour: PostgreSQL
  already returns this `DISTINCT` in index order, so a test could not tell the `ORDER BY` from its
  absence. The clause stays because the plan is not the contract.

## Alternatives considered

**A lock row with a lease.** Visible in a table, which is a real advantage for debugging, and it
needs an expiry, a clock both instances agree on, and a decision about a lease that runs out while
the work continues. The advisory lock has none of those because the session is the lease.

**Locking per user instead of per pass.** Finer, and pointless: the thing being protected is a shared
catalogue, not a user's rows.

**A cron expression.** More expressive than a list of times, and it needs a parser, a vocabulary to
learn, and a timezone story that is the actual problem here. Two times a day spell themselves.

**A timer at a fixed interval.** Simpler still, and it drifts: "every twelve hours" slides away from
06:15 with every restart, until the round reads the catalogue just before it refreshes.

**Running the schedule in the API.** One fewer container to wire. It also means a sync round holding
a thread while somebody is trying to load a page, and a schedule that stops when the API is scaled
to zero. The worker exists for this.
