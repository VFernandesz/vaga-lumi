# 15. The match score

Date: 2026-12-08

## Status

Accepted. Phase 3, item 2: the versioned, tested `JobMatch` calculation. This ADR decides the
formula. The entity that stores a score, its migration and the recomputation that keeps it fresh are
the next task and are deliberately not decided here.

## Context

The plan gives the score one job and two prohibitions: it orders the list, it explains itself, and it
never hides a job. Everything else follows from those.

Both sides are now in one vocabulary (`docs/adr/0014`): a job's skill tags and a profile's skills
both reduce to a `SkillKey`. What is missing is the arithmetic between them — and the arithmetic is
where a mistake is invisible. A broken sync throws; a broken score returns 73 and looks like a
working system. That is why this is a pure function in the domain with no clock, no database and no
network: given the same job and profile it returns the same number, and a test can say which number.

Three forces shape it:

- **It is stored, not computed per request.** The list is sorted and filtered by it, so it lives in a
  column with an index. A stored number computed by a rule that changes is a number nobody can
  explain, so the rule carries a version.
- **It must be explainable to the person.** Not a number, but a number with its parts: this much for
  skills, this much up for the seniority, this much down for the contract, and the named skills that
  matched and that did not.
- **Silence is not failure.** A job that lists no skills, and a person who has not filled in a
  profile, are both common and neither is a bad match. Scoring them zero would bury a job for its
  advertiser's omission.

## Decision

### Three parts, one clamp

```
value = clamp(skills + seniority + contract, 0, 100)
```

`skills` is 0 to 100 and carries the weight. The other two are adjustments in the tens: they reorder
jobs of comparable fit and cannot outweigh having the skills. Each part is stored alongside the total
so the screen can show the work, and the clamp is the last operation, so no adjustment can push a
score out of the range the UI and the sort assume.

### Skills: importance times held strength, over the strongest possible claim

Each skill the job asks for has a weight by where it was listed — core 3, merely listed 2, bonus 1 —
and each is scaled by the weight 1–5 the person gave that skill in their profile:

```
skills = round(100 * Σ(importance × held weight) / Σ(importance × 5))
```

The denominator is the strongest claim the profile *could* have made, not the one it did, so it does
not depend on which skills happen to be held. The profile weight is what makes coverage partial: a
skill weighted 1 of 5 covers a fifth of the requirement it meets, because "I have touched it" and
"this is what I do" should not score alike.

A skill listed twice at different importances counts once, at the strongest. A job asking for
`Postgres` as core and `psql` as a bonus is asking for one thing, and counting it twice would put it
in the denominator twice and in the explanation twice.

### Rounding half away from zero, in decimal

The division is `decimal` and ties round away from zero. Neither choice is arbitrary: this number is
stored, compared against a stored one and recomputed. A score that depended on how a binary floating
point division rounded, or on a rounding mode chosen by the runtime's default, would be reproducible
only by luck — which is the one property the whole design rests on. A test pins an exact tie (12.5%)
so the mode cannot be changed without a failure.

### Silence scores 50 with a flag, not 0

A job whose tags yield no readable skill gets `SkillsScore = 50` and `SkillsUnknown = true`. It is a
job this rule knows less about, not a worse job; the flag is what lets a screen say so rather than
present 50 as a measurement.

An unreadable tag among readable ones is skipped, not counted as missing — it is the provider's
noise, and charging the reader for it would lower the score of a job nobody could fail to match.

### An empty profile scores 0 on skills, truthfully

A null or empty profile is not a special case: every listed skill is simply missing. The score is 0,
every job ties, and a tied list keeps whatever order it already had rather than inventing a
preference from no evidence. `null` and an empty profile are treated identically, so the screen before
onboarding and the screen after a profile is cleared behave the same.

### Seniority by distance, contract by overlap

Seniority is arithmetic on the distance between the enum values: same +10, one step −5, two or more
−10. One step away is the adjacent job people actually take, which is why the penalty there is light.
The distance makes `JobSeniority` numbering load-bearing, so a test asserts the order rather than
trusting a comment.

Contracts: any overlap is +5, no overlap −10. Any overlap, because a job offering PJ or CLT to
somebody who will take PJ suits them, and counting the CLT against it would punish the job for being
flexible. The penalty is larger than the bonus because a contract that does not suit is a concrete
obstacle where one that does is merely expected. Either side being silent scores 0 — no preference
stated is not a mismatch.

### A version constant, and structural equality

`JobScorer.Version` is stamped onto every score. It is what the next task's recomputation will read
to decide what to redo after the rule changes, and it is asserted in the tests as a literal: compared
against the constant, the test would pass whatever the constant said, which is the one thing it must
not do.

`MatchScore` hand-writes `Equals` and `GetHashCode` over the two skill lists, because a record
compares collection properties by reference and the same score computed twice would come out unequal.
That is not a test convenience: the recomputation decides whether to write by comparing a fresh score
with the stored one, and under reference equality it would rewrite every row on every round.

## Consequences

- The numbers are now a published interface. Changing one changes every stored score, which is what
  the version exists for — and what makes the change a visible migration rather than a quiet drift.
- Every constant and every branch of the formula is pinned by a test asserting an exact number, not a
  range. A deliberate sabotage sweep over the rule — each weight, each adjustment, the clamp, the
  rounding mode, the de-duplication, the importance order, the unreadable-tag branch — found a test
  failing for all of them but one: `decimal` versus `double`, which at this scale is exact in binary
  and so cannot be observed. It stays for the reason above, defended by a comment rather than a test.
- The score explains itself only as far as the skills: `Matched` and `Missing` name skills, while the
  two adjustments are numbers whose meaning the UI has to supply. That is enough for the screen the
  plan describes and is worth revisiting if it is not.
- Weights live in the domain as constants, not in configuration. A score that changes because a
  setting changed is a score with no history; this way the rule has one, in git.
- The formula does not read the salary, the company, the posting date or the stack beyond skills.
  Those are filters and sort keys in their own right, and folding them in here would make a single
  number carry preferences the person never stated.

## Alternatives considered

**A percentage of matched skills, ignoring the profile's weights.** Simpler to explain and it treats
a skill someone touched once as equal to the one they are hired for. The weights exist in the profile
precisely because that difference is the interesting one.

**Normalising against the skills actually held, rather than the maximum.** Makes the denominator move
with the profile, so adding a skill to the profile can lower a job's score. Scores that move for
reasons the person cannot connect to their edit are the fastest way to lose their trust in the sort.

**A multiplicative penalty (score × 0.8 for a contract mismatch).** Scales with the score, which
reads well, and it zeroes a strong match for a weak reason on a job with no skill tags. The plan is
explicit that the score never hides a job; an additive adjustment plus a clamp cannot.

**Scoring an unknown job 0 and letting the filter hide it.** Rejected twice over: it inverts the
meaning of 0 from "no evidence of fit" to "no information", and it makes the advertiser's omission
the reader's problem.

**An LLM scoring the fit.** Reads the advert rather than its tags, which is genuinely better
judgment, and is not reproducible, not free, and not explainable in parts. The plan keeps it as an
optional second opinion on top of this number, which is the right shape: the deterministic rule sorts
the list, the model comments on a job the person is already looking at.
