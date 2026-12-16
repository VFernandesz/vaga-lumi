# Tailored résumé by the person's own assistant (manual mode) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A third way to generate a tailored résumé: the screen hands out the prompt, the person pastes it into any chat assistant, pastes the answer back, and the server checks it like a model's answer before printing the PDF.

**Architecture:** The prompt is built on demand (rules selection → ids → `TailoringPrompt`) and identified by a 16-hex fingerprint of its text. Pasting creates a `Manual` row carrying the answer and the fingerprint; the worker rebuilds the prompt, compares the fingerprint, extracts the JSON from its chat envelope, and runs the existing strict parse and `BulletRewriteCheck`. No state exists for a copy that is never pasted.

**Tech Stack:** .NET 10, EF Core (Npgsql), FluentValidation, xUnit v3, Testcontainers; Next.js + Vitest.

**Spec:** `docs/superpowers/specs/2026-12-16-tailored-resume-manual-design.md`

## Global Constraints

- Routes live under the existing group `/jobs/{slug}/tailored-resumes` (the spec's `/tailored` is shorthand): the prompt is `GET /jobs/{slug}/tailored-resumes/prompt`; the paste is the existing `POST /jobs/{slug}/tailored-resumes`.
- Request body for the paste: `{ "method": "manual", "answer": "...", "fingerprint": "..." }`.
- Fingerprint: SHA-256 of the UTF-8 prompt text, first 16 characters of the lowercase hex. Format check: `^[0-9a-f]{16}$`.
- Prompt text pasted by the person: `System + "\n\n" + User` of `TailoringPrompt.Build`.
- Answer: required for manual, non-empty, at most `RewriteAnswer.MaxBytes` (65,536) UTF-8 bytes. `answer` and `fingerprint` are refused for `rules`, `llm` and a missing method.
- New enum values: `TailoringMethod.Manual = 3`, `TailoringFailure.SelectionChanged = 7`.
- Problem titles (exact, the screen matches on them): `409` "The job or the résumé changed since the prompt was copied."; `422` "The answer is not in the shape asked for."
- Daily generation limit applies to manual; the token budget and `LlmPolicy.Enabled` do not.
- The answer is never logged and never rendered as HTML; it is cleared from the row when the row ends.
- Screen copy (pt-BR): button "Gerar com meu assistente"; guidance "Cole no seu assistente — Claude, ChatGPT ou outro — e cole a resposta abaixo."; buttons "Copiar" and "Gerar PDF"; finished row "com seu assistente".
- No new dependencies. Commits: Conventional Commits ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Run `dotnet format` after generating the migration.

## Review Focus

1. A Claude-style answer: one sentence, then ```` ```json ```` fence (any case, CRLF line ends), then a closing sentence that itself contains `{` or `}` — the fence must win over the brace span. Test in Task 2.
2. The job is re-synced (skills or advert change) or a new résumé version is saved between copy and paste — 409, no row created. Tests in Task 4.
3. The job is re-synced between paste and the worker's pass — the row fails as `SelectionChanged`, never prints lines against the new selection. Test in Task 3.
4. An answer of exactly 65,536 bytes made mostly of `"` characters (doubled by JSON escaping) still fits the POST body limit and reaches validation. Test in Task 5.
5. Opening the prompt and never pasting leaves no row and spends nothing of the daily limit. Test in Task 4.

---

### Task 1: The manual row in the domain and the database

**Files:**
- Modify: `src/Vaga.Lumi.Domain/Tailoring/TailoredResume.cs`
- Modify: `src/Vaga.Lumi.Infrastructure/Persistence/Configurations/TailoredResumeConfiguration.cs`
- Create: migration `AddManualAnswerToTailoredResumes` in `src/Vaga.Lumi.Infrastructure/Persistence/Migrations`
- Test: `tests/Vaga.Lumi.UnitTests/Tailoring/TailoredResumeTests.cs`

**Interfaces:**
- Produces: `TailoringMethod.Manual = 3`; `TailoringFailure.SelectionChanged = 7`;
  `TailoredResume.RequestManual(Guid userId, Guid jobId, int baseVersion, string answer, string fingerprint, DateTimeOffset at) : TailoredResume`;
  properties `string? ManualAnswer`, `string? ManualFingerprint`; constants `ManualAnswerMaxLength = 65_536` (characters; bytes are checked upstream) and `FingerprintLength = 16`.

- [ ] **Step 1: Write the failing tests**
  - `RequestManual_Keeps_TheAnswer_AndFingerprint` — method `Manual`, status `Pending`, both values stored.
  - `Request_Refuses_TheManualMethod` — `Request(..., TailoringMethod.Manual, ...)` throws `ArgumentOutOfRangeException` (a manual row without an answer cannot exist).
  - `RequestManual_Refuses_AnEmptyAnswer`, `RequestManual_Refuses_AnAnswerLongerThanTheColumn` (65,537 chars), `RequestManual_Refuses_AFingerprintOfTheWrongShape` (`"ABCDEF0123456789"`, 15 chars, `"g"`-containing) — `ArgumentException`.
  - `Complete_Clears_TheManualAnswer` and `Fail_Clears_TheManualAnswer` — `ManualAnswer` null afterwards, `ManualFingerprint` kept.
  - `RecordModelUse_Refuses_AManualRow` — `InvalidOperationException`.
- [ ] **Step 2: Run and see them fail**
  Run: `dotnet test tests/Vaga.Lumi.UnitTests -- --filter-class Vaga.Lumi.UnitTests.Tailoring.TailoredResumeTests`
  Expected: compile errors for `RequestManual`/`Manual`.
- [ ] **Step 3: Implement.** Add the enum values, the factory, the two properties; `Complete` and `Fail` set `ManualAnswer = null`. Configuration: `ManualAnswer` `HasMaxLength(ManualAnswerMaxLength)`, `ManualFingerprint` `HasMaxLength(FingerprintLength)`, both optional. Generate the migration, then `dotnet format`.
- [ ] **Step 4: Run** the class again — Expected: PASS. Then `dotnet build` — Expected: 0 warnings.
- [ ] **Step 5: Commit** `feat: let a tailored resume carry an answer pasted by its owner`

### Task 2: Reading a chat answer and building the paste-ready prompt

**Files:**
- Modify: `src/Vaga.Lumi.Application/Tailoring/RewriteAnswer.cs`
- Create: `src/Vaga.Lumi.Application/Tailoring/ManualPrompt.cs`
- Test: `tests/Vaga.Lumi.UnitTests/Tailoring/RewriteAnswerTests.cs`, `tests/Vaga.Lumi.UnitTests/Tailoring/ManualPromptTests.cs`

**Interfaces:**
- Consumes: `TailoringPrompt.Build`, `SentBullet`.
- Produces: `RewriteAnswer.Extract(string answer) : string` (the JSON candidate; the input unchanged when no envelope is found);
  `public sealed record ManualPrompt(string Text, string Fingerprint)` with
  `static ManualPrompt For(string jobTitle, IReadOnlyList<SkillKey> jobSkills, string? advertText, IReadOnlyList<SentBullet> bullets)` and
  `static bool Matches(string fingerprint, ManualPrompt prompt)` (fixed-time comparison not needed; plain ordinal).

- [ ] **Step 1: Write the failing tests**
  - `Extract_Takes_TheFirstFencedBlock` — `"Aqui está:\r\n```JSON\r\n{\"bullets\":[]}\r\n```\r\nSe quiser {ajustes}, diga."` → `Parse(Extract(x))` is an empty list (Review Focus 1).
  - `Extract_Takes_AFenceWithoutLanguage`.
  - `Extract_Falls_Back_ToTheBraceSpan` — `"Resultado: {\"bullets\":[]} pronto"` parses.
  - `Extract_Leaves_PlainJson_AsItIs`.
  - `Extract_Does_Not_Loosen_TheShape` — fenced JSON with an extra property still makes `Parse` return null.
  - `For_Joins_SystemAndUser_WithABlankLine` — `Text == p.System + "\n\n" + p.User` for the same inputs.
  - `For_Fingerprint_IsSixteenLowercaseHex_OfTheText` — matches `^[0-9a-f]{16}$` and equals the first 16 of `Convert.ToHexStringLower(SHA256.HashData(UTF8(Text)))`.
  - `For_Fingerprint_Changes_WhenASkillChanges` and `…_WhenALineChanges`; `For_IsDeterministic`.
- [ ] **Step 2: Run** `dotnet test tests/Vaga.Lumi.UnitTests -- --filter-namespace Vaga.Lumi.UnitTests.Tailoring` — Expected: compile errors.
- [ ] **Step 3: Implement.** `Extract`: trim; if a line starting with ```` ``` ```` exists, return the text between it (rest of that line dropped) and the next ```` ``` ```` line; else if `{` and a later `}` exist, return that span; else the trimmed input. `Parse` stays untouched and strict.
- [ ] **Step 4: Run** — Expected: PASS, including the existing `RewriteAnswerTests`.
- [ ] **Step 5: Commit** `feat: read an answer pasted from a chat assistant`

### Task 3: The worker generates a manual row

**Files:**
- Modify: `src/Vaga.Lumi.Application/Tailoring/TailoringDispatcher.cs`
- Test: `tests/Vaga.Lumi.UnitTests/Tailoring/TailoringDispatcherTests.cs`, `tests/Vaga.Lumi.IntegrationTests/Tailoring/TailoringRunnerTests.cs`

**Interfaces:**
- Consumes: Task 1 (`ManualAnswer`, `ManualFingerprint`, `SelectionChanged`), Task 2 (`ManualPrompt.For`, `RewriteAnswer.Extract`).

- [ ] **Step 1: Write the failing tests** (dispatcher unit tests, with the existing fakes)
  - `Manual_Rewords_FromThePastedAnswer_AndNeverCallsTheModel` — rewriter fake records zero calls (also with `IsConfigured == false`); row `Ready`, `RewrittenBullets` counted, `Model` null, `ManualAnswer` null.
  - `Manual_FailsAsSelectionChanged_WhenTheJobChangedAfterThePaste` — fingerprint computed for skills A, pending row read with skills B → `SelectionChanged`, nothing rendered (Review Focus 3).
  - `Manual_FailsAsOutputInvalid_WhenTheAnswerIsNotTheShape` → `ModelOutputInvalid`, answer cleared.
  - `Manual_KeepsTheOriginal_OfALineThatFailsTheCheck` — an added number in one line leaves that line's original text.
  - Runner integration: `A_ManualRow_IsChecked_AndPrinted` — a row requested through the store with a valid fenced answer ends `Ready` with a PDF.
- [ ] **Step 2: Run** the dispatcher class — Expected: FAIL (manual row is treated as rules).
- [ ] **Step 3: Implement.** In `GenerateOneAsync`, a `Manual` branch: `sent = BulletIds.Enumerate(selected)`; `ManualPrompt.For(pending.JobTitle, pending.JobSkills, pending.AdvertText, sent)`; mismatch → `SelectionChanged`; else `Parse(Extract(row.ManualAnswer!))`, then the same check-and-replace the model path uses (factor that tail of `RewordAsync` into a private method both call). The `Interrupted` catch stays model-only.
- [ ] **Step 4: Run** unit class and `TailoringRunnerTests` — Expected: PASS.
- [ ] **Step 5: Commit** `feat: generate a resume from an answer pasted by its owner`

### Task 4: The store hands out the prompt and accepts the paste

**Files:**
- Create: `src/Vaga.Lumi.Infrastructure/Persistence/AdvertText.cs` (moved from `TailoringBacklog.AdvertText`, `internal static string? From(string? markdown)`)
- Modify: `src/Vaga.Lumi.Infrastructure/Persistence/TailoringBacklog.cs`, `src/Vaga.Lumi.Infrastructure/Persistence/TailoredResumeStore.cs`, `src/Vaga.Lumi.Application/Abstractions/ITailoredResumeStore.cs`, `src/Vaga.Lumi.Application/Tailoring/TailoringRequest.cs`
- Test: `tests/Vaga.Lumi.IntegrationTests/Tailoring/TailoredResumeStoreTests.cs`

**Interfaces:**
- Consumes: Tasks 1–2.
- Produces:
  - `TailoringRequestOutcome.SelectionChanged = 8`, `AnswerUnreadable = 9`, with static members `TailoringRequest.SelectionChanged` and `TailoringRequest.AnswerUnreadable`.
  - `public enum ManualPromptStatus { Ready = 1, JobNotFound = 2, NoBaseResume = 3 }` and `public sealed record ManualPromptLookup(ManualPromptStatus Status, ManualPrompt? Prompt)` in `TailoringRequest.cs`.
  - `ITailoredResumeStore.GetManualPromptAsync(string slug, CancellationToken) : Task<ManualPromptLookup>`
  - `ITailoredResumeStore.RequestManualAsync(string slug, string answer, string fingerprint, CancellationToken) : Task<TailoringRequest>`

- [ ] **Step 1: Write the failing tests**
  - `ManualPrompt_IsBuilt_FromTheCurrentVersion_AndTheJob` — text contains a kept line and the job title; fingerprint equals `ManualPrompt.For` over the same inputs.
  - `ManualPrompt_Creates_NoRow` — after the GET, no `TailoredResumes` rows and the daily limit unspent (Review Focus 5).
  - `ManualPrompt_Answers_JobNotFound` and `…_NoBaseResume`.
  - `RequestManual_Queues_ARow_WithTheAnswer` — outcome `Queued`, method `Manual`, base version current.
  - `RequestManual_RefusesAsSelectionChanged_WhenTheJobSkillsChanged`, `…_WhenANewResumeVersionWasSaved` — no row created (Review Focus 2).
  - `RequestManual_RefusesAsAnswerUnreadable` for `"não sei"` — no row.
  - `RequestManual_Counts_TowardTheDailyLimit` and `RequestManual_Works_WithNoModelConfigured_AndIgnoresTheBudget` (LlmPolicy disabled and budget spent).
  - `RequestManual_ForAnotherUsersResume_IsImpossible` — user B's prompt is built from B's résumé only, and B pasting A's fingerprint is `SelectionChanged`; A's rows are invisible to B (security rule 3).
- [ ] **Step 2: Run** `dotnet test tests/Vaga.Lumi.IntegrationTests -- --filter-class Vaga.Lumi.IntegrationTests.Tailoring.TailoredResumeStoreTests` — Expected: compile errors.
- [ ] **Step 3: Implement.** Share one private source query (job id, skills, title, description; latest version number and document). Order in `RequestManualAsync`: job → pending guard (existing) → daily limit → base version → rebuild prompt and compare → `Parse(Extract(answer))` null → `AnswerUnreadable` → `TailoredResume.RequestManual` and save. `TailoringBacklog` calls `AdvertText.From`.
- [ ] **Step 4: Run** the class, then the whole `Tailoring` namespace of the integration tests — Expected: PASS.
- [ ] **Step 5: Commit** `feat: hand out the prompt and take the pasted answer`

### Task 5: The API

**Files:**
- Modify: `src/Vaga.Lumi.Api/Contracts/TailoringContracts.cs`, `src/Vaga.Lumi.Api/Contracts/RequestTailoredResumeRequestValidator.cs` (wherever the validator lives), `src/Vaga.Lumi.Api/Tailoring/TailoringEndpoints.cs`
- Test: `tests/Vaga.Lumi.IntegrationTests/Tailoring/TailoringEndpointsTests.cs`, the validator's unit tests

**Interfaces:**
- Consumes: Task 4.
- Produces: `RequestTailoredResumeRequest(string? Method, string? Answer = null, string? Fingerprint = null)` with `internal const string Manual = "manual"`; `ManualPromptResponse(string Prompt, string Fingerprint)`; `Describe` reports method `"Manual"`; `MaxBodyBytes = 256 * 1024`.

- [ ] **Step 1: Write the failing tests**
  - Validator: manual needs both fields; answer over 65,536 UTF-8 bytes refused (a 32,769-char string of `ç` = 65,538 bytes); fingerprint shape; either field with `rules`/`llm`/null method refused.
  - Endpoints: `Prompt_Returns_TextAndFingerprint` (200), `Prompt_Answers404_ForNoJob`, `Prompt_Answers409_WithoutAResume`, `Prompt_RequiresSignIn`.
  - `Manual_Paste_Answers202` with method `"Manual"` in the body; `Manual_Paste_Answers409_WithTheSelectionTitle`; `Manual_Paste_Answers422_WithTheShapeTitle`; `Manual_Paste_WithoutAntiforgery_Answers400`.
  - `Manual_Paste_OfTheLargestAnswer_FitsTheBodyLimit` — 65,536 bytes of mostly `"` (Review Focus 4) reaches the store (answers 422 or 202, never 413).
- [ ] **Step 2: Run** validator tests and `TailoringEndpointsTests` — Expected: FAIL.
- [ ] **Step 3: Implement.** `GET /prompt` maps `ManualPromptLookup`: `Ready` → 200, `JobNotFound` → 404 "There is no such job.", `NoBaseResume` → the existing 409. Response marked `Cache-Control: private, no-store` (it holds résumé lines). POST: `manual` → `RequestManualAsync`; new outcomes → the exact titles from Global Constraints (409 / 422).
- [ ] **Step 4: Run** — Expected: PASS; then the full .NET suite `dotnet test` — Expected: all pass.
- [ ] **Step 5: Commit** `feat: serve the manual mode over the API`

### Task 6: The job page

**Files:**
- Modify: `web/src/lib/tailoring.ts`, `web/src/lib/tailoring.test.ts`, `web/src/app/_components/tailored-resumes.tsx`
- Create: `web/src/app/_components/manual-tailoring.tsx`, `web/src/app/_components/manual-tailoring.test.tsx`

**Interfaces:**
- Consumes: Task 5's contract.
- Produces: `TailoringMethod` gains `"Manual"`; `fetchManualPrompt(slug, fetchImpl?) : Promise<{kind:"ready", prompt, fingerprint} | {kind:"failed", reason: "noResume" | "missing" | "failed"}>`;
  `requestManual(slug, answer, fingerprint, fetchImpl?) : Promise<RequestResult>`; `RequestFailure` gains `"selectionChanged" | "unreadableAnswer"`; `FAILURES.SelectionChanged`.

- [ ] **Step 1: Write the failing tests**
  - lib: `fetchManualPrompt` reads 200 and refuses a body missing either string; maps 404/409.
  - lib: `requestManual` posts `{method:"manual", answer, fingerprint}` with the CSRF header; 409 with the selection title → `selectionChanged`; 422 with the shape title → `unreadableAnswer`; 429 → `limit`.
  - lib: `readTailored` accepts `"Manual"`; `describeTailored` says "com seu assistente" and "N de M linhas reescritas".
  - lib: `requestMessage` for the two new reasons — selection: "A vaga ou o currículo mudou depois que você copiou o texto. Copie de novo."; shape: "Não encontrei a resposta no formato pedido. Cole a resposta inteira do assistente."
  - component (`renderToStaticMarkup`, as `advert.test.tsx` does): renders the guidance line, a read-only prompt area, the answer area and both buttons.
- [ ] **Step 2: Run** `npm test -- src/lib/tailoring.test.ts src/app/_components/manual-tailoring.test.tsx` — Expected: FAIL.
- [ ] **Step 3: Implement.** The panel fetches the prompt when opened, copies with `navigator.clipboard.writeText` (shows "Copiado" or, if refused, asks to select and copy by hand), keeps the fingerprint in state, submits with `requestManual`, and hands a queued row to the list's existing `upsert`/polling. On `selectionChanged` it re-fetches the prompt and keeps the pasted answer. The button sits beside the others and is always shown.
- [ ] **Step 4: Run** `npm run lint && npm run typecheck && npm test && npm run build` — Expected: all pass.
- [ ] **Step 5: Commit** `feat: offer the manual mode on the job page`

### Task 7: Docs

**Files:**
- Create: `docs/adr/0027-tailored-resume-by-own-assistant.md`
- Modify: `docs/PLAN.md`, `docs/ARCHITECTURE.md`, `README.md`, `README.en.md`

- [ ] **Step 1:** ADR 0027 (context: chat subscription without API; decision: stateless prompt + fingerprint, row on paste, envelope tolerance only; consequences). PLAN: the "Próximo passo decidido" bullet becomes done, route and failure rows updated. ARCHITECTURE: tailored-résumé table and sequence gain the manual path. Both READMEs: the same paragraph on "Gerar com meu assistente" (no key, no server cost, same check).
- [ ] **Step 2:** `git diff --stat` shows both READMEs changed.
- [ ] **Step 3: Commit** `docs: record the manual mode of the tailored resume`

## Final checks

- `dotnet build` (0 warnings), `dotnet test` (all pass), `dotnet format --verify-no-changes`, `dotnet restore --locked-mode`.
- `cd web && npm run lint && npm run typecheck && npm test && npm run build`.
- Manual run in an isolated compose project (not the owner's `vaga-lumi` stack), migrations applied: copy the prompt, paste a hand-written fenced answer, see the PDF.
