# Gemini Adapter Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** `Llm:Provider = Gemini` through Google's official .NET SDK, held to the same rules as the other adapters.

**Architecture:** One more case in `ChatClientFactory`, wrapped in `OwningChatClient` like Anthropic; one more enum value and validity case in `LlmConnectionOptions`. Nothing above Infrastructure changes.

**Tech Stack:** .NET 10, `Google.GenAI` 2.6.0, Microsoft.Extensions.AI, WireMock.Net, xUnit v3.

**Spec:** `docs/superpowers/specs/2026-12-17-gemini-adapter-design.md`

## Global Constraints

- `LlmProvider.Gemini = 4` (stored values of the others unchanged).
- Valid when `Model` set (≤ `TailoredResume.ModelMaxLength`), `ApiKey` set, `Endpoint` null or absolute, timeout in bounds — same as OpenAI/Anthropic.
- SDK client: `enterprise: false`, `vertexAI: false`, `apiKey`, `HttpOptions { BaseUrl = Endpoint when set, Timeout = ms, RetryOptions = { Attempts = 1 } }`.
- New package justified in `Directory.Packages.props`; lockfiles restored and committed.
- Docs: ADR 0026, ARCHITECTURE.md, PLAN.md, both READMEs (free-tier warning), worker `appsettings.json` comment, `compose.yaml` comment, the `TailoringRegistration` message.

## Review Focus

1. Host has `GOOGLE_GENAI_USE_ENTERPRISE=true` → still the Gemini Developer API (explicit arguments).
2. A 429/500 → one request on the wire, `Unavailable`.
3. The key travels in a header, never in the request URL.
4. A response without `usageMetadata` → estimated usage.
5. Disposing the chat client releases the SDK client.

---

### Task 1: Gemini provider

**Files:** Modify `src/Vaga.Lumi.Infrastructure/Llm/{LlmConnectionOptions,ChatClientFactory}.cs`, `Directory.Packages.props`, `src/Vaga.Lumi.Infrastructure/Vaga.Lumi.Infrastructure.csproj`, lockfiles; Test `tests/Vaga.Lumi.IntegrationTests/Llm/ChatBulletRewriterTests.cs`.

- [ ] Step 1: failing tests — `Gemini_Answer_ReturnsTextAndUsage` (path ends `models/test-model:generateContent`; key in `x-goog-api-key`, not in the URL; `generationConfig.maxOutputTokens` = 6000; response schema mentions `bullets`; usage 110/25), `Gemini_NoUsage_Estimates`, `Gemini_500_IsUnavailable_AndNotRetried`, options rows (`Gemini` without key invalid, with key valid).
- [ ] Step 2: run, expect compile failure (no `LlmProvider.Gemini`).
- [ ] Step 3: add the package, the enum value, the validity case and the factory case.
- [ ] Step 4: run the class, expect green; whole suite green.
- [ ] Step 5: commit `feat: add Gemini as a model provider`.

### Task 2: Documentation

- [ ] Update the files listed in Global Constraints; both READMEs carry the same free-tier warning.
- [ ] Commit `docs: document the Gemini provider`.

## Verification

`dotnet restore --locked-mode`, `dotnet build`, `dotnet format --verify-no-changes`, `dotnet test` — all exit 0.
