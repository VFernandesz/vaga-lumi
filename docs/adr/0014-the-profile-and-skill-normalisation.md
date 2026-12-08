# 14. The profile and skill normalisation

Date: 2026-12-08

## Status

Accepted. Opens phase 3, whose first item is the profile with weighted skills and normalised
synonyms.

## Context

Scoring a job against a person needs both sides in the same vocabulary. The job side arrives from
the provider as free text: `Job.Skills` holds whatever the advertiser typed, trimmed and bounded but
not interpreted. The profile side will be typed by hand on a settings screen. Nothing makes the two
agree on spelling.

The spellings that differ are not exotic. `.NET`, `.NET Core`, `dotnet` and `netcore` are one skill;
so are `Postgres`, `PostgreSQL` and `psql`; so are `Node`, `Node.js` and `nodejs`. A profile that
says `.NET` and a job that says `dotnet` would score zero against each other, and the score is the
whole point of the phase — a wrong score is worse than no score, because it sorts the list.

This ADR covers the vocabulary and the profile entity. The score itself is the next item and is
deliberately not decided here.

## Decision

### A canonical key, reached in two steps

`SkillKey` is the canonical identity of a skill, and `SkillVocabulary` produces one in two steps:

1. **A fold that needs no table.** Trimmed, lower cased, accents dropped (so `Sênior` and `senior`
   are one word), internal whitespace collapsed.
2. **A curated synonym table.** The folded form is looked up; a hit gives the canonical key, a miss
   keeps the folded form as the key.

A skill the table does not know therefore still works. It gains no synonyms — which is the honest
answer, not a silent approximation — but it matches itself across case and accents.

### The fold keeps punctuation

Stripping punctuation is the obvious third rule and it is wrong. `C#` and `C++` both become `c`,
which collides with the C language: one rule meant to improve recall produces three wrong answers,
and the wrongness is invisible in the score. What unites different spellings is the table, which is
curated, reviewed and tested — not a transformation applied blindly to every input.

### The table errs towards recall only where the merge is beyond doubt

`Postgres` is PostgreSQL; `golang` is Go; `k8s` is Kubernetes. Those are not judgement calls. The
doubtful pairs stay apart: AngularJS is not Angular, Ruby is not Ruby on Rails, SQL is not SQL
Server, and nothing in the table makes Java and JavaScript the same skill. A test asserts each of
those separations, because the cost of a wrong merge is asymmetric — a missing synonym shows up as a
job scoring lower than it should, which is visible and fixable; a wrong merge shows up as a job
scoring higher than it should, which looks like the system working.

Entries with no synonyms at all are still worth a row, for their display name: a profile should read
`PostgreSQL` and `AWS`, not `postgresql` and `aws`. An unknown skill is shown as it was typed.

### The table lives in the domain, as code

It is a static table in `Vaga.Lumi.Domain.Skills`, not a configuration file and not a database table.
The reasons are that it is a domain rule the scoring branches on, that it belongs under review like
any other rule, and that a test can enumerate it. Building the lookup refuses a duplicated alias by
throwing at the first use of the type, because an alias claimed by two canonical skills has no right
answer and keeping one of them silently would make a typo change what a profile matches.

A curated list is a maintenance cost that grows with the catalogue. The alternative — asking a
language model to decide whether two skills are the same — is rejected for the input side of a
deterministic, reproducible, versioned score: the same profile and the same job must produce the same
number next month. Phase 3's optional second version of the score already has a place for a model,
reading the advert for requirements that are not in the skill list at all, as an extra signal that
never replaces the rule.

### A stored key is read back as itself

`SkillKey.From` folds and resolves synonyms; `SkillKey.FromCanonical` trusts the value it is given
and is what persistence uses. The separation matters the day a synonym is added: re-folding on read
would mean every stored row quietly reporting the new key while the database still held the old one,
so a key that was canonical when it was written stays what it was until something migrates it on
purpose.

### The profile is replaced whole

