# Tailored résumé by the person's own assistant (manual mode) — design

Status: approved by the owner on 2026-12-16. Builds on D4a (rules, ADR 0025) and D4b (model,
ADR 0026).

## Intent

The model mode (D4b) needs an API key, and the owner, like many people, has a chat subscription
(Claude Pro) and no API access. This mode makes the reworded résumé usable with any chat assistant:
the screen shows the prompt the server built, the person pastes it into their assistant, pastes the
answer back, and the server checks the answer exactly as it checks a model's answer before printing
the PDF. No key, no server spend.

## Goals

- A third way to generate, next to "Gerar por regras" and "Gerar com IA": **"Gerar com meu
  assistente"**, always offered, whether or not a model is configured.
- The same prompt content as the model mode and nothing more: the lines the rules kept (with ids and
  tags), the job's skills, its title and a cut of the advert.
- The same check as the model mode: strict shape, every id once, numbers and technology terms backed
  by the original line; a line that fails keeps its original text.
- Works with what chat assistants actually return: the JSON inside a ```` ```json ```` fence, or with
  a sentence before or after it.

## Non-goals

- Editing the reworded lines by hand before the PDF (the review screen, approach C, stays a later
  item).
- Any integration with a chat product (browser extension, deep link). Copy and paste only.

## Anti-goals

- Loosening the check for pasted answers. Only the envelope around the JSON is tolerated; the JSON
  itself is read as strictly as a model's.
- A paste that prints lines under the wrong job or the wrong version of the résumé.
- State that lingers when somebody copies and never pastes.

## Approach

Considered:

1. **Stateless prompt, row created on paste (chosen).** The prompt is built on demand and has a
   fingerprint of what it contains. The row is created only when the answer is pasted, carrying the
   answer and the fingerprint; the worker processes it like a model row, with the pasted answer in
   place of the model call. Nothing exists for an abandoned copy.
2. **A row in an "awaiting answer" state, created on copy.** Holds the exact lines sent, so no
   fingerprint is needed, but every abandoned copy leaves a row that needs an expiry, a status in the
   UI, and a rule for how it interacts with the one-pending-per-job guard.
3. **Check and render in the browser.** Ruled out: the check is a security boundary and must run on
   the server.

## Design

### Prompt

- `GET /api/jobs/{slug}/tailored/prompt` → `200 { prompt, fingerprint }`; `404` no such job; `409`
  no base résumé. Built from the current base version, the job's current skills, title and advert,
  through the same `ResumeTailor.ByRules` → `BulletIds.Enumerate` → `TailoringPrompt.Build` path the
  worker uses, with the advert converted the same way the backlog converts it.
- The pasted text is one block: the instructions, a blank line, then the data part.
- The fingerprint is a short hash (SHA-256, first 16 hex characters) of the combined prompt. It is
  deterministic, so reopening the dialog later gives the same value while nothing changed.
- *Change from the approval message (my call):* the fingerprint travels with the screen (returned by
  the GET, sent back with the POST), not inside the prompt text. An assistant cannot be trusted to
  echo it back, and the person never has to see it.

### Paste

- The existing `POST /api/jobs/{slug}/tailored` takes `{ "method": "manual", "answer": "...",
  "fingerprint": "..." }`. `answer` is required for manual, at most `RewriteAnswer.MaxBytes` UTF-8
  bytes; `fingerprint` is required, exactly 16 lowercase hex characters. Both are refused for `rules`
  and `llm`. The request size limit grows to fit an answer of the maximum size after JSON escaping.
- At paste time the API rebuilds the prompt and compares fingerprints. A mismatch answers `409` with
  its own title ("The job or the résumé changed since the prompt was copied."); the screen asks for a
  fresh copy.
- The API also reads the answer at paste time (envelope extraction + strict parse) and answers `422`
  when there is no answer in the shape asked for, so a wrong paste is told at once instead of
  becoming a failed row.
- The daily generation limit counts manual requests. The token budget does not apply, and no model
  needs to be configured.
- The one-pending-per-job guard applies as it does today.

### Worker

- New `TailoringMethod.Manual = 3`. The row stores the pasted answer and the fingerprint (two
  nullable columns, one migration).
- The dispatcher, for a manual row: rules selection → ids → rebuild the prompt → compare the
  fingerprint (a mismatch fails the row with a new `TailoringFailure.SelectionChanged = 7`: the job
  was synced between paste and generation) → envelope extraction + strict parse → the same
  `BulletRewriteCheck` → render. An invalid answer fails as `ModelOutputInvalid`.
- The answer is cleared from the row when the row ends, whatever the outcome; the reworded lines
  live on in the stored document, as with the model mode.
- No model name and no token counts are recorded for a manual row.

### Envelope extraction (manual answers only)

`RewriteAnswer.Extract(string)`: if the text holds a fenced code block (```` ``` ```` optionally
followed by `json`), take the first block's body; otherwise take the span from the first `{` to the
last `}`. The result goes to the existing strict `Parse`. The model path keeps calling `Parse`
directly.

### Screen

- On the job page, a "Gerar com meu assistente" button beside the others, always visible.
- It opens a panel with: the prompt in a read-only text area and a **Copiar** button; one line of
  guidance ("Cole no seu assistente — Claude, ChatGPT ou outro — e cole a resposta abaixo."); a text
  area for the answer; **Gerar PDF**.
- The finished item reads "com seu assistente" and "N de M linhas reescritas".
- Messages for the new outcomes: the selection changed (copy again), the answer was not in the
  expected shape, and the `SelectionChanged` failure.

### Security

- The answer is untrusted input: size-limited, strictly parsed, checked line by line, never rendered
  as HTML, never logged.
- The prompt holds the person's own résumé lines and is served only to its owner (the base résumé
  and the tailored rows are already scoped by `UserId`); a test proves user B cannot fetch user A's
  prompt contents and cannot complete a generation against A's résumé.
- The answer and fingerprint go through the antiforgery-protected POST like every other change.

### Docs

New ADR 0027; `docs/PLAN.md`, `docs/ARCHITECTURE.md`, and both READMEs updated together.

## Left to the builder

Names of internal types and helpers, the exact copy of the error titles beyond those given here, the
layout details of the panel within the existing component's style, and test organisation.
