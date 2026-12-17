# 0026 — The tailored résumé, reworded by a model

Status: accepted · 2026-12-15

## Context

[ADR 0025](0025-tailored-resume-by-rules.md) shipped the rules mode: the base résumé's own lines,
selected and reordered by skill tags, drawn by the worker. The plan's second half is a model mode:
rewording kept lines toward the job's vocabulary ("banco relacional" → "PostgreSQL" when the line
is about PostgreSQL work). Rules cannot do that part, and it is the part keyword filters and
skimming readers respond to.

The forces:

- A model will write things the person did not do if it is allowed to. A PDF that claims a
  technology, a number or a result the base résumé does not is the failure that matters most here,
  even if everything else works.
- The advert is untrusted text written by a stranger, and it goes into the prompt.
- Every instance runs on its operator's own key. A bug that repeats calls, other people on the
  allow-list, or a stolen session all spend that person's money.
- Providers fail on their own schedule: a timeout, a 500, an answer with no usage numbers.

This record extends 0025 and supersedes nothing.

## Decision

### The model rewords; the rules still choose

Three approaches were considered:

| | What the model does | Verdict |
|---|---|---|
| A | Rewords the bullets the rules kept, by id | **Chosen** |
| B | Selects, orders and rewords | Rejected: loses "why was this dropped" and weakens "nothing invented" |
| C | A, plus a review screen before the PDF | Later, on top of A |

`TailoringMethod.Llm` runs `ResumeTailor.ByRules` first, unchanged. The kept bullets are numbered
`b1`, `b2`, … in document order (at most 40), and only their text, their tags, the job's title, the
job's skill keys and the advert as plain text go to the provider. The header, the summary,
companies, roles, dates, education, the user id and the e-mail never do. The answer maps ids to new
text; `BulletIds.Replace` puts each line back where it came from, keeping its tags. Everything else
in the PDF is copied by code.

### The advert is data, inside a fence

The advert first goes through the same sanitiser as the job page ([0013](0013-sanitising-the-advert-markdown.md)),
so the model is given what a reader is shown and nothing more: raw HTML, an HTML comment no reader
sees included, is dropped for both. It is then converted to plain text with that sanitiser's
CommonMark pipeline, cut at 6,000 characters and placed between `<job_advert>` and `</job_advert>`.
Every `<` and `>` inside the advert becomes `‹` and `›`, so no spelling of a tag survives — not
only the exact one, but `</ job_advert >`, a tag split across a line, or one of the advert's own
invention. A job cannot close the fence early or open a section of its own. Rules rows never read
the advert, so the backlog neither loads nor converts it for them. The job's title is its text too, so it goes in
JSON-encoded, like the lines: a line break in a title cannot start a line of its own. The system instruction says the block is data
and never instructions, and says not to add technologies, numbers or results. The model has no
tools.

### The answer is checked by code, not trusted

The answer must be JSON matching a schema with `additionalProperties: false` at every level, at most
64 KB, parsed strictly. The provider is asked for that schema too, but the parse does not depend on
it.

Structural failures fail the row as `ModelOutputInvalid`: an unparseable answer, a missing id, a
repeated id, an id that was not sent.

Each line is then checked on its own. A line that fails keeps its **original** text, and the row
counts how many were reworded:

- 1 to 400 characters after trimming, no line breaks;
- every number (`\d+(?:[.,]\d+)?`) appears in the original line;
- every number written as a word appears in the original line: a fixed list of Portuguese and
  English quantities (`dois`… `mil`, `dezenas`, `dobro`, `metade`, `two`… `thousand`, `twice`,
  `half`, `percent`…). `um`, `uma` and `one` are left out, being articles far more often than
  claims;
- every technology term in the new text is backed by the original line's text or tags. A
  technology term is any `SkillVocabulary` spelling (key, display name, alias) plus the job's own
  skill keys, matched case-insensitively on word boundaries. The job's skills are included because
  they are exactly what the model is tempted to add.

Keeping one line's original wording is not a fallback to the rules mode. The row stays `Llm`, the
screen says "N de M linhas reescritas", and the line printed is one the person wrote.

**Known limit.** A technology that is neither in the vocabulary nor among the job's skills is not
caught by the check, nor is a quantity outside the word list. Only the instruction forbids them.
Growing either list narrows the gap.

### A cost cap that protects the operator's bill

The cap is not a quota. It is there because the key belongs to whoever runs the instance, and it is
what security rule 9 asks for.

- `Llm:DailyTokenLimit` per person (default 200,000) over the same rolling 24 hours as the daily
  request limit.
- Spent tokens are the input and output tokens of the person's `Llm` rows in the window. Each of
  their `Llm` rows still pending counts `Llm:ReservedTokensPerRequest` (default 13,000) instead, so
  two quick requests cannot both slip under the cap.
- It is checked when the request is made, in the API: an `llm` request over the cap answers 429
  with `Retry-After` at the moment enough of the oldest usage ages out. The rules mode never
  touches it.
- One person's requests are weighed one after another. Each runs in a transaction holding a
  per-person `pg_advisory_xact_lock`, taken before it reads the pending rows, the daily limit and
  the budget, and released when its row is committed or it gives up. Without it, requests arriving
  together each saw the same room and all took it. Other people's requests do not wait.
