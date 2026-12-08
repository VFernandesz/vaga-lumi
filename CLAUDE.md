# CLAUDE.md — Vaga.Lumi

Guidance for Claude Code in this repository. Read `docs/PLAN.md` for the full plan before starting a new phase.

## What this is

Vaga.Lumi is a self-hosted job-search copilot. It syncs remote developer jobs from the Rebase Jobs API,
scores each job against the user's profile (explainable score, used to sort and filter — never to hide jobs),
tracks applications in a kanban pipeline and generates a tailored resume per job.
"Lumi" is the set of LLM-powered actions (fixed actions with structured output, not an open chat).

The repository is **public**. Treat every change as if it will be read by a security reviewer.

## Language

- Code, identifiers, commits, PR titles and repo docs: **English**.
- The README is bilingual and is the project's front door: `README.md` is Brazilian Portuguese,
  `README.en.md` is its English counterpart. **A change to one requires the same change to the
  other, in the same PR.** Two READMEs that drift are worse than one.
- `docs/PLAN.md` is Portuguese. `docs/ARCHITECTURE.md` and the ADRs are English.
- The owner may talk to you in Brazilian Portuguese; answer in Portuguese.

## Stack

- Back-end: .NET 10, ASP.NET Core, EF Core (PostgreSQL / Npgsql), FluentValidation, Polly, Serilog
- Background jobs: Worker Service (Hangfire with PostgreSQL storage if scheduling needs grow)
- LLM: `Microsoft.Extensions.AI` (`IChatClient`), provider chosen by configuration (`Llm__Provider`)
- Markdown: Markdig, to parse the advert for the sanitiser (`docs/adr/0013`)
- PDF: QuestPDF (no headless browser)
- Front-end: Next.js (App Router), TypeScript strict, TanStack Query, shadcn/ui, Tailwind
- Local environment: Docker Compose. No cloud in the current scope.

## Layout (target)

```
src/
  Vaga.Lumi.Domain/          entities, value objects, domain rules — no external dependencies
  Vaga.Lumi.Application/     use cases, ports (interfaces), DTOs
  Vaga.Lumi.Infrastructure/  EF Core, Rebase client, file storage, LLM adapters
  Vaga.Lumi.Api/             ASP.NET Core API (BFF: cookie session)
  Vaga.Lumi.Worker/          sync and generation jobs
tests/
  Vaga.Lumi.UnitTests/
  Vaga.Lumi.IntegrationTests/   Testcontainers (PostgreSQL) + WireMock (Rebase)
  Vaga.Lumi.ArchitectureTests/  NetArchTest
web/                          Next.js app
docs/                         PLAN.md, adr/
```

Dependency rule: Domain ← Application ← Infrastructure / Api / Worker. Domain never references Infrastructure.

## Commands

```
dotnet tool restore             # dotnet-ef is a local tool, pinned in dotnet-tools.json
dotnet restore --locked-mode    # lockfiles are committed; CI must restore in locked mode
dotnet build                    # warnings are errors
dotnet test                     # xUnit v3 on Microsoft.Testing.Platform; needs Docker (Testcontainers)
dotnet format --verify-no-changes
docker compose up -d            # api, worker, web, db
cd web && npm ci && npm run lint && npm run typecheck && npm test && npm run build
```

Migrations, which live in `src/Vaga.Lumi.Infrastructure/Persistence/Migrations`:

```
dotnet ef migrations add <Name> --project src/Vaga.Lumi.Infrastructure --output-dir Persistence/Migrations
dotnet ef database update --project src/Vaga.Lumi.Infrastructure --connection "<connection string>"
```

Adding a migration needs no database and no configuration: `AppDbContextFactory` supplies a
design-time context. Applying one is a separate step and never happens at application start-up —
two instances starting together would race for the same migration.

Run `dotnet format` after generating a migration: EF Core emits CRLF and a UTF-8 BOM, which the
`.editorconfig` rejects. The style rules are relaxed for `**/Persistence/Migrations/*.cs`, since
holding generated code to them would mean hand-editing every migration away from its snapshot.

Update this section when commands change.

## Security rules (non-negotiable)

1. **No secrets in the repo.** Only `.env.example` with placeholders. Real values go in `.env` or `dotnet user-secrets`.
   Never read `.env` files. Never print, log or echo secrets.
