# 11. The local catalogue and the sync round

Date: 2026-12-07

## Status

Accepted. Part of phase 2's second item; the scheduling that triggers a round is a separate change.

## Context

The typed client of [adr/0010](0010-the-rebase-catalogue-client.md) can read a page of the
provider's catalogue. This change gives those pages somewhere to live and defines what one sync
round is: read the catalogue, upsert by slug, close what the provider no longer lists, and record
what happened.

`docs/PLAN.md` fixes most of the shape — a `Job` keyed on the slug with `Status`, `FirstSeenAt`,
`LastSeenAt` and `ClosedAt`, a `SyncRun` row per round, a unique index on the slug, and the
requirement that a round be idempotent. What it does not settle is the part that can lose data, and
that is where the decisions below are.

## Decision

### `Job` and `SyncRun` are not personal

Neither implements `IUserOwned`, so neither is behind the global query filter. The catalogue is the
provider's: the same job has the same slug for everyone, and the plan's entity table gives `Job` no
`UserId`. What is personal is what a user does about a job — the match score, the application, the
decision to hide it — and each of those arrives later as its own entity, with an owner.

One consequence is worth stating because the mapper already produces the field: the catalogue
reports whether **the account that fetched it** has hidden a job, and that value is deliberately not
stored. Writing it onto a shared row would make one user's choice everyone's. Hiding gets a personal
entity in phase 3.

`SyncRun` follows `Job` for the same reason — it records what happened to a shared catalogue. If
more than one account ever syncs, it gains a `UserId` and the question of whose round failed becomes
answerable; today there is one catalogue and one answer.

### The domain owns the job's vocabulary

The four enumerations the catalogue reports — seniority, work mode, hiring model, hiring in
Brazil — moved out of the application layer into `Vaga.Lumi.Domain.Catalog`, and `RebaseJob` became
`CatalogJob` there. The alternative was a second, near-identical record for the domain to build
entities from, and two sets of enumerations to keep in step.

They belong in the domain on merit, not only for convenience: the scoring rules of phase 3 branch on
seniority and contract, and those are domain rules. Each carries a `Job` prefix so the natural
property name stays free — a property named `WorkMode` of a type named `WorkMode` compiles, and then
`WorkMode.Remote` inside the declaring type resolves to the property.

The length limits moved the same way, for a sharper reason: they are what the columns are sized to.
`RebaseJobMapper` now truncates at exactly the lengths `Job` refuses to exceed, so the two cannot
drift into a state where a value passes validation and then fails to insert.

### A round closes nothing unless it reached the end of the catalogue

This is the decision the rest of the design serves. Closing is the destructive half of a sync, and
the failure to avoid is a round that concludes "the catalogue is empty" from a partial read and
closes everything.

The sweep only reports success when it knows it reached the end, and it decides that from the
provider's own page count:

- The provider says how many pages there are and the sweep read the last of them. Done.
- A page comes back with no usable jobs while the provider still claims there are pages. That does
  not add up, so the sweep stops and records `IncompleteCatalogSweep`. **This is the case that
  matters**: a page of fifty entries the mapper refused looks exactly like the end of the catalogue.
- A page comes back empty and the provider claims no pages at all. That is a genuinely empty
  catalogue, the sweep is complete, and closing everything is the correct response — every job
  really is gone.
- The sweep passes the largest page the API accepts without ever being told it had finished. The
  catalogue has outgrown what this client can read, or the paging is wrong; either way nothing is
  closed.

A round that fails mid-sweep keeps the jobs it wrote — those were really seen — and closes nothing.

### `LastSeenAt` is the round's start time, not the moment of the write

Every page of a round is stamped with the same value, and closing is `LastSeenAt < startedAt`. The
comparison is then exact: a job the round saw carries precisely that value and is excluded without
needing a second list of what was seen. Stamping each write with the current clock would make the
boundary a race against time passing mid-round.

### `Refresh` reports whether anything changed

A round touches every job it reads, so without a change check every round would report the whole
catalogue as updated and the plan's idempotency requirement would be unobservable. `Job.Refresh`
compares every field the catalogue owns — lists as sequences, since order carries meaning — and
excludes `FirstSeenAt` and `LastSeenAt`, which are this instance's bookkeeping.

A job in the catalogue is governed by the catalogue in both directions: the provider's `closed_at`
closes it, and its absence reopens a job this instance had closed locally. The two rules cannot
contradict each other, because local closing only ever applies to jobs a round did not see at all.

