# 16. Storing and refreshing the match score

Date: 2026-12-08

## Status

Accepted. Completes phase 3's second item, whose formula is [adr/0015](0015-the-match-score.md).

## Context

`JobScorer` turns a job and a profile into a `MatchScore`. Nothing stored it, so nothing sorted by
it. This decides where a score lives and what keeps it honest.

The job list the next item builds is the only reader that matters, and it asks for one thing: this
user's jobs, best first, a page at a time, with filters on top. That question has two possible
answers.

Computing the score per request means reading every job to show twenty of them, scoring all of them
in memory, sorting, and throwing the rest away — on every keystroke of a filter. Storing it means a
column and an index, and a new failure mode: the stored number can fall behind the job or the profile
it was computed from. A wrong score is worse than a slow one, because it sorts the list and looks
like it is working.

So the real decision is not whether to store it. It is what makes a stored score catch up.

## Decision

### `JobMatch`: one row per user per job

Personal, unlike the `Job` it points at. The catalogue is the provider's and identical for everyone;
what a profile makes of it is not. It carries the owner, the `IUserOwned` filter and the write-side
ownership check that every personal table here has, with its own BOLA tests on both sides.

| Column | Why it is a column |
| --- | --- |
| `Value` | what the list sorts by, so it is indexed with `(UserId, Value DESC)` |
| `SkillsScore`, `SeniorityAdjustment`, `HiringModelAdjustment`, `SkillsUnknown` | the parts the screen shows beside the number |
| `AlgorithmVersion` | which rule produced this row |
| `ComputedAt` | when this score last **changed** |
| `Matched`, `Missing` | two `jsonb` columns: the explanation, read only with the score that owns it |

The explanation is stored rather than recomputed at render time, because it has to agree with the
number beside it. Recomputed against a profile edited since, it would show a reason that does not add
up to the score it explains.

### The score is a value object the row reassembles

`JobMatch.Score` rebuilds a `MatchScore` from its columns, and `Update(score, at)` compares the two
and returns whether anything moved. This is where the hand-written equality from
[adr/0015](0015-the-match-score.md) earns its place: the comparison covers the version, every part
and both skill lists, so "nothing changed" means nothing a reader could notice changed.

`ComputedAt` therefore means *when this score last changed*, not when it was last checked — the same
reading `Profile.UpdatedAt` has. The other meaning would mark every row fresh after every sync round
and say nothing, and what time the pass ran is already recorded once, for everybody, in `SyncRuns`.

### Recalculation walks the whole catalogue, every time

`JobMatcher` reads the profile once, then pages through every job by keyset on the primary key and
upserts the batch. It does not try to work out which jobs need rescoring. Three things invalidate a
score — the job changed, the profile changed, the rule changed — and only the first is visible in the
catalogue. Tracking the other two would be a second rule to keep in step with the first, and the
failure mode of getting it wrong is a wrong score on screen, which is the thing this feature exists
to prevent.

A version bump needs no migration to find the stale rows. The version takes part in the comparison,
so the next pass sees every row as changed and rewrites it.

Keyset paging rather than an offset, because a recalculation has to see every job exactly once and
`SKIP` shifts under a sync round inserting rows while it reads. The batch is a bound on memory, not a
tuning knob: an advert may be 200 kB, and the whole catalogue in one list would be all of them at
once.

### No profile, no rows

Somebody who has not saved a profile gets no matches. Scoring against nothing is well defined —
every skill is missing, so every job scores zero — but a table of zeroes says nothing an absent row
does not say more cheaply, and the list it would sort is tied either way.

### Two triggers, and what each one is for

**A successful sync round**, inside the lock it already holds, for everybody with a profile rather
than only the account whose token paid for the round. The catalogue is shared, so one person's sync
refreshes the jobs that everyone else's scores were computed from. Unconditional after a success,
not skipped when the round changed nothing: the gate looks obvious and is wrong, because a profile
saved while the process was down, or a changed rule version, leaves every score stale with nothing in
the catalogue to announce it. A failure inside one user's recalculation is logged and swallowed, per
user, so one broken profile does not cost everybody else their scores — the sync itself succeeded and
saying otherwise would misreport what happened.

**A profile save that changed something**, in the request, before the response. The screen the next
item builds reads these rows immediately; left to the twice-daily sync, the list right after
onboarding would be sorted by a profile that no longer exists. `IProfileStore.SaveAsync` now reports
whether anything changed, which is information `Profile.Replace` already produced and the store was
throwing away.

A failed round is the one case that rescores nothing. Nothing in the catalogue moved, so there is
nothing new to compute.

## Consequences

- A profile save now costs a walk of the catalogue. Bounded by its size, and only rows whose score
  moved are written, so a second save of the same profile writes nothing — but it is work inside a
  request, and a catalogue an order of magnitude larger than this provider's would be a reason to
  revisit it. The honest alternative then is a queue, not a background pass: anything slower than the
  request means showing a list sorted by the previous profile.
- Scores exist only for users with a profile and are created lazily, so a fresh instance has an empty
  `JobMatches` table and the first profile save fills it.
- The `(UserId, Value DESC)` index is the one the job list will read. Nothing reads it yet, which is
  why this ADR names it rather than leaving the next item to discover it is missing.
- A closed job keeps its score. Somebody may have applied to it and the pipeline still shows it;
  skipping closed jobs would leave rows holding an older rule's answer with nothing to bring them
  forward.
- The recalculation is the first place where a background pass writes personal rows for several
  users in one go. It does so one scope per user, the same shape the sync round uses, so the global
  filter and the ownership check apply to every write.
- A sabotage sweep over the new rules — the change detection, the timestamp, the list copying, the
  keyset walk, the counts, both triggers, their order and the filter exception — found a failing test
  for 22 of 23 mutations. The exception is making the profile-save trigger unconditional: it writes
  the same rows and the same timestamps, so it costs work and changes nothing a test can see. The
  gate stays as an efficiency claim, stated here rather than implied by coverage. The sweep also
  found a real weakness: the "a failed round rescores nothing" test passed against an empty
  catalogue, where rescoring and not rescoring are indistinguishable. It now seeds a job first.

## Alternatives considered

**Computing the score per request.** No staleness, no version, no triggers, and no index: every
filtered page would read and score the whole catalogue. It also makes the number unexplainable over
time — "why did this move?" has no answer when nothing was ever recorded.

**A materialised view, or scoring in SQL.** The database would do the sorting and the arithmetic in
one place, at the cost of writing the scoring rule twice, in two languages, with no shared tests. The
rule is the part of this feature most worth testing.

**Recomputing only the jobs a sync round touched.** The obvious optimisation, and it answers only one
of the three reasons a score goes stale. Correct for the easy case and silently wrong for the two
that matter.

**A `NeedsRescore` flag on the profile, drained by the worker.** Keeps the request fast and leaves
the job list sorted by the old profile until the next pass — which, for the twelve hours after
somebody fills in their profile, is exactly when they are looking at it.

**Deleting a user's matches when they clear their profile.** Tidy, and it loses the distinction
between "scored as zero" and "never scored". An empty profile is a profile; it scores every job zero,
which is the truthful answer and leaves the list tied.
