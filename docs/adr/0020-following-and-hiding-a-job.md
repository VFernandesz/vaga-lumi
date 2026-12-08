# 20. Following and hiding a job

Date: 2026-12-08

## Status

Accepted. Third and last part of phase 3's third item, after
[adr/0018](0018-the-job-list.md) and [adr/0019](0019-the-job-page.md).

Local only: the decision is recorded here and nothing is told to the provider yet. Forwarding it to
`PUT`/`DELETE /eu/vagas/{slug}` and `/eu/ocultas/{slug}` is a separate change, with an outbox and a
retry policy, and it is deliberately not in this one.

## Context

The catalogue is shared. `Job` is one row per slug for everybody on the instance, because a sync
round is paid for by whichever account's token ran it and republishing it per user would be both
wasteful and against the provider's terms.

The provider does have a notion of a hidden job — `CatalogJob.Hidden` arrives with every job in
every round — and `Job.FromCatalog` drops it. That is correct and it is the whole problem: the flag
belongs to the account whose token fetched the round, and the row it describes is read by everyone
here. Keeping it on the job would hide one person's rejects from the next person.

So "I am following this" and "stop showing me this" need somewhere personal to live.

## Decision

### A personal entity with two independent flags

`JobInterest` is `(UserId, JobId)` unique, carries `Tracked`/`TrackedAt` and `Hidden`/`HiddenAt`,
and implements `IUserOwned` — which is all it takes to pick up the global query filter and the
write-side ownership guard (`AppDbContext.ApplyUserScoping`), and what
`UserScopingModelTests` fails over if an entity ever claims the interface without the filter.

Two booleans rather than one state enum. They answer different questions: following is "come back to
this", hiding is "do not show me this". A job can be both — a process that ended badly is the
obvious case, and a candidate who wants to remember *not* to apply again is another — and one enum
would make that unrepresentable for no gain.

### The row survives being emptied

Untracking and unhiding leave both flags false rather than deleting the row. It stays the one place
anything personal about a job can hang: the pipeline card in phase 4, and the delivery state of the
call that tells the provider. Deleting and recreating would cost a round trip to save a row, and
would throw away `CreatedAt`, which is the only record that this reader ever looked at this job.

A row is still never *created* by an undo. `DELETE /jobs/{slug}/hidden` on a job nobody hid answers
the cleared state and writes nothing — otherwise a client walking the catalogue to clear flags it
never set would leave an empty row behind for every job in it.

### Four idempotent routes, no bodies

```
PUT    /jobs/{slug}/tracking     DELETE /jobs/{slug}/tracking
PUT    /jobs/{slug}/hidden       DELETE /jobs/{slug}/hidden
```

The state is the method and the URL: there is no body, so there is nothing a client can get half
right and nothing to validate beyond the slug. Both verbs are idempotent, which makes a double
click, a retry after a timeout and a redelivery the same call sent twice.

It also matches the provider's own shape one for one, which is not a coincidence — it is why this
shape was chosen. When the outbox lands it will forward one call per call rather than translating
between two models of the same decision.

Each route carries `AddEndpointFilter<AntiforgeryFilter>()`. They are mapped by one helper rather
than written out four times, because four hand-written registrations are four places for that filter
to be forgotten — which is precisely the mistake [adr/0007](0007-github-login-and-server-side-sessions.md) is
about, since `UseAntiforgery` alone enforces nothing for a JSON endpoint.

The answer is the resulting state rather than 204, so a screen that has just hidden a job knows what
to draw without asking again, and both verbs answer the same body.

### Hiding filters the list and nothing else

`JobListQuery.IncludeHidden` defaults to false, so hidden jobs leave the list. It is the only filter
whose default removes something the reader did not name on this request — they named it when they
hid it — and it is still a filter: `?ocultas=1` on the screen, `?includeHidden=true` on the API, and
the screen says so in as many words.

The job's own page stays readable. A hidden job keeps its URL working for a link in a message or an
open tab, and that page is where unhiding is offered. Hiding is about the list, where the job was in
the way; it is not an unpublish.

The filter tests the flag, never the existence of the row. Reading "has a row" as hidden would make
unhiding hide the job for good.

### The decision travels with every job, in one shape

`JobInterestState` — two flags and their timestamps — is what each card carries, what the job page
carries, and what each of the four routes answers. A job nobody has decided anything about has no
row at all, and the projection turns that into two falses rather than a null.

One shape in three places means the front-end has one parser and one component, and a screen that
has just acted can replace what it was showing with what it got back. Carrying only two booleans on
the card would have meant a second shape for the list.

The web reader is strict in the same way it is about the score: a decision that is **present but
malformed** fails the whole page, because a button offering to follow a job the reader already
follows is a wrong answer rather than a missing one. An **absent** one is read as "no decision",
which is what an older server or a trimmed response means, and what an undone decision looks like
anyway.

### One client component, because there is exactly one thing to click

`web/src/app/_components/job-actions.tsx` is the only `"use client"` component in the job screens.
It shows what the server rendered, replaces it with what the API answered, and then calls
`router.refresh()` so the server component around it re-renders — which is what makes a job just
hidden leave the list it was drawn on.

`sendInterest` reports `missing` separately from `failed`. A sync round can drop a job between the
page being drawn and a button being pressed; telling the reader to try again would be wrong, because
trying again cannot work.

### The clock is truncated to the column's resolution

`timestamptz` keeps microseconds and a `DateTimeOffset` counts 100-nanosecond ticks, so the answer
to the call that *inserts* a row carried three digits the stored row did not. Repeating the call
then answered a different body for the same state — against a promise this route makes in writing.

`JobInterestStore` truncates the clock to a microsecond before applying anything, rather than
relying on how the driver rounds. The test that caught it compares the two answers as raw text;
asserting on the parsed booleans would have passed.

## Consequences

- One new table, one migration, three indexes: the unique `(UserId, JobId)` the store finds a row
  by, and two partial indexes on `(UserId, Hidden)` and `(UserId, Tracked)` filtered to the true
  rows — the list asks "which of this reader's jobs are hidden" on every page, and the followed ones
  will be a screen of their own.
- The job list now does two left joins against filtered sets. Both filters land inside their join
  because the join reads each set as a set, which is the same property
  [adr/0018](0018-the-job-list.md) depends on for the score — and here it is what keeps one reader's
  hidden job from disappearing from another's list. There is a test for exactly that.
- A reader cannot yet see "my followed jobs" as a list. The index for it exists; the screen is
  phase 4's pipeline, which is where that list belongs.
- Nothing is sent to the provider. A decision made here is invisible in the Rebase panel until the
  outbox lands, and the next sync round will keep overwriting nothing, since `Job.FromCatalog`
  already drops the provider's own flag.
- `JobInterestState.None` is the shape of "no decision", and it is indistinguishable from an emptied
  row. Nothing remembers that a job was once hidden and then shown again; if that ever matters, the
  audit trail is where it would go, not here.