### The sync's token is read in one place and never handed over

`IProviderCredentialStore` has no method that returns a token, and that omission is the control for
security rule 2. The sync needs the token, which is exactly the pressure that would break the rule.

So the port the use case depends on, `ICatalogSource`, takes no token either. Its implementation
resolves the current user's credential through the global query filter, decrypts it, calls
`IRebaseCatalog` and lets the plaintext go out of scope. A use case cannot be handed a token by an
interface that cannot express one.

It follows that a caller establishes whose scope it is before calling, and a caller that forgot
finds no credential rather than somebody else's. A missing or undecryptable credential is its own
outcome, `NoCredential`, kept apart from `TokenInvalid`: nothing was asked of the provider, so the
round spent no call and learned nothing about any token.

### Tag collections are PostgreSQL arrays with a GIN index

A considered departure from `docs/PLAN.md`, which says `jsonb`. The question these columns exist to
answer is "which jobs carry skill X", and for that an array is the better instrument: the provider
maps `Skills.Contains(x)` straight onto the `@>` operator, the index is the default `array_ops`, and
the column holds a list of short strings — which is what an array is for and what `jsonb` would only
wrap in a document model nothing here needs. A test asks that question through the provider, so the
translation and the index are exercised rather than assumed.

The GIN index is on `Skills` alone. The other three lists are read as part of a job that has already
been found, never searched across, and an index nobody queries is write cost with no reader.

### Closing is one statement, and that is only safe because `Job` is not personal

`CloseJobsNotSeenAsync` uses `ExecuteUpdateAsync` rather than loading the rows: a sweep that lost a
thousand jobs would otherwise materialise a thousand entities to set two columns on each.

That bypasses the change tracker, and with it the ownership check in
`AppDbContext.SaveChangesAsync`. It is safe here, and only here, because `Job` has no owner to
check, no global query filter to be skipped past, and nothing user-scoped the statement could reach.
It would not be safe against a table that had any of those.

### The round is written before it runs

`ISyncRunStore.SaveAsync` is called twice, once at the start with the row `Running` and once at the
end. Two writes rather than one, because a record kept only until the end cannot show the failure
that matters most — a process that died halfway — since there would be no row at all.

`SyncRun.Error` holds a short chosen label: an outcome name, or an exception type name. Never a
message from the provider and never an exception's text. A sync round reads third-party content by
the megabyte, and an error column is exactly the sort of place where a fragment of it would end up
stored and then rendered.

## Consequences

- A round is safe to repeat. Running it twice in a row inserts nothing, changes nothing and closes
  nothing the second time; only `LastSeenAt` moves, which is what it is for.
- A provider outage costs a round, not a catalogue. The jobs stay open and the reason is in
  `SyncRuns`.
- Nothing triggers a round yet. The scheduling — the worker host, a per-user scope, a distributed
  lock and the run times — is the next change, and until it lands the sync runs only from a test.
- A 401 ends a round and is recorded; it does **not** mark the credential invalid. `ProviderCredential`
  has no such marker, and adding one means a column, a migration, the status endpoint and the
  settings screen. That belongs in one change with the screen that shows it, not bolted onto this one.
- `ExecuteUpdateAsync` in the closing step is a precedent that needs reading carefully. The comment
  on the method says why it is safe for this table and why the reasoning does not transfer.
- No new dependencies.

## Alternatives considered

**Closing by comparing against a list of the slugs seen.** Exact, and it needs the whole catalogue in
memory and a query with thousands of parameters. The timestamp comparison gets the same answer from
a column that had to exist anyway.

**Trusting `meta.total` to decide the sweep finished.** It is a hint from the provider about a
catalogue that may change between two calls. The page count is the same kind of hint, but it is the
one that makes "a page came back empty too early" detectable, which is the only question the sweep
needs answered.

**Deleting jobs that left the catalogue.** Smaller table, and it would take applications and pipeline
history with it. A closed job costs a row.

**Loading the rows to close them.** Keeps every write inside the change tracker and the ownership
guard, at the cost of materialising every closed job. Worth revisiting the day `Job` gains an owner —
at which point the set-based statement stops being safe.

**One identical record in the domain for the entity to build from.** Avoids moving `CatalogJob` and
its enumerations, and pays for it with twenty duplicated fields and two sets of enumerations that
have to agree.
