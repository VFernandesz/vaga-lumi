# Tailored résumé, assisted mode (D4b) — design

Date: 2026-12-15. Status: approach chosen (manual copy-and-paste), awaiting approval of this document.
Builds on D4a (`docs/adr/0025-tailored-resume-by-rules.md`), which is merged.

## Intent

A tailored résumé today is the base résumé's own lines, selected and reordered by skill tags. D4b
lets a language model **reword** the lines the rules kept, so that they use the job's vocabulary
for things the person actually did, without inventing anything.

The model is the one the person already pays for, used where they already use it. The
application builds a prompt, the person pastes it into their assistant (claude.ai, ChatGPT,
anything), and pastes the answer back. The server never calls a model, holds no API key and
spends nothing.

The base résumé is never changed. The reworded text exists only in the tailored row and its PDF.

Why this shape: the owner uses Claude through a Pro subscription, which has no API access, and
will not pay for an API. A mode that needs a key would be unused by the person the project is for.
For the portfolio, the interesting part survives intact: a model's output is treated as untrusted
input, checked deterministically line by line, and only then printed.

## Goals

- From the job page, "Gerar com IA (manual)": the screen shows a ready prompt with a copy button,
  then a box to paste the answer, then the PDF arrives as for the rules mode.
- The answer is checked on the server, synchronously, before anything is queued; a structural
  problem is reported on the screen and costs nothing against the daily limit.
- Each PDF in the list says how it was made: "por regras" or "com IA (manual)", and for the latter
  "N de M linhas reescritas".

## Non-goals

- The server calling any model (`IChatClient`, provider adapters, API keys). A later, optional step;
  the prompt builder and the check from this change are what it would reuse.
- Rewriting the summary, header, job titles, companies, dates, education or the skills list.
- The model choosing or ordering bullets.
- A review screen comparing original and reworded lines (possible later step).

## Anti-goals (a failure even if it works)

- A PDF that claims a technology, number or result the base résumé does not.
- A PDF built from a prompt that no longer matches the résumé or the job (stale answer).
- An answer that silently becomes a rules PDF.
- Any résumé, advert or pasted answer text in logs.

## Approaches considered

| | How the answer reaches the server | Trade-off | Verdict |
|---|---|---|---|
| Server calls a provider API | Automatic | Needs a paid key the owner does not have | Later, optional |
| **Manual, stateless** | Person pastes it; the request carries a fingerprint of what the prompt was built from | No new state; a stale answer is detected by the fingerprint | **Chosen** |
| Manual, stateful | A row is created when the prompt is shown, waiting for the answer | Needs a new status, expiry and clean-up of abandoned prompts | Rejected |
| Ollama on the person's machine | Automatic, free | Needs hardware the owner may not have; slow on CPU | Later, optional |

## Design

### Flow

1. `GET /jobs/{slug}/tailoring-prompt` (signed in, read-only) returns:
   - `prompt`: the full text to paste;
   - `fingerprint`: a digest of what it was built from (below);
   - `bullets`: how many lines the prompt asks to reword.
   It answers 404 for an unknown job and 409 when there is no base résumé, as the `POST` does.
2. The screen shows the prompt read-only with "Copiar" and a link to claude.ai, then a text box.
3. `POST /jobs/{slug}/tailored-resumes` with
   `{ "method": "assisted", "fingerprint": "…", "answer": "…" }`. The server:
   1. recomputes the rules selection for the current base version and job skills, and the
      fingerprint; a mismatch → **409** "A vaga ou o currículo mudou desde que o prompt foi gerado.
      Gere o prompt de novo.";
   2. runs the D4a checks (job, pending duplicate, daily limit, base résumé);
   3. parses and checks the answer (below); a structural failure → **422** with the reason, and no
      row is created;
   4. builds the tailored document (rules output with the checked texts in place) and saves the
      row `Pending`, `Method = Assisted`, with that document already on it;
   5. answers 202, like the rules mode.
4. The worker renders and stores the PDF. For `Assisted` rows it prints the document stored on the
   row rather than recomputing it, because that document is the one the answer was checked against.
5. `POST` without a body, or with `{ "method": "rules" }`, behaves exactly as in D4a.

### The fingerprint

SHA-256, hex, of a canonical serialisation of: the base version number, the job's skill keys in
order, and the ids and texts of the bullets in the prompt. It is not a secret and not a signature:
it only answers "is this answer about the résumé and job as they are now". The base version alone
is not enough, because a catalogue sync can change the job's skills, and with them the selection.