2. **Third-party tokens** (Rebase) are encrypted at rest (ASP.NET Data Protection), write-only in the API,
   never returned in responses, never logged. A screen may be told whether one is stored and when it last
   worked, never the value or a prefix of it. Storing, replacing and removing one is recorded in `AuditLog`,
   staged into the same transaction as the change so there is no change without a trace (`docs/adr/0008`).
3. **Every personal entity is scoped by `UserId`** through an EF Core global query filter.
   Any new personal entity needs a test proving user A cannot read or change user B's data.
4. **Explicit DTOs** for input and output. Never bind or return EF entities directly.
5. **Validate all input** (FluentValidation) with size limits. Paginate with a maximum page size.
6. **Auth**: GitHub OAuth, server-side cookie session (`HttpOnly`, `Secure`, `SameSite=Lax`), antiforgery on
   state-changing requests, allow-list of e-mails. The front-end never handles tokens; nothing in `localStorage`.
   Two traps, both found the hard way (`docs/adr/0007`): minimal APIs validate antiforgery only for form
   posts, so a JSON endpoint needs an explicit filter — `UseAntiforgery` alone enforces nothing; and the
   antiforgery cookie must be `SecurePolicy.SameAsRequest`, because `Always` makes the antiforgery system
   throw over plain HTTP, which is what the project ships (`docs/adr/0005`). Only verified e-mails count,
   and sessions are rows in `UserSessions` so that logout invalidates on the server.
7. **External content is untrusted**: Rebase data and job descriptions are validated and the Markdown is sanitized
   before rendering. Never use `dangerouslySetInnerHTML`.
8. **No server-side fetching of user-supplied URLs** (SSRF). External job links are sent to Rebase, not fetched.
9. **LLM**: job text goes into prompts as delimited data, never as instructions; output must match a JSON schema;
   no tools for the model unless explicitly designed; no secrets or tokens in prompts; per-user rate limit and cost cap.
10. **Logs**: Serilog with masking for tokens, cookies, `Authorization` headers and e-mails. Errors as
    `ProblemDetails`, no stack traces outside Development.
11. **Dependencies**: prefer well-maintained packages; do not add a dependency without saying why.
12. **Containers**: non-root, chiseled .NET images where possible; only `web` and `api` expose ports, bound to `127.0.0.1`.

If a request conflicts with these rules, stop and say so instead of working around them.

## How to work

- One task per branch and per PR (`feat/...`, `fix/...`, `chore/...`). Small, reviewable diffs.
- Start non-trivial tasks with a short plan; wait for approval before large changes.
- **Opening the PR is the last step; GitHub merges it.** `.github/workflows/auto-merge.yml` queues
  the owner's pull requests for auto-merge, so a green one lands unattended (`docs/adr/0017`). Never
  merge by hand and never relax a gate to make a merge happen: branch protection — six checks, every
  review thread resolved, a linear history — is now the only thing between a branch and `main`. A
  stalled merge is a thread to resolve or a branch to rebase, not an obstacle to remove. Watch CI
  after pushing and report what it said.
- Write tests with the code. Business rules (scoring, sync, pipeline) need unit tests; integrations need
  integration tests. Do not mark a task done with failing or skipped tests.
- Record architecture decisions as short ADRs in `docs/adr/NNNN-title.md`.
- Conventional Commits (`feat:`, `fix:`, `test:`, `docs:`, `chore:`, `refactor:`).
- Explain non-obvious code in the PR description, not in long comments.

## Rebase Jobs API (reference)

- Base: `https://rebasedev.com.br/api/v1` — OpenAPI at `/api/v1/openapi.json`; guide at `https://rebasedev.com.br/jobs/llms.txt`
- Auth: `Authorization: Bearer <personal token>`; limit 60 calls/min per account (`X-RateLimit-Remaining`)
- Main endpoints: `/meta` (no token), `/agent/jobs`, `/jobs/{slug}`, `/companies`, `/eu/vagas`, `/eu/ocultas`, `/eu/externas`, `/eu/skills`
- `/meta` needs no token, so it cannot validate one — it answers 200 for any string and for none.
  Token validation uses `/eu/skills`. There is no introspection endpoint. See `docs/adr/0006`.
- 401 means a bad token; 403 means a valid token on an account without catalogue access, which a new
  token does not fix. Never treat them alike.
- Catalog refreshes at 06:00 and 18:00 (America/Sao_Paulo). Never republish the catalog; each instance uses its own token.
