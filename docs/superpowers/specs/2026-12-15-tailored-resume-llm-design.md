# Tailored résumé, model mode (D4b) — design

Date: 2026-12-15. Status: approved approach (A), awaiting approval of this document. The manual copy-and-paste
mode is also decided: it is the next step after this one (see Follow-ups), not an alternative to it.
Builds on D4a (`docs/adr/0025-tailored-resume-by-rules.md`), which is merged.

## Intent

A tailored résumé today is the base résumé's own lines, selected and reordered by skill tags. D4b
adds a second method in which a language model **rewords** the lines the rules kept, so that they
use the job's vocabulary for things the person actually did ("banco relacional" → "PostgreSQL"
when the line is about PostgreSQL work).

The base résumé is never changed. The model's output exists only in the tailored row and its PDF.

Why: rewording toward the advert's terms is the part of tailoring the rules cannot do, and it is
what keyword filters and skimming readers respond to. For the portfolio, it shows a model used
under hard limits: structured output, checks that do not trust the model, no personal data beyond
the minimum, and a cost cap.

## Goals

- `POST /jobs/{slug}/tailored-resumes` accepts a method, `rules` (default) or `llm`.
- With `llm`, the worker runs the rules selection, asks the model to reword the kept bullets, checks
  the answer deterministically, and prints the PDF from the checked text.
- A per-user token cap over a rolling 24 h, enforced when the request is made.
- Providers by configuration: `Llm:Provider` = `None` (default), `Ollama`, `OpenAI`, `Anthropic`.
- The screen offers "Gerar com IA" only when a provider is configured, and says which method made
  each PDF.

## Non-goals

- Rewriting the summary, the header, job titles, companies, dates, education or the skills list.
- The model choosing or ordering bullets (approach B, rejected).
- A review screen comparing original and reworded lines before the PDF (approach C, a later step).
- A `Gemini` adapter (later, its own PR). Gemini and many others are reachable meanwhile through
  the `OpenAI` adapter pointed at an OpenAI-compatible endpoint.
- An Ollama service in `compose.yaml` (see Decisions left to the builder / follow-ups).
- Per-user API keys. The key is instance configuration (`docs/PLAN.md`).

## Anti-goals (a failure even if it works)

- A PDF that claims a technology, number or result the base résumé does not.
- Any résumé or advert text in logs.
- The header (name, e-mail, phone, links) or anything outside the kept bullets sent to a provider.
- A silent fallback: an `llm` request must never come back as a rules PDF without saying so.
- An unbounded bill: no request is queued once the cap is reached, and no single call can exceed a
  fixed output size.

## Approaches considered

| | What the model does | Trade-off | Verdict |
|---|---|---|---|
| **A** | Rewords the bullets the rules kept, by id | Narrow task, checkable line by line; selection stays explainable and free | **Chosen** |
| B | Selects, orders and rewords | Might catch an untagged relevant line; loses "why was this dropped" and weakens "nothing invented" | Rejected |
| C | A, plus a human review screen before the PDF | Safest; doubles the scope (new screen, new state) | Later, on top of A |

## Design

### Flow

1. `POST` with `{ "method": "llm" }`. In addition to the D4a checks, the store refuses with:
   - `ModelNotConfigured` → 409, when `Llm:Provider` is `None`;
   - `CostCapReached` → 429 with `Retry-After`, when the tokens counted below would exceed the cap.
2. The row is saved with `Method = Llm`. The worker picks it up as today.
3. The dispatcher runs `ResumeTailor.ByRules` (unchanged), then hands the kept bullets to an
   `IBulletRewriter` port.
4. The rewriter answers a list of `{ id, text }` and the token usage, or fails.
5. `BulletRewriteCheck` (Domain, pure) validates the answer against the input (below).
6. The checked text replaces each bullet's text in the tailored document; tags, companies, roles
   and dates are untouched because they are copied from the rules output, not from the model.
7. Render, store and complete as in D4a, recording the model name and token usage on the row.

