# 18. The job list

Date: 2026-12-08

## Status

Accepted. First part of phase 3's third item: the list and its filters. Following and hiding a job
come next and will narrow the same query.

## Context

The catalogue is synced ([adr/0011](0011-the-local-catalogue-and-the-sync-round.md)) and every job
carries this user's score ([adr/0016](0016-storing-and-refreshing-the-match-score.md)). Nothing read
either one: the only way to see a job was to query PostgreSQL by hand.

The screen that reads them has to answer one question — *this user's jobs, best first, a page at a
time, with filters on top* — and it decides four things that are easy to get quietly wrong: how the
score joins a job, what order a paged list is in, what a filter word means on each side of the wire,
and what the list does when it cannot read the catalogue.

## Decision

### A read model, not the catalogue store

`IJobListStore.ListAsync` takes a `JobListQuery` and returns a `JobListPage` of flat `JobListing`
records. It joins `Jobs` to `JobMatches` with a **left** join and projects in the database.

The join is left because a job without a score is still a job. A reader with no profile has no
`JobMatch` rows at all, and a job that arrived since the last round has none either; an inner join
would present a filtered catalogue as the whole one. The score sorts and filters a list — it never
hides a job, which is the rule [adr/0015](0015-the-match-score.md) exists to keep.

`JobCatalogStore` was not extended for this. It reads and writes entities for the sync round; this
reads a projection for a screen, under the global query filter that makes `JobMatches` this user's
rows and nobody else's.

### Three sort keys, none of them a null

```
coalesce(score, -1) desc  ·  coalesce(published, min) desc  ·  id
```

Ties are the normal case, not the edge case: everything a reader without a profile sees is unscored,
and whole bands of scores come out equal. Offset paging over a non-deterministic order silently
repeats a row on page two and drops another, so the order ends in `Job.Id`, which is unique.

The sentinels are the part worth writing down. PostgreSQL sorts nulls **first** under `DESC`, so an
unscored or undated job would lead the list — the opposite of the intent. The direct remedy is a
null-check key in front of each column:

```csharp
.ThenBy(row => row.Job.PublishedAt == null)        // dated first
.ThenByDescending(row => row.Job.PublishedAt)      // newest first
```

That is what this did first, and it works: five keys, five `ORDER BY` terms, tests green. It was
replaced because coalescing says the same thing in one key rather than two, and says it without the
result depending on where the provider puts a null — a dependency that is invisible in the LINQ and
would change meaning under a different database.

The cost is that no index can satisfy the order. None could anyway: the first key depends on a left
join, so the sort was always going to be a sort.

### A derived `SkillKeys` column, and the index moved onto it

`?skill=dotnet` has to match an advert tagged `.NET Core`. The URL carries a canonical key from the
vocabulary in [adr/0014](0014-the-profile-and-skill-normalisation.md) — that ADR already said the
keys are spelled to be readable in a URL — while the provider's tags are free text.

So `Job` keeps a derived `SkillKeys`: the normalised keys of its three tag lists, deduplicated, in
order. The GIN index moved from the raw `Skills` array onto it. The old index answered the right
question against the wrong column: a containment search over provider spellings matches only a
reader who guessed the provider's spelling.

`Job.Differs` compares the derived column too, so the first sync round after the migration backfills
every row and reports it as updated — which it is. The alternative, a one-off backfill in the
migration, would hard-code today's vocabulary into a file that must never change again.

### The API refuses a word it does not know; the screen drops it

`GET /jobs?level=Mid-level` is a 400 with a `ProblemDetails` listing the accepted words. A machine
reader must not be handed a different answer than the one it asked for.

The screen does the opposite: `/vagas?nivel=plenno` opens, shows every seniority, and leaves the
seniority select on *Qualquer*. A shared link with a typo in it should still open, and the form shows
which filters are actually in force, so nothing is hidden by the leniency. The API is still the one
enforcing the bounds — the screen never sends a word it did not recognise.

An empty filter is not an error on either side. `?nivel=` is what an untouched select submits, and
both sides read it as *no filter*; a blank value that 400s would make the form unusable.

A word is matched against the enum's **names**, not parsed into it. `Enum.TryParse` also accepts the
underlying number, and the two numeric cases fail differently: `?level=99` is caught by
`Enum.IsDefined`, while `?level=1` passes every check and filters by whichever member happens to sit
at position 1. That promotes the enum's numbering to a public contract and silently changes the
meaning of a saved link the day a member is inserted. A sabotage sweep found it — dropping
`Enum.IsDefined` changed no test — and the fix made the parse redundant rather than load-bearing.

### Filters live in the URL, in Portuguese

`/vagas?nota=70&skill=dotnet&nivel=pleno&contrato=pj` is the whole state of the screen. The search
can be bookmarked, shared and reloaded, the back button returns to the previous one, and the filter
form is plain HTML with no client-side JavaScript.

The URL is Portuguese and the API's query string is English, because `Mid` is not a word this
audience uses and `nivel` is not a name the contract should carry. One module translates, in one
direction: `web/src/lib/jobs.ts`. It accepts both spellings of a value (`nivel=pleno` and
`nivel=Mid`) so a link built from either half of the vocabulary opens, and writes only the
Portuguese one.

### Offset paging, with a ceiling

Page size defaults to 20 and is capped at 50; the page number is capped at 1000. Somebody browsing a
list wants page numbers and a total, which keyset paging does not give; the ceiling is what keeps a
deep offset from being a cheap way to make the database work hard. The sync round, which has no
reader waiting and no page numbers to show, keeps its keyset walk.

### A failure is not an empty list

`fetchJobs` returns `null` for every failure — timeout, 500, a body it cannot validate — and the
screen says it could not read the catalogue. "Nenhuma vaga" about a catalogue that was merely
unreadable is the one answer a job list must never give, the same reasoning that keeps the profile
screen from showing an empty form.

The response body is validated field by field rather than cast, and a `match` that is present but
unreadable fails the whole page instead of becoming *sem nota*: a job with a score shown as unscored
is a wrong answer, not a missing one.

## Consequences

- One query per page: a count and a page of rows, both bounded.
- The score band on a card (70 and 40) is presentation only. It changes how loudly a number is shown,
  never which jobs are listed.
- The job title is not a link yet. The job's own page, with the sanitised advert and the score's
  reason, is the next change; a link to a route that does not exist would be worse than plain text.
- Hiding a job, which arrives with the outbox, becomes another filter on this query rather than a
  second read path.
- `SkillKeys` is derived state in the database. It is rebuilt from the tags on every refresh, so the
  only way it can drift is a vocabulary change — and a vocabulary change makes `Differs` report every
  affected job, which is the behaviour that fixes it.
