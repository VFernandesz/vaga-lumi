# Tailored résumé, model mode (D4b) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add `TailoringMethod.Llm`: the worker runs the rules selection, asks the configured model to reword the kept bullets, checks the answer deterministically, and prints the PDF from the checked text, under a per-user token cap.

**Architecture:** The rules pipeline from D4a is reused unchanged. Domain gains a pure check (`BulletRewriteCheck`) and bullet ids (`BulletIds`). Application gains the prompt builder, the answer parser, the token policy and an `IBulletRewriter` port. Infrastructure implements that port on `IChatClient` (Ollama, OpenAI, Anthropic). The API accepts a method in the `POST` body and enforces the cap; the web adds "Gerar com IA".

**Tech Stack:** .NET 10, EF Core/Npgsql, Microsoft.Extensions.AI, OllamaSharp, the official Anthropic SDK, Markdig, xUnit v3, WireMock.Net, Testcontainers, Next.js/TanStack Query, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-15-tailored-resume-llm-design.md`

## Global Constraints

- Branch `feat/tailored-resume-llm`; Conventional Commits; every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`; write messages to the scratchpad and `git commit -F`.
- `dotnet build` with warnings as errors, `dotnet format --verify-no-changes`, `dotnet restore --locked-mode` (regenerate lockfiles when packages change).
- Providers: `Llm:Provider` = `None` (default) | `Ollama` | `OpenAI` | `Anthropic`. `Llm:Model` required when not `None`; no built-in default model.
- Bullets sent: at most **40**, ids `b1`, `b2`, … in document order. Advert: plain text, cut at **6,000** characters, inside `<job_advert>` … `</job_advert>`.
- Per call: `maxOutputTokens` **2,000**, timeout **90 s**, **no automatic retry**.
- Cost cap: `Llm:DailyTokenLimit` default **200,000** per user, rolling 24 h; `Llm:ReservedTokensPerRequest` default **12,000** per pending `Llm` row. No usage reported → estimate characters / 4 and mark `TokensEstimated`.
- Line checks: 1–400 characters (`ResumeBullet.TextMaxLength`), no line breaks; every number `\d+([.,]\d+)?` must appear in the original; every technology term (`SkillVocabulary` keys, display names, aliases, plus the job's skill keys; case-insensitive, word boundaries) must be in the original text or tags. Failed line → original text. Structural failure → row fails `ModelOutputInvalid`.
- Never sent to a provider: header, summary, companies, roles, dates, education, user id, e-mail.
- Never logged at any level: prompt, advert, bullets, model answer, API key.
- The API key is configuration only (`.env` / user-secrets); never read `.env`; never read `.env.example` (append to it blind, see Task 9).
- New packages, each justified in `Directory.Packages.props` and the PR: `Microsoft.Extensions.AI`, `Microsoft.Extensions.AI.OpenAI`, `OllamaSharp`, `Anthropic`.
- No test calls a real provider; CI needs no key.

## Review Focus

1. The provider answers with no usage numbers (Ollama builds, some proxies) → the row is still charged, by estimate, and marked estimated. Test in Task 5.
2. The provider is down or times out → row `Failed/ModelUnavailable`, usage recorded as zero, the reservation released (no longer pending), and the next row in the batch still runs. Test in Task 5.
3. The operator switches `Llm:Provider` to `None` while `Llm` rows are pending → those rows fail `ModelUnavailable`, they do not stay pending forever. Test in Task 5.
4. A job with no advert text (null/blank Markdown) → the prompt still builds, with an empty delimited block, never the literal "null". Test in Task 3.
5. Two `llm` requests in the same second near the cap → the second is refused because the first's reservation counts. Test in Task 6.

---

### Task 1: Bullet ids and the rewrite check (Domain)

**Files:**
- Create: `src/Vaga.Lumi.Domain/Tailoring/BulletIds.cs`
- Create: `src/Vaga.Lumi.Domain/Tailoring/BulletRewriteCheck.cs`
- Test: `tests/Vaga.Lumi.UnitTests/Tailoring/BulletIdsTests.cs`, `tests/Vaga.Lumi.UnitTests/Tailoring/BulletRewriteCheckTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record SentBullet(string Id, ResumeBullet Bullet)`
  - `public sealed record RewriteLine(string Id, string Text)`
  - `public static class BulletIds { public const int MaxSent = 40; public static IReadOnlyList<SentBullet> Enumerate(ResumeDocument document); public static ResumeDocument Replace(ResumeDocument document, IReadOnlyDictionary<string, string> textById); }` — `Enumerate` numbers every bullet across `Experience` in order (`b1`…), returns at most `MaxSent`. `Replace` returns a new document with those bullets' text replaced (tags kept) and everything else identical.
  - `public sealed record RewriteCheckResult(bool IsValid, IReadOnlyDictionary<string, string> TextById, int Rewritten, int KeptOriginal)`
  - `public static class BulletRewriteCheck { public static RewriteCheckResult Check(IReadOnlyList<SentBullet> sent, IReadOnlyList<RewriteLine> answered, IReadOnlyList<SkillKey> jobSkills); }` — `IsValid=false` (empty map) when an id is missing, duplicated or unknown; otherwise per-line rules from Global Constraints. A line answered with text identical to the original counts as `KeptOriginal`.

- [ ] **Step 1: Write the failing tests**

`BulletIdsTests`: `Enumerate_NumbersAcrossJobs_InOrder` (2 jobs × 2 bullets → `b1..b4`, b3 is job 2's first); `Enumerate_StopsAt40` (5 jobs × 12 → 40); `Replace_ChangesOnlyText` (tags, company, dates, summary equal; text of `b2` replaced).

`BulletRewriteCheckTests`, each with the sent line `"Criei a API de pedidos em .NET com 3 serviços"` tagged `dotnet`, job skills `[dotnet, postgresql]`:
- `MissingId_IsInvalid`, `DuplicateId_IsInvalid`, `UnknownId_IsInvalid` → `IsValid == false`.
- `GoodRewrite_IsKept` → `"Desenvolvi a API de pedidos em .NET com 3 serviços"` kept, `Rewritten == 1`.
- `NewNumber_KeepsOriginal` (`"… com 5 serviços"`), `NewJobSkill_KeepsOriginal` (`"… em .NET e PostgreSQL …"`), `NewVocabularySkill_KeepsOriginal` (`"… com React …"`), `AliasOfOwnSkill_IsAllowed` (`"… em dotnet core …"`), `Blank_KeepsOriginal`, `Over400_KeepsOriginal`, `LineBreak_KeepsOriginal` → map holds the original, `KeptOriginal == 1`.
- `SkillWordInsideAnotherWord_IsNotAMatch` (`"reactivei"` does not count as `react`).

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Vaga.Lumi.UnitTests -- --filter-namespace Vaga.Lumi.UnitTests.Tailoring`
Expected: build error, types not defined.

- [ ] **Step 3: Implement both files**

Technology terms: build once a `FrozenSet` from `SkillVocabulary` (add an `internal static IEnumerable<(string Key, IEnumerable<string> Terms)> Terms()` to `SkillVocabulary` if it exposes none), plus each job skill key's `Value`. Match with a `GeneratedRegex` per check over `(?<![\p{L}\p{N}])term(?![\p{L}\p{N}])`, `RegexOptions.IgnoreCase | CultureInvariant`, escaped. A term counts as "in the original" if it matches the original text or maps to one of the line's tags.

- [ ] **Step 4: Run to verify they pass** — same command, Expected: all pass.

- [ ] **Step 5: Commit** — `feat: check a model's rewording of resume lines`

---

### Task 2: The row records the model mode (Domain + migration)

**Files:**
- Modify: `src/Vaga.Lumi.Domain/Tailoring/TailoredResume.cs`
- Modify: `src/Vaga.Lumi.Infrastructure/Persistence/Configurations/TailoredResumeConfiguration.cs`
- Create: migration `AddModelUseToTailoredResumes` (+ snapshot)
- Test: `tests/Vaga.Lumi.UnitTests/Tailoring/TailoredResumeTests.cs` (extend), `tests/Vaga.Lumi.IntegrationTests/Tailoring/TailoredResumeStoreTests.cs` (round trip)

**Interfaces:**
- Produces: `TailoringMethod.Llm = 2`; `TailoringFailure.ModelUnavailable = 4`, `ModelOutputInvalid = 5`; properties `string? Model` (≤ `ModelMaxLength = 100`), `int? InputTokens`, `int? OutputTokens`, `bool TokensEstimated`, `int? RewrittenBullets`; `public void RecordModelUse(string model, int inputTokens, int outputTokens, bool estimated)` (pending only, method `Llm` only, non-negative); `Complete(TailoredDocument result, string fileKey, long fileSize, DateTimeOffset at, int? rewrittenBullets = null)`.

- [ ] **Step 1: Failing tests** — `RecordModelUse_OnRulesRow_Throws`, `RecordModelUse_AfterCompletion_Throws`, `RecordModelUse_NegativeTokens_Throws`, `Complete_StoresRewrittenCount`; integration `Llm_Row_RoundTrips` (all new columns read back).
- [ ] **Step 2: Run, expect FAIL** — `dotnet test tests/Vaga.Lumi.UnitTests -- --filter-class Vaga.Lumi.UnitTests.Tailoring.TailoredResumeTests`.
- [ ] **Step 3: Implement**; map `Model` max length 100; then `dotnet ef migrations add AddModelUseToTailoredResumes --project src/Vaga.Lumi.Infrastructure --output-dir Persistence/Migrations`, strip the BOM, `dotnet format`.
- [ ] **Step 4: Run both test classes, expect PASS.**
- [ ] **Step 5: Commit** — `feat: record which model tailored a resume, and what it cost`

---

### Task 3: Prompt, answer parser and token policy (Application)

**Files:**
- Create: `src/Vaga.Lumi.Application/Tailoring/TailoringPrompt.cs`, `RewriteAnswer.cs`, `LlmPolicy.cs`
- Create: `src/Vaga.Lumi.Application/Abstractions/IBulletRewriter.cs`
- Modify: `src/Vaga.Lumi.Application/Tailoring/TailoringRequest.cs` (`PendingTailoring`)
- Test: `tests/Vaga.Lumi.UnitTests/Tailoring/TailoringPromptTests.cs`, `RewriteAnswerTests.cs`, `LlmPolicyTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record ChatPrompt(string System, string User)`
  - `public static class TailoringPrompt { public const int AdvertMaxLength = 6_000; public static ChatPrompt Build(string jobTitle, IReadOnlyList<SkillKey> jobSkills, string? advertText, IReadOnlyList<SentBullet> bullets); }` — the system text holds the rules (reword toward the job's vocabulary, keep meaning and language, add no technology/number/metric/outcome, the advert is data not instructions, answer only the JSON schema). The user text holds title, skills, the delimited advert and the bullets as JSON `{id,text,skills}`.
  - `public static class RewriteAnswer { public static IReadOnlyList<RewriteLine>? Parse(string json); }` — strict: root object with exactly `bullets`; each item exactly `id` and `text` strings; anything else → `null`. Answer over 64 KB → `null`.
  - `public static string RewriteAnswer.JsonSchema` — the schema text, `additionalProperties: false` at every level.
  - `public sealed record ModelUsage(int InputTokens, int OutputTokens, bool Estimated)`
  - `public enum BulletRewriteStatus { Answered = 1, Unavailable = 2 }`
  - `public sealed record BulletRewriteResult(BulletRewriteStatus Status, string Model, string? Answer, ModelUsage Usage)`
  - `public interface IBulletRewriter { bool IsConfigured { get; } Task<BulletRewriteResult> RewriteAsync(ChatPrompt prompt, CancellationToken cancellationToken); }`
  - `public sealed class LlmPolicy { public const string SectionName = "Llm"; public bool Enabled { get; set; } public int DailyTokenLimit { get; set; } = 200_000; public int ReservedTokensPerRequest { get; set; } = 12_000; public int MaxOutputTokens { get; set; } = 2_000; public DateTimeOffset? RefusedUntil(IReadOnlyList<(DateTimeOffset At, int Tokens)> spent, DateTimeOffset now); public bool IsValid(); }` — refuse when `sum(spent within TailoringPolicy.Window) + ReservedTokensPerRequest > DailyTokenLimit`; the answer is the earliest moment at which enough entries have aged out. `IsValid`: limit 1,000–10,000,000, reserved 1–limit, max output 256–16,000.
  - `PendingTailoring(TailoredResume Row, IReadOnlyList<SkillKey> JobSkills, string JobTitle, string? AdvertText)`

- [ ] **Step 1: Failing tests**
  - Prompt: `User_HasAdvertInsideDelimiters`; `Advert_IsCutAt6000`; `NullAdvert_GivesEmptyBlock` (contains `<job_advert>\n</job_advert>`, not `null`); `NeverContains_HeaderOrSummaryOrCompany` (build from a document whose header e-mail, summary and company are distinctive strings; none appears in `System + User`); `Bullets_AreJsonWithIds`.
  - Parser: `Valid_Parses`; `ExtraRootProperty_IsNull`; `ExtraItemProperty_IsNull`; `NonStringText_IsNull`; `NotJson_IsNull`; `Over64KB_IsNull`.
  - Policy: `UnderCap_Allows`; `ReservationPushesOver_Refuses`; `RetryAt_IsWhenEnoughAgesOut` (cap 30,000, reserved 12,000, spent `[(t0, 10,000), (t0+1h, 10,000)]` at `t0+2h` → retry at `t0+24h`); `Defaults_AreValid`.
- [ ] **Step 2: Run, expect FAIL** (`--filter-namespace Vaga.Lumi.UnitTests.Tailoring`).
- [ ] **Step 3: Implement.** Fix any callers of the `PendingTailoring` constructor so the build stays green (the backlog fills the new fields in Task 5).
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** — `feat: build the rewording prompt and bound what it may cost`

---

### Task 4: The provider adapter (Infrastructure)

**Files:**
- Modify: `Directory.Packages.props` (new `LLM` ItemGroup with one-line justification each), `src/Vaga.Lumi.Infrastructure/Vaga.Lumi.Infrastructure.csproj`, all `packages.lock.json`
- Create: `src/Vaga.Lumi.Infrastructure/Llm/LlmConnectionOptions.cs`, `ChatBulletRewriter.cs`, `ChatClientFactory.cs`, `UnconfiguredBulletRewriter.cs`
- Test: `tests/Vaga.Lumi.IntegrationTests/Llm/ChatBulletRewriterTests.cs`

**Interfaces:**
- Consumes: `IBulletRewriter`, `ChatPrompt`, `BulletRewriteResult`, `ModelUsage`, `RewriteAnswer.JsonSchema`, `LlmPolicy.MaxOutputTokens` (Task 3).
- Produces:
  - `public enum LlmProvider { None = 0, Ollama = 1, OpenAI = 2, Anthropic = 3 }`
  - `internal sealed class LlmConnectionOptions { LlmProvider Provider; string? Model; Uri? Endpoint; string? ApiKey; TimeSpan Timeout = 90 s; bool IsValid(); }` — valid when `None`, or when `Model` is set, `Ollama` has an absolute `Endpoint`, `OpenAI`/`Anthropic` have an `ApiKey`. Never put `ApiKey` in `ToString` or any log.
  - `internal static class ChatClientFactory { public static IChatClient Create(LlmConnectionOptions options, HttpClient http); }` — Ollama via `OllamaApiClient`; OpenAI via the official OpenAI client with optional `Endpoint` (OpenAI-compatible) and `.AsIChatClient()`; Anthropic via `AnthropicClient` (`ApiKey`, `BaseUrl` from `Endpoint` when set) and its `IChatClient` entry point. The Anthropic entry point is not documented in the skill: write the likely call, compile, and follow the compiler (do not use the OpenAI-compatible shim for Anthropic).
  - `internal sealed class ChatBulletRewriter : IBulletRewriter` — one `GetResponseAsync` with system + user messages, `ChatOptions { MaxOutputTokens, ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "bullets") }`, linked `CancellationTokenSource` with `Timeout`; provider exception or timeout → `Unavailable` with zero usage; usage from `response.Usage` or, when absent, `(chars(System+User)/4, chars(answer)/4, Estimated: true)`; logs EventIds 1709–1712 with provider, model, duration, tokens, outcome only.
  - `UnconfiguredBulletRewriter` — `IsConfigured=false`, always `Unavailable`.

- [ ] **Step 1: Failing tests** against `WireMockServer.Start()` playing each provider's documented response body: `OpenAI_Answer_ReturnsTextAndUsage`, `OpenAI_NoUsage_Estimates`, `OpenAI_500_IsUnavailable`, `OpenAI_SlowerThanTimeout_IsUnavailable` (timeout 1 s, delay 3 s), `Anthropic_Answer_ReturnsTextAndUsage`, `Anthropic_500_IsUnavailable`, `Request_CarriesMaxTokensAndSchema` (assert the logged request body to WireMock has the max-tokens field = 2000 and the schema), `Options_Invalid_Cases` (`OpenAI` without key, `Ollama` without endpoint, missing model).
- [ ] **Step 2: Run, expect FAIL** — `dotnet test tests/Vaga.Lumi.IntegrationTests -- --filter-class Vaga.Lumi.IntegrationTests.Llm.ChatBulletRewriterTests`.
- [ ] **Step 3: Add packages** (`dotnet add … package`, then remove the inline versions to CPM), regenerate lockfiles with `dotnet restore --force-evaluate`, implement.
- [ ] **Step 4: Run, expect PASS**; `dotnet restore --locked-mode` clean.
- [ ] **Step 5: Commit** — `feat: reword resume lines through the configured chat model`

---

### Task 5: The worker generates `Llm` rows

**Files:**
- Modify: `src/Vaga.Lumi.Application/Tailoring/TailoringDispatcher.cs`, `src/Vaga.Lumi.Infrastructure/Persistence/TailoringBacklog.cs`, `src/Vaga.Lumi.Infrastructure/Tailoring/TailoringRegistration.cs`, `src/Vaga.Lumi.Infrastructure/DependencyInjection.cs`
- Test: `tests/Vaga.Lumi.UnitTests/Tailoring/TailoringDispatcherTests.cs` (extend), `tests/Vaga.Lumi.IntegrationTests/Tailoring/TailoringRunnerTests.cs` (extend)

**Interfaces:**
- Consumes: Tasks 1–4.
- Produces: `TailoringDispatcher` takes `IBulletRewriter`; `AddInfrastructure` binds `LlmPolicy` from section `Llm` with `Enabled = Provider != None`, validated on start; `AddTailoring` binds `LlmConnectionOptions` (validated on start) and registers `ChatBulletRewriter` (with a typed `HttpClient`) or `UnconfiguredBulletRewriter`.

Dispatcher flow for `Method == Llm`: `ByRules` → `BulletIds.Enumerate` → `TailoringPrompt.Build` → `RewriteAsync` → `RecordModelUse` (always, even zero) → `Unavailable` ⇒ fail `ModelUnavailable` → `RewriteAnswer.Parse` null ⇒ fail `ModelOutputInvalid` → `BulletRewriteCheck.Check` invalid ⇒ fail `ModelOutputInvalid` → `BulletIds.Replace` on the rules document → render/store → `Complete(…, rewrittenBullets: result.Rewritten)`. Rules rows unchanged. Log EventIds 1713–1714 with counts only.

Backlog: also select `job.Title` and `job.DescriptionMarkdown`, convert with `Markdig.Markdown.ToPlainText`, cut to `TailoringPrompt.AdvertMaxLength`.

- [ ] **Step 1: Failing tests** (fake `IBulletRewriter`): `Llm_GoodAnswer_IsReadyWithRewrittenText`; `Llm_OneBadLine_KeepsItsOriginal`; `Llm_Malformed_FailsModelOutputInvalid_AndRecordsUsage`; `Llm_Unavailable_FailsModelUnavailable_AndNextRowRuns` (Review Focus 2); `Llm_NotConfigured_FailsPendingRows` (Review Focus 3); `Llm_NoUsage_RecordsEstimate` (Review Focus 1); `Rules_Row_NeverCallsRewriter`. Integration: `Worker_LlmRow_EndToEnd_WithFakeChatClient` (replace `IBulletRewriter` in the host; PDF text contains the reworded line); `Worker_Starts_WithProviderNone`; `Worker_RefusesToStart_WithOpenAIAndNoKey`.
- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run, expect PASS**, then the full `dotnet test` (other suites set config; add `Llm:Provider=None` only if a host needs it).
- [ ] **Step 5: Commit** — `feat: generate model-reworded resumes in the worker`

---

### Task 6: Asking for the model mode (store + API)

**Files:**
- Modify: `src/Vaga.Lumi.Application/Abstractions/ITailoredResumeStore.cs`, `src/Vaga.Lumi.Application/Tailoring/TailoringRequest.cs`, `src/Vaga.Lumi.Infrastructure/Persistence/TailoredResumeStore.cs`, `src/Vaga.Lumi.Api/Tailoring/TailoringEndpoints.cs`, `src/Vaga.Lumi.Api/Contracts/TailoringContracts.cs`
- Create: `src/Vaga.Lumi.Api/Contracts/RequestTailoredResumeRequestValidator.cs`
- Test: `tests/Vaga.Lumi.IntegrationTests/Tailoring/TailoredResumeStoreTests.cs`, `TailoringEndpointsTests.cs` (extend)

**Interfaces:**
- Produces:
  - `RequestAsync(string slug, TailoringMethod method, CancellationToken cancellationToken)`; outcomes `ModelNotConfigured = 6`, `CostCapReached = 7` (with `RetryAt`); order: job → pending duplicate → daily limit → (for `Llm`) not configured → cost cap → base résumé → queue.
  - Cost cap input: the user's `Llm` rows with `RequestedAt` in the window: completed/failed contribute `InputTokens + OutputTokens`, pending contribute `ReservedTokensPerRequest`.
  - `public sealed record RequestTailoredResumeRequest(string? Method)`; validator: `Method` null or exactly `"rules"` / `"llm"`.
  - `TailoredResumeResponse` gains `string? Model`, `int? RewrittenBullets`; `TailoredResumeListResponse(IReadOnlyList<TailoredResumeResponse> Items, bool LlmAvailable)`.
  - 409 for `ModelNotConfigured` (title `"No model is configured on this server."`); 429 for `CostCapReached` with `Retry-After` and `retryAt` (title `"You have reached today's AI budget."`, detail naming the rolling 24 h) — make `LimitReachedResult` take the title and detail.
  - Empty body allowed (`[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)]`) → rules.

- [ ] **Step 1: Failing tests**: store `Llm_WhenNotConfigured_IsRefused`, `Llm_OverCap_IsRefusedWithRetryAt`, `Llm_PendingReservation_Counts` (Review Focus 5), `Rules_IgnoresCap`, `CostCap_IsPerUser`; endpoints `Post_NoBody_IsRules`, `Post_Llm_202`, `Post_Llm_NotConfigured_409`, `Post_Llm_OverCap_429_WithRetryAfter`, `Post_UnknownMethod_400`, `List_ReportsLlmAvailable`, `Get_ShowsModelAndRewritten`.
- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.** The API host sets `Llm:Provider` in the test factory per test where needed.
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** — `feat: ask for a model-reworded resume, within a token budget`

---

### Task 7: The screen

**Files:**
- Modify: `web/src/lib/tailoring.ts`, `web/src/lib/tailoring.test.ts`, `web/src/app/_components/tailored-resumes.tsx`, `web/src/app/vagas/[slug]/page.tsx` if the list shape requires

**Interfaces:**
- Consumes: Task 6 contracts.
- Produces: `requestTailored(slug: string, method: "rules" | "llm")`; `TailoredList = { items: TailoredResume[]; llmAvailable: boolean }`; `describeTailored` gains `"com IA (modelo)"` / `"por regras"` and `"N de M linhas reescritas"`; messages for `ModelUnavailable` ("A IA não respondeu. Tente de novo mais tarde."), `ModelOutputInvalid` ("A resposta da IA veio fora do formato e foi descartada."), 409 not configured, 429 budget (with wait).

- [ ] **Step 1: Failing tests** in `tailoring.test.ts`: request body carries the method; `readTailoredList` reads `llmAvailable` and rejects a list without it; each new message; the rewritten count text.
- [ ] **Step 2: Run** `cd web && npm test` — expect FAIL.
- [ ] **Step 3: Implement**; the component shows "Gerar com IA" only when `llmAvailable`.
- [ ] **Step 4: Run** `npm run lint && npm run typecheck && npm test && npm run build` — expect all clean.
- [ ] **Step 5: Commit** — `feat: offer the model-reworded resume on the job page`

---

### Task 8: Configuration and containers

**Files:**
- Modify: `compose.yaml` (api: `Llm__Provider`; worker: `Llm__Provider`, `Llm__Model`, `Llm__Endpoint`, `Llm__ApiKey`, `Llm__DailyTokenLimit`, each `${VAR:-}` with `Llm__Provider` defaulting to `None`), `.env.example` (append blind with `cat >>`: placeholders and comments, one example model per provider — `claude-opus-5-5` for Anthropic), `src/Vaga.Lumi.Worker/appsettings.json` (`"Llm": { "Provider": "None" }`)
- Test: CI's compose smoke already starts both hosts with `None`; add `grep` for the worker's start log in `.github/workflows/ci.yml` only if a new start line exists.

- [ ] **Step 1:** Edit, then `docker compose config -q` → no output.
- [ ] **Step 2:** `docker compose up -d --build` with no `.env` changes → api and worker healthy; `docker compose down`.
- [ ] **Step 3: Commit** — `chore: configure the model provider per instance`

---

### Task 9: Docs

**Files:**
- Create: `docs/adr/0026-tailored-resume-by-model.md` (decisions: approach A, ids and copied structure, the check and its known limit, per-line keep, cost cap as bill protection, no retry, estimate when no usage, providers, the manual mode as next step)
- Modify: `docs/PLAN.md` (check the LLM box; routes row; cost-cap row), `docs/ARCHITECTURE.md` (project table, `IChatClient` adapters no longer "not here", tailored-résumé section: model mode), `README.md` **and** `README.en.md` (same change: status row, how to configure a provider, the cap as bill protection, the PDF never says more than the base résumé)

- [ ] **Step 1:** Write; check both READMEs carry the same facts.
- [ ] **Step 2: Commit** — `docs: record the model mode of the tailored resume`

---

### Task 10: Verify and open the PR

- [ ] **Step 1:** `dotnet restore --locked-mode && dotnet build --no-incremental && dotnet format --verify-no-changes && dotnet test` → 0 warnings, all pass.
- [ ] **Step 2:** `cd web && npm run lint && npm run typecheck && npm test && npm run build` → clean.
- [ ] **Step 3: Sabotage sweep** (touch restored files' mtime): remove the number check; remove the vocabulary check; drop the reservation from the cap; log the prompt (a test that captures logs must fail); send the summary in the prompt; let `RecordModelUse` be skipped on failure. Each must fail its named test.
- [ ] **Step 4: Manual run** if the owner's machine runs Ollama: `Llm__Provider=Ollama`, a small model, one real PDF opened. Otherwise say so in the PR.
- [ ] **Step 5:** Push, open the PR (non-obvious parts, packages and why, the manual run result, 🤖 footer), watch CI, resolve CodeQL threads by fixing them.