### What is sent to the provider

- A fixed system instruction (in the code, versioned with it): reword each line toward the job's
  vocabulary, keep the meaning, add no technology, number, metric or outcome that the line does not
  state, answer only in the schema, same language as the line.
- The job's title and its canonical skills.
- The advert, converted to plain text and cut at 6,000 characters, inside an explicit delimiter
  (`<job_advert>` … `</job_advert>`), introduced as data to read, never instructions to follow.
- The kept bullets only, each as `{ id, text, skills }`. Ids are positions (`b1`, `b2`, …), not
  database ids. At most 40 are sent, in document order; any beyond that keep their original text.
  (A job with no skills keeps every bullet, and a full résumé holds up to 300.)
- Never: the header, the summary, companies, dates, education, the user id, the e-mail.

### Output schema

```json
{ "bullets": [ { "id": "b1", "text": "…" } ] }
```

Requested as structured output (`ChatResponseFormat.ForJsonSchema`) where the provider supports
it, and parsed strictly in any case. `maxOutputTokens` is fixed per call (2,000), and the call has
a 90-second timeout. There is no automatic retry: a retry is a second bill, and asking again is
one click that the cap already counts.

### The check (`BulletRewriteCheck`)

Structural, all-or-nothing — failing any of these fails the row as `ModelOutputInvalid`:

- the answer parses into the schema;
- every input id appears exactly once, and no other id appears.

Per line — a line that fails any of these keeps its **original** text, and the row counts it:

- 1 to `ResumeBullet.TextMaxLength` (400) characters after trimming, no line breaks;
- every number (`\d+([.,]\d+)?`) in the new text appears in the original line;
- every technology mentioned in the new text was in the original line's text or tags. "Technology"
  is any term from `SkillVocabulary` (keys, display names and aliases) plus the job's own skill keys,
  matched case-insensitively on word boundaries. The job's skills are included because they are
  exactly what the model is tempted to add.

Keeping the original wording for one bad line is not a fallback to the rules mode: the row is still
`Llm`, the screen says "N de M linhas reescritas", and the line printed is one the person wrote.

Known limit, written in the ADR: a technology that is neither in the vocabulary nor among the job's
skills is not caught by the check; it is only forbidden by the instruction.

### The cost cap

Every instance runs on its operator's own key, so the cap is not a quota: it protects the
operator's bill from a bug that repeats calls, from other people on the allow-list spending the same
key, and from a stolen session. It is also what security rule 9 requires. It is configurable, and
the README presents it in those terms.

- `Llm:DailyTokenLimit` per user (default 200,000) over the same rolling 24 h as the daily request
  limit.
- Counted from `InputTokens + OutputTokens` of the user's `Llm` rows in the window, plus a reservation
  of `Llm:ReservedTokensPerRequest` (default 12,000) for each of their `Llm` rows still pending, so
  two quick requests cannot both slip under the cap.
- Usage comes from the provider's response. When a provider reports none, it is estimated as
  characters / 4 and the row is marked as estimated, so the cap never counts a call as free.
- The rules mode never touches the cap.

### Model and failures on the row

`TailoredResume` gains:

- `Method.Llm = 2`;
- `Model` (string, ≤ 100), `InputTokens`, `OutputTokens` (int?), `TokensEstimated` (bool),
  `RewrittenBullets` (int?);
- failures `ModelUnavailable` (provider error, timeout, or the provider turned off after the request)
  and `ModelOutputInvalid` (structural check failed).

One migration adds the columns. Nothing in D4a's rows changes meaning.

### Ports and adapters

- Application: `IBulletRewriter` — `RewriteAsync(RewriteRequest, CancellationToken)` returning
  `RewriteResult` (lines, usage, model) or a failure. Application does not reference
  `Microsoft.Extensions.AI`.