`Profile.Replace` takes a `ProfileDraft` with everything in it. A field-by-field patch would have to
guess whether a skill that was not sent was removed or merely omitted, and guessing wrong silently
deletes what somebody spent time entering. Replacing whole also makes the save idempotent, which is
what lets `Replace` return whether anything actually changed — the signal that decides whether to
write at all, and in the next item whether every score needs recomputing.

Two skills that normalise to the same key are **refused**, not merged. Merging would have to choose
one of the two weights, and either choice discards something that was typed deliberately. The person
sees `'Postgres' and 'PostgreSQL' are the same skill (postgresql). Keep one of them.` A repeated
contract preference is dropped instead of refused, because a second copy carries no second piece of
information to lose.

### Weights are 1 to 5

Short on purpose. The difference between "I have used it" and "this is what I do" is worth
expressing; the difference between 63 and 67 is not, and a wide scale only invites tuning numbers to
chase a ranking. Years of experience are optional and bounded at 60, which also catches a year typed
where a count of years belongs — `2019` would otherwise outrank everything else forever.

### Skills are one `jsonb` column

The opposite choice to `Job.Skills`, which is a PostgreSQL array with a GIN index, and for the same
reason: the shape follows the question. A job's skills are searched across every job, so they want an
index. A profile's skills are only ever read as part of the profile that owns them — one row per
user, and no query asks which users hold a skill — so a child table would add a join and a second
write path to buy an index with no reader. `SkillKey` is stored as its canonical string through a
value converter rather than as a nested object, so the column holds a flat array.

One profile per user is a unique index on `UserId`, not only a convention in the store: two rows
would make every read for that user fail with no way back through the application.

### A profile change is not an audit event

`AuditLog` records the sensitive actions named in the plan: login, a token being stored or removed,
an export. A profile edit is ordinary personal data under the user's own control, and recording every
weight adjustment would dilute a trail whose value is that everything in it matters.

## Consequences

- The job side is not normalised yet. `Job.Skills` still holds provider text; the scoring item is
  what will canonicalise it on the way into a comparison, and `SkillKey` is the type that makes
  comparing a raw spelling with a canonical one fail to compile.
- The table will need entries as the catalogue grows. That is visible work with a test to add beside
  it, which is the intended trade against a clever rule nobody can predict.
- The profile is reachable at `GET`/`PUT /me/profile` and editable at `/perfil`. `GET` answers 200
  with an empty profile rather than 404 for somebody who has never saved one, since both mean
  "nothing filled in yet" and two shapes for one meaning is a second branch in every screen. `PUT`
  answers with the stored profile rather than 204, because the server canonicalises what it was
  sent: the response is where the caller learns that `postgres` is now `PostgreSQL`.
- The validator mirrors every rule the domain enforces by throwing. That duplication is deliberate —
  throwing is right for an invariant and wrong as an HTTP response, where an unhandled
  `ArgumentException` is a 500 naming no field — and the constants come from the domain types so the
  two cannot drift.
- Renaming a canonical key becomes a data migration, since keys are stored. The keys are chosen to be
  readable in a URL (`?skill=dotnet`) because the plan puts them in one.

## Alternatives considered

**Fuzzy matching (Levenshtein, trigram similarity).** Handles typos and needs no table, and gets
`Java`/`JavaScript` and `C`/`C#` wrong — the pairs where being wrong is most expensive. A threshold
tuned to separate those would also separate `postgres` from `postgresql`.

**A language model normalising skills.** Plausible answers, no table to maintain, and not
reproducible: the same profile would score differently on different days, with a cost and a
dependency on the input side of every comparison. Rejected for the deterministic rule; it still has
a place in the optional second version of the score.

**The synonym table in the database.** Editable without a deploy, which sounds like an advantage
until the rule that decides scores is changeable without review, test or history. It also makes the
domain depend on data being seeded correctly in order to be correct at all.

**A child table for the skills.** More normal and more queryable, buying an index that nothing in
this application's design reads. Also a second write path for every save, where the point of
`Replace` is that the profile is written as one value.

**Merging duplicate spellings instead of refusing them.** Friendlier, until it picks a weight. The
person typed two numbers; silently keeping one of them is the kind of helpfulness that is discovered
weeks later.