### The prompt

Built by `TailoringPrompt` (Application, pure), in Portuguese, versioned with the code:

- the task: reword each line toward the job's vocabulary, keep its meaning, keep the language of
  the line, add no technology, number, metric or outcome that the line does not state;
- the answer format: only a JSON object `{ "bullets": [ { "id": "b1", "text": "…" } ] }`, inside
  one code block, one entry per line, the same ids;
- the job's title and its skills;
- the advert, converted to plain text and cut at 6,000 characters, inside
  `<anuncio>` … `</anuncio>`, introduced as data to read and never instructions to follow;
- the kept bullets, each as `id`, text and skills. Ids are positions (`b1`, `b2`, …). At most 40;
  any beyond that keep their original text (a job with no skills keeps every bullet).
- Never: the header (name, e-mail, phone, links), the summary, companies, dates, education.

### The check (`BulletRewriteCheck`, Domain, pure)

Parsing is tolerant of how chat assistants answer: one surrounding Markdown code fence
(```` ``` ```` or ```` ```json ````) and surrounding whitespace are removed; nothing else is guessed.
The answer is limited to 64 KB before parsing.

Structural, all-or-nothing → 422, no row:

- the answer parses as JSON into the schema, with no other properties;
- every prompt id appears exactly once, and no other id appears.

Per line → a line that fails keeps its **original** text, and the row counts it:

- 1 to `ResumeBullet.TextMaxLength` (400) characters after trimming, no line breaks;
- every number (`\d+([.,]\d+)?`) in the new text appears in the original line;
- every technology named in the new text was in the original line's text or tags. "Technology" is
  any term from `SkillVocabulary` (keys, display names, aliases) plus the job's own skill keys,
  matched case-insensitively on word boundaries. The job's skills are included because they are
  exactly what a model is tempted to add.

Known limit, written in the ADR: a technology that is neither in the vocabulary nor among the job's
skills is not caught; it is only forbidden by the prompt.

### Model and storage

`TailoredResume` gains `Method.Assisted = 2`, `RewrittenBullets` (int?), and a factory
`RequestAssisted(…, TailoredDocument)` that stores the document at request time. One migration adds
the column. Rules rows are unchanged.

No new failure kinds: an assisted row can still fail as `RenderFailed` or `StorageFailed`.
`BaseResumeMissing` cannot happen to it, because the document is already on the row.

### API and screen

- `POST` body validated with FluentValidation: `method` in `rules | assisted`; for `assisted`,
  `fingerprint` (64 hex) and `answer` (1 byte to 64 KB) are required.
- The `POST` keeps antiforgery and the burst limit; the `GET` prompt is read-only and needs neither.
- Responses gain `method` values `"rules" | "assisted"` and `rewrittenBullets`.
- The job page: "Gerar" (rules) and "Gerar com IA (manual)", which opens the three steps inline.
  The pasted answer is never stored in the browser (no `localStorage`).

### Cost and limits

The server spends nothing, so there is no cost cap to enforce in this mode. The daily request
limit and the burst limit apply as in D4a. `docs/PLAN.md` and the ADR record that the cost cap of
security rule 9 applies to the server-calling mode, when it exists.

### Logs

Outcome, counts (lines sent, rewritten, kept original), and which check rejected — never the
prompt, the advert, the bullets or the answer.

## Testing

- Unit: each check rule with a case that must pass and one that must fail; fence stripping;
  the prompt (delimiters present; header, e-mail, summary, companies absent; advert cut; 40-line
  cap); the fingerprint (changes with the version, the job's skills, a bullet's text; stable
  otherwise); the domain factory.
- Integration: `GET` prompt (200, 404, 409, isolation between users); `POST` assisted (202 and a
  Ready PDF through the worker, 409 stale fingerprint, 422 malformed answer with no row created,
  validation 400s, antiforgery); a rules `POST` unchanged.
- Web: the three-step panel, copy, paste, error messages for 409/422/429.
- A manual run with a real answer from claude.ai, PDF opened, before the PR.

## Decisions left to the builder

- Exact wording of the prompt (within the rules above).
- Plain-text conversion of the advert (reuse the Markdig pipeline from the sanitiser).
- Log EventIds (next free range after 1708).

## Follow-ups (not in this PR)

- A server-calling mode (`IChatClient`, Ollama/OpenAI/Anthropic), reusing the prompt and the check,
  with the cost cap.
- A review screen before the PDF.
