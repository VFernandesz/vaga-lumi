# Gemini adapter — short design

**Intent.** Add `Gemini` as a first-class `Llm:Provider`, next to Ollama, OpenAI and Anthropic, as
decided in ADR 0026 ("Next"). For the portfolio: the owner will not run it with their real résumé.

**Goals.** `Llm__Provider=Gemini` with `Llm__Model` and `Llm__ApiKey` (a Google AI Studio key)
works like the other providers: one call, no retries, the configured timeout, structured output,
usage from the provider or estimated, the key never logged or returned.

**Non-goals.** Vertex AI / Gemini platform (service accounts, projects, regions). No change to
screens, the prompt, the check, the budget or the API.

**Anti-goals.** Retries hidden inside one click (the SDK retries 5 times unless told otherwise);
an environment variable on the host silently sending the résumé to Vertex instead
(`GOOGLE_GENAI_USE_ENTERPRISE`); the key in the URL, where proxies and logs keep it.

**Approaches.**
- *Config only*: `Provider=OpenAI` with Google's OpenAI-compatible endpoint. Works today, no code,
  but Gemini is not a named option and the compat layer is a second-class path.
- *Official SDK* (`Google.GenAI`, Apache-2.0, Google's own, implements `IChatClient`). **Chosen**:
  same shape as the Anthropic adapter, and the package the vendor maintains.
- *Community SDK* (`Google_GenerativeAI.Microsoft`): dropped, rule 11 prefers the vendor's.

**Decided with the owner.** Native adapter; documentation warns that on the free tier Google may
use prompts and answers to improve its products, with human reviewers, so the free tier should not
receive a real résumé. No warning on the screen.

**Constraints.** CLAUDE.md security rules 1, 9, 10, 11; no test calls Google; CI needs no key.

**Left to the builder.** Exact SDK calls, following the compiler; test fixtures following the
documented `generateContent` response.
