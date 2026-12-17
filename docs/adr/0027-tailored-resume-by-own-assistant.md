# 0027 — The tailored résumé, reworded by the person's own assistant

Status: accepted · 2026-12-16

## Context

[ADR 0026](0026-tailored-resume-by-model.md) added a model mode that calls a provider's API with the
operator's key. Many people, this project's owner among them, have a chat subscription (Claude Pro,
ChatGPT Plus) and no API access. A chat subscription gives no key a server could use, so for them the
model mode does nothing. 0026 recorded an assisted manual mode as the decided next step.

The forces:

- The check is the security boundary. It must run on the server whoever wrote the answer, and a
  pasted answer is less trustworthy than a model's, not more: anyone can type anything into the box.
- Chat assistants do not enforce a JSON schema. Claude usually wraps its JSON in a ```` ```json ````
  fence and often adds a sentence before or after it.
- Copying and pasting takes minutes. The catalogue syncs at 06:00 and 18:00, and the person may save
  a new résumé version in between. Each line is identified by its position (`b1`, `b2`, …), so an
  answer written for one selection would put text under the wrong lines of another.
- People open a dialog and close it again. An abandoned copy should leave nothing to clean up.

This record extends 0026 and supersedes nothing.

## Decision

### The prompt is rebuilt, not stored; a fingerprint ties the answer to it

Three approaches were considered:

| | How the answer is tied to its prompt | Verdict |
|---|---|---|
| A | The prompt is built on demand with a fingerprint; the row is created on paste | **Chosen** |
| B | A row in an "awaiting answer" state is created on copy, holding the lines sent | Rejected: every abandoned copy leaves a row that needs an expiry, a status on screen and a rule against the one-pending-per-job guard |
| C | The check runs in the browser | Rejected: the check is a security boundary |

`GET /jobs/{slug}/tailored-resumes/prompt` runs the same path the worker runs: `ResumeTailor.ByRules`
over the current base version, `BulletIds.Enumerate` with a tag, `TailoringPrompt.Build`, with the advert
converted by the same `AdvertText`. The two parts are joined with a blank line, because a chat takes
one message. It answers the text and a fingerprint: the first 16 hex characters of the text's
SHA-256. Reading it creates nothing and counts toward no limit. The response is `private, no-store`,
because it holds the person's résumé lines.

The ids in this prompt carry a tag: four hex characters of the SHA-256 of the lines' text
(`b1-3fa2`, from `BulletIds.TagFor`). The model mode keeps the plain `b1`. A person may keep several
chats open, and an answer copied from the one about another job would otherwise name the same `b1`,
`b2`… and pass the id check with text about other lines. With the tag it names ids these lines do not
have. An answer about the same lines, from another job's chat, still passes: its text is about these
lines.

The fingerprint travels with the screen, never inside the prompt. An assistant cannot be trusted to
echo it back, and the person never has to see it. Because it is deterministic, reopening the dialog
later gives the same value as long as nothing has changed.

### The paste is checked twice

`POST /jobs/{slug}/tailored-resumes` with `{"method":"manual","answer":…,"fingerprint":…}`.

**At the API.** The API rebuilds the prompt and compares fingerprints. A mismatch answers 409 "The
job or the résumé changed since the prompt was copied." The answer is read too. An answer with
nothing in the requested shape gets 422 "The answer is not in the shape asked for.", and one whose
ids are not exactly the ones sent gets 422 "The answer is not about the lines that were sent." A
wrong paste is reported at once, does not become a failed row, and spends nothing of the daily limit.
Only then is a `TailoringMethod.Manual` row created. It carries the answer and the
fingerprint in two nullable columns.

**At the worker.** The worker repeats the comparison. A sync landing in the seconds between the paste
and the pass fails the row as `TailoringFailure.SelectionChanged` rather than printing it.

The daily generation limit applies. The token budget does not, because the server spends nothing, and
no model needs to be configured. The answer is cleared from the row when the row ends, whatever the
outcome. Only the reworded lines remain, in the stored document, as in the model mode.

### Only the envelope is forgiven

`RewriteAnswer.Extract` takes the body of the first fenced block. Failing that, it takes the span from
the first `{` to the last `}`, and failing that, the text itself. The fence is tried first because the
closing sentence may itself hold a brace.

What comes out goes to the same strict `RewriteAnswer.Parse` and the same `BulletRewriteCheck` as a
model's answer:

- exactly the ids sent;
- no added numbers;
- no technologies the original line did not have.

The model path keeps calling `Parse` directly. A provider that was handed a schema has no reason to
wrap its answer.

## Consequences

- The reworded résumé works with any chat assistant and no key, at no cost to the server. The page
  always shows the button.
- The answer is untrusted input end to end:
  - size-limited to 64 KiB of UTF-8, with the route's body limit raised to 512 KiB so that the
    validator, not the transport, is what refuses an answer that is too long, even one whose every
    character a client escaped to the six bytes of `\u0001`;
  - refused with a NUL character, which PostgreSQL text cannot hold;
  - strictly parsed and checked line by line;
  - never rendered as HTML and never logged.
- What reaches the person's assistant is what 0026 sends a provider: the kept lines, the job's
  skills and title, and the advert. Where it goes from there is the person's choice, made in their own
  chat.
- A click for a job that already has a pending row of its own kind gets that row back. A paste does
  not, since no pending row holds its answer: it gets 409 "A generation for this job is still
  running.", and the screen keeps the answer to send again. A click for the other kind gets the
  same 409. Requests and pastes for one person go through the same per-person lock (0026).
- Editing the lines by hand before the PDF remains the later review screen (approach C of 0026).