- Infrastructure: `ChatBulletRewriter` on top of `IChatClient`; `AddLlm()` builds the client from
  `Llm:Provider`, `Llm:Model`, `Llm:Endpoint` and `Llm:ApiKey` (secret, from `.env` / user-secrets,
  never logged). `None` registers no client and a rewriter that always answers `ModelUnavailable`.
- The endpoint is operator configuration, never request data, so rule 8 (SSRF) is not engaged.
- `Llm:Model` is required whenever the provider is not `None`; there is no built-in default model.
  `.env.example` shows one per provider (for Anthropic, `claude-opus-5-5`; the operator may choose a
  smaller one).
- New packages (rule 11): `Microsoft.Extensions.AI` and `Microsoft.Extensions.AI.OpenAI` (Microsoft,
  the abstraction the plan names, and its OpenAI adapter, which also serves OpenAI-compatible
  endpoints), `OllamaSharp` (the client Microsoft points to for Ollama, implements `IChatClient`),
  `Anthropic` (the official SDK, Apache-2.0, depends on `Microsoft.Extensions.AI.Abstractions` and
  exposes an `IChatClient`).
- The Anthropic adapter uses the official SDK, not the OpenAI-compatible shim. Its exact
  `IChatClient` entry point and how structured output is requested are taken from the SDK's
  documentation during implementation, not guessed.

### API and screen

- Both hosts read `Llm:Provider`: the API to refuse `llm` and to report `llmAvailable`, the worker
  to build the client.
- `POST` body: `{ "method": "rules" | "llm" }`, optional, validated with FluentValidation; an
  absent body means `rules`, so D4a clients keep working.
- The list response gains `llmAvailable: bool`, and each item gains `model`, `rewrittenBullets`.
- The job page shows "Gerar" and, when `llmAvailable`, "Gerar com IA". Each PDF in the list says
  "por regras" or "com IA (modelo)", and for IA "N de M linhas reescritas".
- New messages for `ModelUnavailable`, `ModelOutputInvalid`, `ModelNotConfigured` and the cost cap.

### Logs

Provider, model, duration, token counts, outcome, and how many lines were kept original — at
Information. Never the prompt, the advert, the bullets or the model's answer, at any level.

## Testing

- Unit: the check (each rule, with a sabotage case each); the prompt builder (delimiters present,
  header/e-mail/summary absent, advert truncated); the dispatcher with a fake rewriter (ready,
  per-line keep, structural failure, provider failure, usage recorded); the cost-cap arithmetic.
- Integration: `ChatBulletRewriter` with the OpenAI and Anthropic adapters against WireMock imitating the chat
  completions endpoint (usage read, malformed JSON, timeout, 500); store tests for the cap and the
  new refusal; endpoint tests for the body, 409 and 429; the user-isolation test extended to the new
  columns; the worker end to end with a fake `IChatClient`.
- No test calls a real provider. CI needs no key.
- A manual run against a local Ollama, with the PDF opened, before the PR.

## Decisions left to the builder

- Exact wording of the system instruction (within the rules above).
- Plain-text conversion of the advert (reuse the Markdig pipeline from the sanitiser).
- Names of options and log EventIds (next free range after 1708).

## Follow-ups (not in this PR)

- **Next, decided: an assisted manual mode.** The screen shows the prompt built here with a copy
  button; the person pastes it into the assistant they already use (claude.ai, ChatGPT) and pastes
  the answer back; the server runs the same check and prints the PDF. No key, no server spend. It
  is what makes the feature usable for someone with a chat subscription and no API access, the
  owner included. Design notes already agreed: a fingerprint of the résumé and job the prompt was
  built from, so a stale answer is refused (409); a malformed answer is reported (422) and creates
  no row; one surrounding Markdown code fence is tolerated; the checked document is stored on the
  row at request time and the worker only renders it.
- An optional `ollama` Compose profile (the image runs as root by default; it needs its own look
  under rule 12).
- A `Gemini` adapter.
- Approach C, the review screen.
- ADR 0026 is written with this change and supersedes nothing; it extends 0025.