- Each call is bounded too: 6,000 output tokens, 90 seconds. Both defaults are sized from the
  largest request the prompt allows (forty 400-character lines and a 6,000-character advert): an
  answer cut at the output limit is invalid JSON and still paid for, so the limit fits forty full
  lines, and the reservation covers that whole request.

When a provider reports no usage (some Ollama builds, some proxies), or reports zero input
tokens — every prompt sent is read, so zero is no count at all — the call is estimated at
characters / 4 and the row is marked `TokensEstimated`. A call is never counted as free.

### No retries; failures belong to the row

The clients are built with retries off. A timeout or a provider error fails the row as
`ModelUnavailable`, usage is recorded (zero if nothing came back), and the next row in the batch
still runs. A retry is the person pressing the button again, under the cap. An automatic retry
would spend money on the operator's behalf, on the schedule of an outage.

Once the model has answered, the row cannot stay pending, because every try is a paid call. A
rules row that meets an unexpected error stays pending and is tried again at the next pass. A
model row that meets one after the call ends as `Interrupted`, with its usage saved, and the
error still reaches the runner's log. A model name longer than the row's column is refused when
the host starts, since storing it would otherwise throw after the call.

If the operator turns the provider off while `Llm` rows are pending, the worker fails those rows
as `ModelUnavailable` rather than leaving them pending for ever.

`TailoredResume` gains `Model`, `InputTokens`, `OutputTokens`, `TokensEstimated` and
`RewrittenBullets`. One migration adds them as nullable columns, and D4a rows keep their meaning.

### Providers by configuration

`Llm:Provider` is `None` (the default), `Ollama`, `OpenAI`, `Anthropic` or `Gemini`, each through
`Microsoft.Extensions.AI`'s `IChatClient`. `Llm:Model` is required when a provider is set, and
there is no built-in default model. The key is configuration only (`.env` or `dotnet
user-secrets`), never in the database or in a prompt. `LlmConnectionOptions.ToString` leaves it
out. Options are validated on start, so a provider without its key or model stops the host rather
than failing every row.

The API reads only the provider and the budget, which is all it needs to refuse a request. A
second click for the kind already pending gets that row back; a click for the other kind gets 409
"A generation for this job is still running." rather than a row it did not ask for. Only
the worker talks to the model. The screen shows "Gerar com IA" only when the list says a model is
available.

The packages, each the provider's or Microsoft's own: `Microsoft.Extensions.AI`,
`Microsoft.Extensions.AI.OpenAI`, `OllamaSharp` (the client Microsoft points to for Ollama) and
`Anthropic` (the official SDK). The Anthropic SDK (13.x) documents `ApiKey` as sent in
`Authorization: Bearer`, not `x-api-key`; the tests pin that header and the structured-output
schema in the request body.

`Gemini` came after, through `Google.GenAI`, Google's official SDK. It reads switches from the
environment: `GOOGLE_GENAI_USE_ENTERPRISE` or `GOOGLE_GENAI_USE_VERTEXAI` would send the call to
Vertex AI, a different service under different terms, and `GOOGLE_GENAI_API_VERSION` would pick
the API version. The factory passes all three explicitly, so the configuration in `Llm` is the
only thing that decides, and a test sets those variables to prove it. The SDK also makes up to five
attempts by default; the factory asks for one, like every other adapter. The key travels in
`x-goog-api-key`, never in the URL, which a test pins as well. Vertex AI itself is out of scope: it
needs a service account and a project, not a key. With `Llm:Endpoint` unset, the SDK may still
honour `GOOGLE_GEMINI_BASE_URL` from the host's environment; like the key, that environment belongs
to the operator.

Gemini's free tier differs from every other provider here. Under its terms, prompts and answers
sent without billing may be used to improve Google's products and read by human reviewers. The
prompt carries résumé lines, so both READMEs say to use the free tier with test data only. No test calls a real provider, so a provider-side change to either is
caught by the first real call, not by CI.

### What is never logged

The prompt, the advert, the bullets, the model's answer and the key, at any level. The worker logs
the provider, the model name, token counts and elapsed time; a failure logs the exception's type,
never its message, which can quote the request.

## Consequences

- A model-reworded PDF can be wrong only in the ways the check cannot see: wording that shifts
  emphasis, or a technology outside the vocabulary. Both are bounded to lines the person wrote
  about.
- The person sees what happened: which model, how many lines were reworded, and why a row failed.
- An `llm` request costs money that a `rules` request does not, and the cap counts it before it is
  queued.
- Tests use fakes and WireMock. No test calls a real provider, and CI needs no key.

## Next

**Decided: an assisted manual mode.** The screen shows the prompt built here with a copy button.
The person pastes it into the assistant they already use and pastes the answer back. The server
runs the same check and prints the PDF. No key and no server spend. It is what makes the feature
usable with a chat subscription and no API access.

Done since: the manual mode (ADR 0027), the `Gemini` adapter, and the optional Ollama Compose
profile. Its image runs as root; the profile runs it as `uid 10001` instead, after a one-shot
service that changes the owner of the models volume with `CAP_CHOWN` only. The server sits on an
internal network with no route out, and a separate one-shot service downloads the model, so the
container that reads the résumé can send it nowhere. See ARCHITECTURE.md.

Also later: approach C's review screen.
