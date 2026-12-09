# 0024 — The base résumé, in versions

Status: accepted · 2026-12-09

## Context

The tailored résumé is the last item of phase 4, and it generates from something. That something is
the base résumé: the one document in this application a person types from scratch rather than syncs,
and therefore the only one that cannot be recovered by running something again.

Two requirements already written down decided most of the shape:

- The plan's routes are plural — `GET /resumes` — which only means something if there is more than
  one résumé to list. A résumé that is edited in place has nothing to list.
- The generation has a no-LLM mode (`Llm__Provider=None`) that picks which lines a tailored résumé
  keeps by matching them against the job's skills. That is only possible if a line carries skills.

A third came out of the generation itself. A stored PDF has to record the base version it came from,
or "this is what I sent them" stops being answerable six months later — which is exactly when
somebody asks.

## Decision

### A row is a version, and a version never changes

`ResumeVersion` holds a `Version` number counted per user from 1 and a frozen `ResumeDocument`.
Saving an edit inserts a new row; the current résumé is the highest number. Nothing is updated and
nothing is deleted.

There is no `IsCurrent` column. A flag beside a number is a second thing that can disagree with the
first, and keeping the two in step is work with no upside: `MAX(Version)` already answers it. The
flag exists only in the responses, computed per request, because a client holding one version has
nothing to compare it with.

The number is per user rather than global because it is shown. "Versão 3" has to mean the third one
this person saved, not the third one the instance ever stored. The pair `(UserId, Version)` is unique
in the database, so two saves racing for the same number end in one of them being refused rather than
in two rows both claiming to be version 3.

Immutability is what the next change needs, and it is also cheap insurance: a bad edit costs nothing,
because the previous version is still there.

### Saving an identical document writes nothing

The store compares the submitted document with the current version and, when they are equal, returns
that version with `Changed: false`. A screen that submitted without editing, or a double-clicked
save, must not fill somebody's history with identical rows — and the next change generates a PDF per
version, where one per button press would be a bill.

This is what makes `ResumeDocument` equality load-bearing rather than decorative. Every piece of the
document compares by value, and the lists compare element by element **and in order**: moving a job
to the top is an edit somebody made on purpose, and a comparison that treated the lists as sets would
store it as nothing. The HTTP layer answers 200 either way, with the version in the body — a 201 for
the new one and a 200 for the no-op would make a client branch on the status code to learn something
the body already states, and a re-sent save is not an error.

### The document is one `jsonb` column

Five child tables would be the orthodox answer and the wrong one here. A résumé is only ever read
whole, a version is frozen, and nothing queries inside one: there is no "find me everybody who
worked at Acme" in a single-user application. The `jsonb` column makes a version one row, one read
and one write, and it follows the precedent `Profile.Skills` already set (`docs/adr/0014`).

It also makes the sections that are deliberately missing cheap to add. Projects, languages,
certifications and links are each a field on the record when they come — no table, no migration
beyond the default, and an old document that lacks the field reads back with it empty.

The converters keep the column readable: a month is stored as `"2024-03"` and a skill key as
`"csharp"`, not as `{"Year":2024,"Month":3}` and `{"Value":"csharp"}`. A wrapper object in every row
is a shape nothing else can read and a migration to undo later, so there is a test asserting what
actually landed in the column rather than only what round-tripped.

### A period is two months, and the end is nullable

`YearMonth` has a year and a month and nothing else. Résumés are written in months, so a `DateOnly`
would make every form invent a day — and the day it invents ends up printed. Its text form,
`yyyy-MM`, sorts lexicographically in chronological order, which is why it is also the form on the
wire and in the column.

A null end means "still there". A sentinel — today, or 9999 — would be a lie that sorts correctly.

Overlapping entries are allowed, and nothing checks for them: two jobs at once is ordinary in this
industry, and a rule against it would refuse a true résumé. The one ordering rule enforced is that
an entry cannot end before it started, and a job that starts and ends in the same month is fine,
because short contracts exist.

### A bullet carries canonical skills

`ResumeBullet` is a type rather than a string because of its tags: canonical `SkillKey` values, not
free text, so a line tagged `.NET` and a job asking for `dotnet` match and the mistake of comparing
spellings does not compile.

The tags do two jobs. They are how the rules mode selects lines with no model at all, and with a
model they are what lets the prompt carry the relevant lines instead of a whole career — cheaper, and
the smaller thing to hand a third party (security rule 9).

A tag is a claim about the line, so an untagged bullet is not a broken one: it is a line always worth
printing, like "led the migration", and the rules mode keeps those.

### The printed skills are a snapshot, not the profile's

`ResumeSkill` is not `ProfileSkill` and is not derived from it. A profile's skills are the input to
scoring and carry a weight; these are a section of a document and carry an order somebody chose.

Deriving them would be the tempting move and the wrong one: a version read next year would print
whatever the profile happens to say then, and a PDF generated from it would no longer match the
document it was generated from. Two spellings of one skill are refused rather than de-duplicated,
the way a profile's are — a printed list showing both "Postgres" and "PostgreSQL" is a mistake
somebody wants to be told about.

### The core sections, and one résumé

Header, summary, experience, education, skills. No projects, no languages, no certifications, no
links, and no language field on the document.

Links are the one omission with a reason beyond scope: a link is the only field here that needs
thought rather than a length bound — which schemes to allow, and whether anything ever fetches one
(security rule 8 says nothing does). It gets that thought in its own change.

One résumé, not one per language. A second language is a second document, and the model would carry
a field that only ever means "which of my two résumés is this" — which is what the version list
already shows.

### Nothing saved yet is a 404

`GET /me/resume` answers 404 before the first save, unlike the profile, which answers an empty
object. A résumé with no name is not a shape this model can hold, so there is no honest empty one to
answer with — and the screen has to tell "nothing saved yet" from "could not read it", because an
empty form saved over a résumé that merely failed to load is how an evening of typing disappears.
The web client's reader returns three answers rather than a nullable one for exactly that reason.

## Consequences

- History grows one row per edit, and only per edit. A `jsonb` document of a long career is a few
  kilobytes, and a request body is bounded at 128 KiB before validation runs, so a person who edits
  their résumé every day for a year costs kilobytes.
- Nothing prunes old versions. If that ever matters it is a scheduled job, not a change to this
  model — and it would have to consider the PDFs that name the versions it would delete.
- A version is read whole or not at all. A screen that wanted only the headlines of fifty versions
  would be reading fifty documents, which is why the history route projects the counts and the name
  in the database and never ships the documents.
- The validator at the edge mirrors every bound the domain enforces by throwing. That is duplication
  on purpose, for the reason `docs/adr/0014` gives: throwing is right for an invariant and wrong as
  an HTTP response, where an unhandled `ArgumentException` is a 500 that names no field. The
  constants come from the domain types, so the two cannot drift into a state where a value passes
  validation and then throws.
