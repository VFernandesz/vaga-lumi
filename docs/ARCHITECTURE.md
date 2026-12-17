# Architecture

How Vaga.Lumi is put together, and what is actually built so far. For the product plan and the
roadmap, see [PLAN.md](PLAN.md); for the reasoning behind these choices, the ADRs in [adr/](adr);
for the vocabulary used throughout, [GLOSSARY.md](GLOSSARY.md) *(in Portuguese)*.

> **Status.** Phase 0 is complete and phase 1 is under way: there is a `DbContext`, migrations, a
> readiness probe that really consults PostgreSQL, and per-user scoping proven by BOLA tests.
> Authentication itself does not exist yet, so `ICurrentUser` yields nothing and every personal
> query returns empty. The business logic — scoring, catalog sync, the pipeline, resume
> generation — does not exist either. Anything planned is marked as such.

## The dependency rule

One rule holds the solution together: **dependencies point inward, never outward**.

```mermaid
flowchart TD
    subgraph entry ["Entry points"]
        direction LR
        Api["Vaga.Lumi.Api<br/>ASP.NET Core · BFF<br/>HTTP, cookies, DTOs"]
        Worker["Vaga.Lumi.Worker<br/>Worker Service<br/>scheduled jobs"]
    end

    Infra["Vaga.Lumi.Infrastructure<br/>EF Core · Rebase client · LLM adapters · file storage<br/>implements the ports"]
    App["Vaga.Lumi.Application<br/>use cases · ports (interfaces) · DTOs<br/>declares what it needs"]
    Domain["Vaga.Lumi.Domain<br/>entities · value objects · domain rules<br/>zero dependencies, by design"]

    Api --> App
    Api --> Infra
    Worker --> App
    Worker --> Infra
    Infra --> App
    App --> Domain

    classDef layer fill:#eef2ff,stroke:#4338ca,stroke-width:1px,color:#1e1b4b
    classDef core fill:#ecfdf5,stroke:#047857,stroke-width:2px,color:#064e3b
    class Api,Worker,Infra,App layer
    class Domain core
```

`Vaga.Lumi.Domain` has no project references and no package references at all — its `.csproj` is
deliberately empty. That is what makes the scoring and pipeline rules testable without a database,
an HTTP server or the Rebase API.

Infrastructure depends on Application, not the other way around. Application declares a port
(an interface it needs); Infrastructure implements it. So the dependency on an external service
always points inward through an interface, and replacing the Rebase client, the storage backend or
the LLM provider never reaches the domain.

**What is forbidden:** `Domain → anything`, `Application → Infrastructure`, `Infrastructure → Api`
or `Worker`, and `Api ↔ Worker`.

### The rule is enforced, not trusted

[`tests/Vaga.Lumi.ArchitectureTests`](../tests/Vaga.Lumi.ArchitectureTests) asserts every arrow
above with NetArchTest, and CI fails on a violation naming the offending type. A separate guard
keeps `Microsoft.EntityFrameworkCore`, `Microsoft.AspNetCore` and `Npgsql` out of the domain —
in place *before* those packages enter the solution.

Two mechanisms, different reach: MSBuild catches `Domain → Infrastructure` even earlier, because it
closes a project cycle. The tests cover what MSBuild cannot see, such as `Api → Worker`.

## What each project holds

| Project | Today | Planned |
| --- | --- | --- |
| `Vaga.Lumi.Domain` | `User`, `UserSession`, `ProviderCredential`, `ProviderToken`, `AuditLog`, `Job`, `SyncRun`, `CatalogJob`, `Profile`, `ProfileSkill`, `SkillKey`, `SkillVocabulary`, `IUserOwned`, `JobScorer`, `MatchScore`, `JobMatch`, `JobInterest`, `JobInterestEvent`, `PipelineStage`, `PipelineOutcome`, `ResumeVersion`, `ResumeDocument`, `YearMonth`, `ResumeTailor`, `TailoredResume`, `BulletIds`, `BulletRewriteCheck` | — |
| `Vaga.Lumi.Application` | the ports (`ICurrentUser`, `IRebaseCatalog`, `ICatalogSource`, `ISyncLock`, `ICatalogSyncTargets`, `IMarkdownSanitizer`, `IProfileStore`, `IJobMatchStore`, `IJobListStore`, `IJobDetailStore`, `IJobInterestStore`, `IInterestOutbox`, `IInterestPublisher`, `IRebaseInterests`, `IPipelineStore`, `IResumeStore`, `ITailoredResumeStore`, `ITailoringBacklog`, `IResumeRenderer`, `IFileStorage`, `IBulletRewriter`, …), the `CatalogSynchronizer`, `JobMatcher`, `JobReader`, `InterestDispatcher` and `TailoringDispatcher` use cases, the `PipelineBoard` read model, `SyncSchedule`, `InterestDeliveryPolicy`, `TailoringPolicy` and `LlmPolicy`, the rewording prompt, its paste-ready form with a fingerprint (`ManualPrompt`) and its answer parser | more use cases, DTOs, FluentValidation validators |
| `Vaga.Lumi.Infrastructure` | `AppDbContext` with `UserId` scoping, sixteen migrations, the masking log set-up, the Rebase clients with Polly and the shared call budget, the catalogue, profile, match, job list, job detail, job interest, pipeline, résumé, tailored résumé and outbox stores, the scheduled sync, the hidden-job delivery pass and the tailoring pass with their advisory locks, the recalculation that follows a round, the advert sanitiser, the QuestPDF renderer, `LocalFileStorage`, the `IChatClient` factory for Ollama, OpenAI, Anthropic and Gemini and the rewriter on top of it | |
| `Vaga.Lumi.Api` | GitHub OAuth with a server-side session, antiforgery, `/me/credentials/rebase`, `/me/profile`, `/me/resume`, `/jobs`, `/jobs/{slug}`, the four decision routes, `/jobs/{slug}/stage`, `/jobs/{slug}/events`, `/pipeline`, `/jobs/{slug}/tailored-resumes`, `/jobs/{slug}/tailored-resumes/prompt`, `/tailored-resumes/{id}` and its PDF, rate limiting on login and on tailoring, the token budget on model tailoring, health probes, `ProblemDetails`, forwarded headers, OpenAPI | — |
| `Vaga.Lumi.Worker` | host that composes the infrastructure, the twice-daily catalogue sync with the recalculation after it, the poll that forwards hidden jobs to the provider, and the poll that draws tailored résumés, by rules, reworded by the configured model, or reworded by an answer the person pasted | — |
| `tests/…UnitTests` | domain entities, `ProviderToken`, the catalogue query and result types, the sync schedule, the skill vocabulary, the profile, the match score and the recalculation, `JobInterest` with its stage, history and delivery state, `JobReader`, the delivery backoff and dispatcher, the résumé document and its versions, the tailoring rules, the bullet ids and the rewrite check, the prompt, the answer parser and the token policy, the tailoring dispatcher and its policy | — |
| `tests/…IntegrationTests` | health probes, auth, user scoping and BOLA against PostgreSQL via Testcontainers, the Rebase clients and whole sync rounds against WireMock | grows with the endpoints |
| `tests/…ArchitectureTests` | 6 layer rules | grows with the layers |
| `web/` | App Router shell, server-side health call, CSP nonce, the settings and profile screens, the job list with its filters, the job page with the sanitised advert and its process history, the save/stage/hide controls, the pipeline board, the résumé editor with its version list, and the tailored résumés on the job page | drag and drop, shadcn/ui |

## Runtime topology

What `docker compose up -d` actually starts, and — more importantly — what is reachable from where.

```mermaid
flowchart LR
    Browser(["Browser"])
    Rebase(["Rebase Jobs API<br/>external"])
    Llm(["LLM provider<br/>external, optional"])

    subgraph host ["Host machine"]
        subgraph net ["compose network — not reachable from outside"]
            Api["api<br/>:8080"]
            Worker["worker<br/>no ports"]
            Db[("db<br/>PostgreSQL 18")]
            Web["web<br/>Next.js · :3000"]
        end
        subgraph llmnet ["llm network — internal, no route out"]
            Ollama["ollama<br/>profile ollama · no ports"]
        end
    end

    Browser -->|"127.0.0.1:3000"| Web
    Browser -.->|"127.0.0.1:8080<br/>development only"| Api
    Web -->|"/api/* forwarded<br/>server-side"| Api
    Api --> Db
    Worker --> Db
    Worker --> Rebase
    Worker -.->|"optional, by configuration"| Llm
    Worker -.->|"profile ollama"| Ollama

    classDef svc fill:#eef2ff,stroke:#4338ca,stroke-width:1px,color:#1e1b4b
    classDef data fill:#fff7ed,stroke:#c2410c,stroke-width:1px,color:#431407
    classDef ext fill:#f1f5f9,stroke:#475569,stroke-width:1px,color:#0f172a
    class Api,Worker,Web,Ollama svc
    class Db data
    class Browser,Rebase,Llm ext
```

Four properties this diagram is really about, all verified by the `Container images` job in CI:

- **`db` publishes no port.** It is reachable from the compose network and nowhere else. CI fails if
  that port ever appears on the host.
- **`api` publishes `8080` bound to `127.0.0.1`**, not to every interface on the machine.
- **`web` publishes `3000`, also bound to `127.0.0.1`.** It is the only service a browser touches.
- **`worker` publishes nothing.** It only reaches out.

`worker` mounts the same `dpkeys` volume as `api`, at the same path. That is not duplication for
convenience: the worker decrypts the Rebase token the API encrypted, and Data Protection cannot read
a payload written by another key ring. Leaving the setting out stops the worker at start-up rather
than producing a sync that mysteriously finds no credential.

Both also mount a `files` volume at `/files`, for the tailored résumé PDFs: the worker writes them and
the API serves them to their owner. Either may start first, and Docker seeds a fresh volume from the
image of whichever does, so both images carry `/files` owned by the non-root user
([adr/0025](adr/0025-tailored-resume-by-rules.md)).

Both .NET services run from chiseled images — no shell, no package manager — as a non-root user
(`uid 1654`), with a read-only root filesystem and every Linux capability dropped. `web` runs the
Next.js standalone output as `node` (`uid 1000`) under the same restrictions; its only writable
paths are `/tmp` and the `.next/cache` tmpfs that Next.js needs at runtime.

`docker compose --profile ollama up` adds a local model. The server, `ollama`, runs as `uid 10001`
with every capability dropped and a read-only root filesystem, publishes no port, and sits only on
`llm`, an `internal` network: the worker reaches it, and it reaches nothing outside the host. Two
one-shot services come before it. `ollama-volume` is the only root step: with `CAP_CHOWN` alone and
no network, it hands the new models volume to `uid 10001`. `ollama-pull` downloads `LLM_MODEL` over
a separate `egress` network, and skips the download when the model is already there, so later starts
need no internet. `compose.gpu.yaml` reserves NVIDIA GPUs for the server; it is a separate file
because the reservation fails on a machine without one. CI checks these properties on the resolved
Compose model rather than by starting the profile, since the model weighs gigabytes.

The browser never talks to the Rebase API or to an LLM provider, and it reaches one origin only —
`web`. Requests under `/api/*` are forwarded to `api` inside the compose network, so there is no
second origin and no CORS; `api`'s published port is a development convenience, not part of the
browser's path ([adr/0004](adr/0004-session-shape-and-single-origin.md)). Secrets stay on the
server side: that is the whole point of the BFF shape.
`API_BASE_URL` is deliberately not a `NEXT_PUBLIC_*` variable — that prefix would inline the
API's address into the browser bundle. `web/src/lib/api.ts` is the only module that calls the API,
and it maps the response onto a closed set of values, so a surprising payload never reaches the
page. Every response carries a per-request CSP nonce with `strict-dynamic`, set in
`web/src/proxy.ts`; the `Container images` job asserts the header and the nonce are really there.

## Health probes

Two endpoints with different questions, which is why the probe that existed in phase 0 was removed
rather than kept:

| Endpoint | Question | Checks | Fails with |
| --- | --- | --- | --- |
| `/health/live` | Is the process up and serving? | none, deliberately | — |
| `/health/ready` | Can it serve traffic? | PostgreSQL, via `AddDbContextCheck` | 503 |

The separation is enforced in code, not by convention. Readiness selects checks tagged `ready`;
liveness uses a predicate that matches nothing, so registering a check cannot quietly turn the
liveness probe into a second readiness probe. The earlier `/health/ready` had no checks registered
and therefore answered `Healthy` with the database down — a probe that lies is worse than no probe,
and an integration test now asserts the 503 so it cannot regress.

Migrations are not applied at start-up. They are a separate step, because two instances starting
together would race for the same migration. `AddInfrastructure` does refuse to start without a
connection string: a service that boots without a database only moves the error to the first request.

## Sessions

Login is GitHub OAuth 2.0, and the session is a cookie that carries **only a session key**. The
ticket itself lives in `UserSessions`, encrypted. That shape exists for one reason: signing out has
to take effect on the server. With the framework's default the cookie *is* the session, so
`SignOutAsync` asks the browser to drop it and a copied cookie keeps working until it expires.

| Piece | Where it is | Note |
| --- | --- | --- |
| Session key | `HttpOnly`, `Secure`, `SameSite=Lax` cookie | 32 random bytes, base64url |
| Ticket (claims) | `UserSessions.ProtectedTicket` | Data Protection, its own purpose |
| Identity in the ticket | local user id + verified e-mail | nothing GitHub said survives |

`UserSessions` is the one personal table with no query filter, and it cannot have one: it is read in
order to discover who the caller is. What replaces the filter is the key — unguessable, never
derived from the user — plus expiry enforced on every read rather than only by a cleanup job. The
exemption from the model rule is a named list inside the test that enforces it, so a second one
would have to be written down.

The local account is keyed on the **verified e-mail**, not on GitHub's account id, because the
allow-list is a list of addresses. Unverified addresses are filtered out before the allow-list is
consulted, so an unverified match can never be why somebody gets in.

Antiforgery is an explicit endpoint filter, not just `UseAntiforgery`: minimal APIs validate
automatically only for form posts, so on a JSON API the middleware alone would sit in the pipeline
and enforce nothing. [adr/0007](adr/0007-github-login-and-server-side-sessions.md) records the
decisions, including a cost of the no-TLS choice that [adr/0005](adr/0005-no-local-tls.md) missed.

## Per-user scoping

Security rule 3 requires every personal entity to be scoped by `UserId`. That is enforced on both
sides of the context, because a read filter alone is half a control:

| Side | Mechanism | With no current user |
| --- | --- | --- |
| Reads | global query filter on every `IUserOwned` entity | matches nothing |
| Writes | ownership check in `SaveChanges` / `SaveChangesAsync` | refuses |

Protection is opted into by implementing `IUserOwned`, not by a naming convention, and two tests
walk the model in both directions: one asserts every entity implementing the interface really
carries a filter, the other asserts every entity with a `UserId` property really implements the
interface. A new personal entity that forgets either half fails CI. `User` is excluded on purpose —
it is the identity the filter compares against, so filtering it by itself would be circular.

Queries return emptiness rather than a refusal. For a user who does not own the row, the row does
not exist, so the API can answer 404 without the id becoming an oracle for enumeration.

### The part that would leak silently

EF Core caches the model once per context type. A filter that *captured* the current user's id would
therefore serve the first user's id to every request after it: the single-user test passes, the
obvious BOLA test passes, and the second user reads the first user's rows. So `AppDbContext` exposes
`CurrentUserId` as an instance property and the filter expression is rooted at the context instance,
which EF substitutes per execution.

This was verified by sabotage rather than by reading the documentation. Replacing the property
access with a baked constant compiles cleanly, leaves `AUser_CannotSeeAnotherUsersCredential`
**passing**, and is caught only by `TheFilter_RereadsTheCurrentUser_PerQuery`, which queries as one
user, then the other, then the first again.

## Where secrets live

| Secret | Where it lives | Never |
| --- | --- | --- |
| Rebase personal token | encrypted at rest in PostgreSQL (ASP.NET Data Protection) | returned by the API, logged, or in the repo |
| LLM API key | server configuration (`.env` / `dotnet user-secrets`) | sent to the browser, asked for in the UI |
| OAuth client secret | server configuration | in the repo |
| Session | `HttpOnly`, `Secure`, `SameSite=Lax` cookie | in `localStorage` |

The repository contains `.env.example` with placeholders and nothing else. Three layers guard this:
gitleaks as a pre-commit hook, gitleaks again in CI (the hook only runs in clones that enabled it),
and GitHub secret scanning with push protection.

### The Rebase token

The only secret the application stores on a user's behalf, so it is the one with a mechanism rather
than a rule. It is proven against the provider before it is encrypted, encrypted before it is
written, and there is no code path that reads it back out to a caller: `IProviderCredentialStore`
has no method that returns a token or a ciphertext, which is the control — an interface that cannot
express "give me the token" cannot be talked into it. What a screen can ask for is the timestamp of
the last successful validation.

The plaintext is carried in `ProviderToken`, whose `ToString` returns `***`. Masking in the logger
is still required; this is the half that does not depend on remembering to configure it, since
interpolating the token into a message yields the mask and reading the real value takes an explicit
`Reveal()` call that shows up in a diff.

Keys live in the `dpkeys` volume, not in the image and not in the database — storing them next to
the rows they protect would make the encryption decorative. The scope of the protection and the two
silent failures that shaped the setup are in
[adr/0006](adr/0006-third-party-tokens-at-rest.md); the short version is that the tokens are
protected against a leaked database and not against a compromised host.

## Build and verification

```mermaid
flowchart LR
    Dev["commit"] --> Hook["gitleaks<br/>pre-commit"]
    Hook --> PR["pull request"]
    PR --> B1["build · test · format<br/>.NET"]
    PR --> B2["lint · typecheck · test · build<br/>web"]
    PR --> B3["gitleaks"]
    PR --> B4["CodeQL<br/>csharp · javascript-typescript"]
    PR --> B5["container images<br/>build · boot · probe"]
    B1 --> Main["main<br/>protected, linear"]
    B2 --> Main
    B3 --> Main
    B4 --> Main
    B5 --> Main

    classDef step fill:#eef2ff,stroke:#4338ca,stroke-width:1px,color:#1e1b4b
    classDef gate fill:#ecfdf5,stroke:#047857,stroke-width:2px,color:#064e3b
    class Dev,Hook,PR,B1,B2,B3,B4,B5 step
    class Main gate
```

`main` requires a pull request, a branch up to date with it, linear history, and six green status
checks. Five workflow jobs produce them: CodeQL contributes two contexts, one per language.
Force pushes and deletions are blocked. See [adr/0002](adr/0002-build-and-dependency-conventions.md)
for the build conventions these checks enforce.

The `web` job runs `npm ci`, which installs strictly from `package-lock.json` and fails when the
lockfile and `package.json` disagree — the npm counterpart of `dotnet restore --locked-mode`. It
also runs `npm audit --audit-level=low`, matching the `NuGetAudit` threshold on the .NET side.

## Logging

Serilog in both hosts, from one shared set-up, so the two cannot drift. Compact JSON outside
Development and readable one-liners inside it, and both go through the same formatter — neither
environment is the one where masking happens not to apply.

Masking lives in an `ITextFormatter` that wraps another one. A sink writes through a formatter, so
a formatter is the single point every event crosses before leaving the process: by then the message,
every property, the exception and its stack are all text, and one rule set covers them. Two
families of rule, failing differently. *Patterns* catch shapes — e-mail, `Bearer …`, a Rebase
`rbj_` token, a Data Protection payload, this application's cookies, `Password=` in a connection
string — including values from a dependency nobody anticipated. *Literals* are exact values read
from configuration at start-up, the OAuth client secret and the database password, which have no
shape a pattern could match.

Levels come from the `Serilog` configuration section; the sink and the formatter do not, so an
unmasked sink is not one JSON key away. The request log is an inclusion list — method, path, status,
duration — with no place to put a header or a query string.

Masking is the second line. The first is not logging the value: `ProviderToken.ToString` returns
the marker, a destructuring policy refuses whole objects of sensitive types, and the Rebase probe's
`[LoggerMessage]` templates take no string parameters. See
[adr/0009](adr/0009-logging-and-masking.md).

## Not here yet

Nothing below exists in the repository today:

- delivery of the pipeline *history*: the stage and the hiding go to the provider, the notes do not

Both constraints that were open for phase 1 are settled. The read-only root filesystem needs a
writable volume for the Data Protection key ring, and `api` now mounts one; leaving it out does not
fail, it silently falls back to an in-memory key ring, which is why `AddInfrastructure` refuses to
start without the setting ([adr/0006](adr/0006-third-party-tokens-at-rest.md)). The HTTPS question
is settled too — [adr/0005](adr/0005-no-local-tls.md) records why there is no TLS locally and what
that costs, including one consequence it missed, now recorded in
[adr/0007](adr/0007-github-login-and-server-side-sessions.md).

## The Rebase catalogue client

Two typed clients talk to the Rebase API: the token probe from phase 1 and the catalogue client that
reads `GET /agent/jobs`. They share one thing that is not an `HttpClient` — `RebaseCallBudget`, a
singleton that knows the account is allowed 60 calls a minute. A limiter owned by either client
would let the pair spend 120, and the same account is also used from the Rebase panel by the person
sitting in front of it.

The budget paces calls with a token bucket and corrects that local guess with what the provider
reports: a 429, or an `X-RateLimit-Remaining` at or below a floor, closes a gate until the window
resets. When a hold is longer than a call is allowed to wait, the call is refused locally and the
caller is told how long to wait, rather than a worker being parked for the window.

Only the catalogue client has a resilience pipeline — total timeout, retry, circuit breaker,
per-attempt timeout. Retries cover 5xx and transport failures only; 429, 401, 403 and 422 are not
retried, for reasons recorded in [adr/0010](adr/0010-the-rebase-catalogue-client.md). The budget
handler sits inside the pipeline, so a retry costs a call, which is what the provider counts.

Nothing above `Vaga.Lumi.Infrastructure` sees the provider's JSON. The wire contracts mirror it
exactly — snake_case, Portuguese field names, timestamps as strings — and `RebaseJobMapper` is the
only crossing into `Vaga.Lumi.Application.Rebase`. The mapper treats the payload as untrusted:
strings bounded, lists capped and de-duplicated, enumerations falling back instead of throwing, URLs
kept only when absolute `http` or `https`, and the response body read under a size ceiling. It never
throws on bad data; it counts what it refused, and a non-zero count is logged as the first sign of a
contract change.

One distinction is load-bearing. There is no "empty page": a body that cannot be read is an
unexpected response, never zero jobs. The sync closes every job it did not see in a round, so the
two must never arrive as the same value.

## The local catalogue and a sync round

`Job` is the local copy of the provider's catalogue, keyed on the slug, and `SyncRun` is one row per
round. Neither is personal and neither is behind the global query filter: the same job has the same
slug for everyone. What is personal is what a user does about a job, and each of those arrives later
as its own entity with an owner. The catalogue's report of whether the fetching account hid a job is
deliberately not stored — on a shared row, one user's choice would be everyone's.

A round reads the catalogue page by page, upserts by slug, and only then closes what the provider no
longer lists. "Only then" is the design: closing is the destructive half of a sync, and the sweep
refuses to conclude anything from a partial read. A page that comes back with no usable jobs while
the provider still claims there are more does not add up — a page of fifty entries the mapper
refused looks exactly like the end of the catalogue — so the round stops and records why, closing
nothing. An empty page the provider agrees is the whole story is a genuinely empty catalogue, and
closing everything is then correct.

Every page of a round is stamped with the round's start time rather than the moment of its own
write, which makes closing an exact comparison instead of a race against a clock ticking mid-round.
`Job.Refresh` reports whether anything the catalogue owns actually changed, which is what makes
"running twice changes nothing" observable rather than merely claimed.

The sync needs the Rebase token, which is the pressure most likely to break security rule 2. The
port the use case depends on, `ICatalogSource`, therefore takes no token: its implementation finds
the current user's credential through the global query filter, decrypts it, calls the catalogue
client and lets the plaintext go out of scope. A use case cannot be handed a token by an interface
that cannot express one. See [adr/0011](adr/0011-the-local-catalogue-and-the-sync-round.md).

## Scheduling a sync round

The worker waits for the next slot, takes a lock, and runs one round. The slots are `HH:mm` times in
UTC — `09:15` and `21:15` by default, which are 06:15 and 18:15 in São Paulo, a quarter of an hour
after the provider refreshes. UTC rather than a named zone because
`TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")` throws under `InvariantGlobalization`,
which is how every project here builds: the zone works in the container and fails on the machine the
code is written on. `SyncSchedule` is a pure function of the clock and that list, so the arithmetic
is a unit test and the service around it is a wait and a call.

A background round has no request to read an identity from, and `AddInfrastructure` registers no
`ICurrentUser` on purpose. The worker supplies its own: it opens a scope per user, declares whose
data that scope is for, and everything inside behaves as it does for a request — the same filter,
the same credential lookup, the same guard on writes. The identity can be declared once per scope,
because the context in it has already resolved its filter. `AddCatalogSync` refuses to run in a host
that already has an `ICurrentUser`, since registering both would silently scope the API's requests
to whatever a background scope last declared.

Learning which users to open a scope for is the one query in the solution that calls
`IgnoreQueryFilters()` on a personal table. It projects `UserId` alone — no ciphertext, no key
version, no row — and those ids are used only to open scopes where the filter applies again.

One round per pass, not one per account: the catalogue is the provider's, so a second round would
re-read the same pages for the same rows. The remaining credentials are tried only when a round
fails, which is what keeps a revoked token from leaving the catalogue stale. Two instances are kept
apart by a PostgreSQL advisory lock on its own connection, taken with `pg_try_advisory_lock` and
never waited for — the instance holding it is doing the same work. See
[adr/0012](adr/0012-scheduling-the-sync-round.md).

## Sanitising an advert

A job advert is Markdown somebody else wrote, and Markdown is not a safe subset of HTML: CommonMark
allows raw HTML inline and in blocks, so `<script>` and an `<img onerror>` are both valid in it. It
is also the largest piece of untrusted text here — up to 200 000 characters per job — and the only
one meant to be rendered rather than compared or counted.

It is stored exactly as the provider sent it and sanitised on the way out. A stored value is only as
trustworthy as the sanitiser that was current the day it was written, and sanitising on the way in
would mean a fix could never reach the rows already here.

`MarkdownSanitizer` parses the advert with Markdig, walks the tree, and writes what is left back out
as Markdown. The output is **rebuilt from the parse tree**, not edited in the original text, so
nothing the parser failed to recognise as a node can appear in the result — which is the whole
reason not to do this with a regular expression. Raw HTML goes, as do links and images whose URL is
not an absolute `http`, `https` or `mailto` one; a refused link keeps its text and loses its
destination. Relative URLs are refused too, because a relative URL in an advert resolves against
*this* application's origin.

Markdown in and Markdown out, never HTML: the front-end renders with `react-markdown`, and handing
it HTML would force the one API this project forbids. That front-end layer is the second of two, and
arrives with the job screens — so the sanitiser has no caller yet, and a test resolves it from the
real container so a registration that never worked cannot wait until then to be noticed. See
[adr/0013](adr/0013-sanitising-the-advert-markdown.md).

## The profile and one skill vocabulary

Scoring compares two sides that spell things differently. A job's skills arrive from the provider as
free text; a profile's are typed by hand. `SkillKey` is the canonical identity both are reduced to,
and `SkillVocabulary` produces one in two steps: a fold that needs no table (trimmed, lower cased,
accents dropped, whitespace collapsed), then a curated synonym table that makes `.NET Core` and
`dotnet` one skill. A skill the table does not know keeps its folded form, so it still matches itself
across case and accents — it simply gains no synonyms.

The fold keeps punctuation on purpose. Stripping it turns `C#`, `C++` and `C` into one key, so a rule
meant to improve recall produces three wrong answers invisibly. The table is where spellings are
united, and it errs towards recall only where the merge is beyond doubt: AngularJS is not Angular,
and nothing makes Java and JavaScript the same skill. Tests assert those separations.

| Concern | Where | Note |
| --- | --- | --- |
| Canonical identity | `SkillKey` | a type, so comparing a raw spelling with a canonical one does not compile |
| Fold and synonyms | `SkillVocabulary` | a static table in the domain; a duplicated alias throws at first use |
| A claimed skill | `ProfileSkill` | canonical key, display name, weight 1–5, optional years |
| The aggregate | `Profile` | one row per user, `IUserOwned`, replaced whole |
| Persistence | `ProfileStore` | skills in one `jsonb` column; a no-op save does not touch the row |
| HTTP | `GET`/`PUT /me/profile` | the whole profile both ways; `PUT` answers with what was stored |
| Screen | `/perfil` | one form, saved in one request; the response replaces what it shows |

`Profile.Replace` takes the whole profile and returns whether anything changed. The store writes only
when it did, which keeps `UpdatedAt` meaning "when the profile last changed" rather than "when it was
last submitted" — and in the next phase item, the same flag decides whether every score needs
recomputing. Two skills that normalise to one key are refused rather than merged, because merging
would have to pick one of the two weights.

`GET` answers 200 with an empty profile for somebody who has never saved one, rather than 404: both
mean "nothing filled in yet", and two shapes for one meaning is a second branch in every screen.
`PUT` answers with the stored profile rather than 204, because the server canonicalises what it was
sent — the response is where the caller learns that `postgres` is now `PostgreSQL`, and the screen
replaces what it shows with it.

Reasons and alternatives are in [adr/0014](adr/0014-the-profile-and-skill-normalisation.md).

## The match score

`JobScorer.Score(job, profile)` is a pure function in the domain: no clock, no database, no network.
Given the same job and profile it returns the same `MatchScore`, which is what makes it testable to
the exact number — and the reason it is tested that way is that a broken score does not throw. It
returns 73 and looks like a working system.

```
value = clamp(skills + seniority + contract, 0, 100)
skills = round(100 * Σ(importance × held weight) / Σ(importance × 5))
```

| Part | Range | Rule |
| --- | --- | --- |
| Skills | 0–100 | importance (core 3, listed 2, bonus 1) scaled by the profile's weight 1–5 |
| Seniority | +10 / −5 / −10 | distance between the enum values: same, one step, two or more |
| Contract | +5 / −10 / 0 | any overlap, no overlap, or either side silent |

The denominator is the strongest claim the profile *could* have made, so it does not move when a
skill is added to the profile. A skill listed at two importances counts once, at the strongest. The
division is `decimal` and rounds half away from zero, because the number is stored, compared and
recomputed.

Silence is not failure, in both directions. A job whose tags yield no readable skill scores 50 with
`SkillsUnknown = true`, so a screen can say "not measured" rather than present 50 as a measurement; a
single unreadable tag among readable ones is skipped rather than counted against the reader. A null
or empty profile scores 0 on skills — every job ties, and a tied list keeps the order it had instead
of inventing a preference.

`MatchScore` carries its parts, the matched and missing skills by name, and `AlgorithmVersion` from
`JobScorer.Version`. It hand-writes equality over the two lists, because a record compares
collections by reference: the recomputation decides whether to write by comparing a fresh score with
the stored one, and reference equality would rewrite every row on every round. The version is
asserted in the tests as a literal, not against the constant — compared against the constant the test
would pass whatever the constant said.

Reasons, the numbers' justifications and the rejected alternatives are in
[adr/0015](adr/0015-the-match-score.md).

## Storing a score, and keeping it current

A score is stored, not computed per request: the job list sorts and filters by it, and sorting on a
value computed in memory means reading every job to show twenty. The price is that a stored number
can fall behind the job or the profile it came from, so the design is mostly about catching up.

| Concern | Where | Note |
| --- | --- | --- |
| The stored score | `JobMatch` | personal, one row per user per job; parts as columns, the two skill lists as `jsonb` |
| Change detection | `JobMatch.Update` | returns whether anything moved, over the version, the parts and both lists |
| The walk | `JobMatcher` | reads the profile once, pages the catalogue by keyset, upserts each batch |
| Persistence | `JobMatchStore` | one read and one write per batch; nothing is saved when nothing changed |
| Indexes | `(UserId, JobId)` unique, `(UserId, Value DESC)` | one score per job; the floor filter the list applies |

`ComputedAt` means *when this score last changed*, not when it was last checked — the same reading
`Profile.UpdatedAt` has. `AlgorithmVersion` takes part in the comparison, so a change to
`JobScorer.Version` makes every stored row differ from its recomputation and the next pass rewrites
it; no migration has to go and find them.

The recalculation walks every job every time rather than working out which ones need it. Three things
invalidate a score — the job changed, the profile changed, the rule changed — and only the first is
visible in the catalogue.

Two triggers:

- **A successful sync round**, inside the lock it already holds, for everyone with a profile and not
  only the account whose token paid for the round: the catalogue is shared. A failure inside one
  user's recalculation is logged and swallowed per user, since the sync itself succeeded.
- **A profile save that changed something**, in the request. `IProfileStore.SaveAsync` reports
  whether anything changed — information `Profile.Replace` already produced. Left to the twice-daily
  sync, the list right after onboarding would be sorted by a profile that no longer exists.

Somebody with no profile has no rows: scoring against nothing is well defined and would store a
table of zeroes that says nothing an absent row does not.

Reasons and alternatives are in [adr/0016](adr/0016-storing-and-refreshing-the-match-score.md).

## The job list

`GET /jobs` is the first reader of either the catalogue or a score. `IJobListStore` joins `Jobs` to
`JobMatches` with a **left** join and projects flat `JobListing` records: a job with no score is
still a job, which is every job for somebody with no profile and any job that arrived since the last
recalculation. The score orders and filters a list; it is never allowed to hide one.

| Piece | Where | What it decides |
| --- | --- | --- |
| The query | `JobListQuery` | bounds: page size ≤ 50, page ≤ 1000, score 0–100 |
| The read | `JobListStore` | the left join, the filters, the order, one count and one page |
| The contract | `JobListRequest` / `JobWire` | the English query string, and which words are accepted |
| The screen | `web/src/app/vagas` | the Portuguese URL, the filter form, the cards |

The order is `coalesce(score, -1) desc`, `coalesce(published, min) desc`, `Job.Id`. Every key
coalesces instead of sorting a null, because PostgreSQL puts nulls first under `DESC` and an
unscored job at the top of the list is the opposite of the intent; a sentinel below every real value
says that in one key and without depending on the provider's null placement. The last key is unique
because offset paging over a non-deterministic order repeats one row and loses another; ties are the
normal case here, not the edge case.

`?skill=dotnet` searches a derived `Job.SkillKeys` column — the canonical keys of the three tag
lists, deduplicated — under a GIN index, not the provider's free-text tags, so the vocabulary from
[adr/0014](adr/0014-the-profile-and-skill-normalisation.md) is what a URL carries. `Job.Differs`
compares the derived column too, which is what makes the first sync round after the migration fill
it and report those jobs as updated.

Two asymmetries are deliberate. The API refuses a filter word it does not know, with the accepted
words in the `ProblemDetails`, because a machine reader must not be given a different answer than it
asked for; the screen drops it, shows the filter as unset, and opens, because a shared link with a
typo in it should still work. A word is matched against the enum's names and never parsed into it:
`?level=1` would otherwise filter by whichever member sits at that position, which makes the
numbering a public contract. And a failure to read the catalogue is never rendered as an empty
list — "nenhuma vaga" about a catalogue that could not be read is the one answer a job list must not
give.

Reasons and alternatives are in [adr/0018](adr/0018-the-job-list.md).

## The job page

`GET /jobs/{slug}` is the advert's only reader, and the first caller the sanitiser has had.

| Piece | Where | What it decides |
| --- | --- | --- |
| The read | `IJobDetailStore` / `JobDetailStore` | one row, left-joined to this reader's score |
| The sanitising | `JobReader` | the single place an advert is made safe, per request |
| The contract | `JobDetailResponse` | Markdown out, never HTML |
| The screen | `web/src/app/vagas/[slug]` | `react-markdown` + `rehype-sanitize`, and the arithmetic |

A separate port from `IJobListStore` on purpose: both read the same two tables for the same reader,
but one is a page of trimmed projections and the other is a single row carrying up to 200 kB of
Markdown. Keeping them apart is what keeps the advert out of the list by construction.

The advert leaves the store exactly as the provider wrote it — sanitising on the way out is what
[adr/0013](adr/0013-sanitising-the-advert-markdown.md) decided, so that a fix to the sanitiser
reaches rows already in the table — and `JobReader` is the one place that performs it. Its unit
tests exist to prove the sanitiser is *reached*, which is a failure every other assertion about the
page would survive.

The screen sanitises again and renders to React elements, never through `dangerouslySetInnerHTML`:
a tag that survived both layers is still text. Images are dropped there and nowhere else, because
the CSP in `web/src/proxy.ts` allows `img-src 'self' blob: data:` and would refuse them anyway.

One trap worth naming: `sourceUrl` and `applyUrl` are fields, not advert text, so nothing in the
Markdown pipeline touches them and the page puts them straight into an `href`. `safeUrl` in
`web/src/lib/job.ts` is the only thing between a `javascript:` URL and a click. A project careful
about untrusted Markdown can still hand an untrusted URL to an anchor tag in a different file.

The score is shown as arithmetic — coverage, the two adjustments, the total — and says so when the
total was clamped into 0–100. `JobScorer.RequirementsOf` is public so the skills the page lists are
the ones the number was computed from rather than a second opinion about them.

Reasons and alternatives are in [adr/0019](adr/0019-the-job-page.md).

## Following and hiding a job

The catalogue is shared and a decision about a job is not. The provider's own hidden flag arrives
with every sync round and `Job.FromCatalog` drops it: it belongs to whichever account's token paid
for the round, and the row it describes is read by everyone on the instance.

| Piece | Where | What it decides |
| --- | --- | --- |
| The entity | `JobInterest` | the stage, the hidden flag, their timestamps, and an idempotent `Apply` |
| The write | `IJobInterestStore` / `JobInterestStore` | resolve the slug, find or create the row, apply |
| The routes | `PUT`/`DELETE /jobs/{slug}/tracking` and `/hidden` | no body; the state is the method and the URL |
| The screens | `web/src/app/_components/job-actions.tsx` | the one client component in the job screens |

`JobInterest` implements `IUserOwned`, which is all it takes to pick up the global query filter and
the write-side ownership guard; `UserScopingModelTests` fails over an entity that claims the
interface without the filter. Two independent facts rather than one state: the stage is "where
this process is", hiding is "stop showing me this", and a job can be both at once.

There is no separate "following" flag. `Stage` being set *is* following — the provider's own
model, where a job is in "Minhas vagas" with a stage or is not in the list — so the `tracked` the
API still answers with is derived, not stored.

The row survives being emptied — it is where the pipeline card hangs, and where the outbox's
delivery state already does — but an undo never *creates* one, so clearing a flag nobody set writes
nothing.

Every route is idempotent and carries `AddEndpointFilter<AntiforgeryFilter>()`, registered by one
helper rather than four times over, because four registrations are four places for that filter to be
forgotten. They answer the resulting state, not 204, so a screen that has just acted knows what to
draw. The shape matches the provider's `PUT`/`DELETE` on `/eu/vagas/{slug}` and `/eu/ocultas/{slug}`
one for one, which is what lets the outbox forward one call per call.

Hiding filters the list and nothing else: `IncludeHidden` defaults to false, `?ocultas=1` on the
screen and `?includeHidden=true` on the API bring them back, and the job's own page stays readable
because that is where unhiding is offered. The filter tests the flag, never the existence of the
row — reading "has a row" as hidden would make unhiding hide the job for good.

`JobInterestState` is the one shape the cards, the page and all four routes use; a job with no row
projects to two falses.

Reasons and alternatives are in [adr/0020](adr/0020-following-and-hiding-a-job.md).

## The interest outbox

The stage and the hiding are both forwarded to the provider. The history is not: a note is an
event rather than a state, so delivering one needs per-event bookkeeping and a dedup rule of its
own — the provider only promises that the same note repeated *immediately* is not stored twice.
Until that exists the history is local and complete, which the screens say.

| Piece | Where | What it decides |
| --- | --- | --- |
| The queue | `JobInterest.StageDelivered`, `OutcomeDelivered`, `HiddenDelivered`, `DeliveryDueAt`, `DeliveryAttempts`, `DeliveryFailure` | what is owed, when it is due, and what went wrong |
| The reader | `IInterestOutbox` / `InterestOutboxStore` | the batch due now, joined to the slug |
| The targets | `IInterestOutboxTargets` / `InterestOutboxTargets` | whose scope to open, ids only |
| The use case | `InterestDispatcher` | the order within a row, and what each answer costs the decision |
| The call | `IRebaseInterests` / `RebaseInterestClient` | `PUT`/`DELETE` on `/eu/vagas/{slug}` and `/eu/ocultas/{slug}` |
| The words | `RebasePipelineWords` | `Applied` → `aplicada`, and the six outcomes |
| The credential | `IInterestPublisher` / `CurrentUserInterestPublisher` | the scope's own token, never a parameter |
| The loop | `InterestDeliveryWorker` / `InterestDeliveryRunner` | poll, take the lock, one scope per account |

It reconciles a state rather than replaying events: what goes out is the difference between what
was decided and what the provider was last told. So hiding and unhiding before the worker wakes up
is one row that needs nothing sent, a job moved from Saved to Applied to Closed in that gap is one
call carrying the last of the three, a retried delivery needs no deduplication — every call is
idempotent and the thing being sent is a state — and a decision that moves while the call is in
flight is recorded as what was *sent*, leaving the new decision queued behind it.

One row, one queue, one attempt counter, and a fixed order inside it: the stage goes before the
hiding. That order is the provider's fault rather than a preference. `etapa=encerrada` also hides
the job at the provider and putting the stage back does not unhide it, so `RecordStageDelivered`
writes `HiddenDelivered = true` after delivering `Closed` — the provider really does hold it
hidden then, and a row claiming otherwise would be a difference nothing could notice. What follows
is the reconciliation doing its ordinary job: if nobody hid the job here the two now differ and
the same pass unhides it at the far end. Unhiding *first* would have re-hidden it with the very
next call, for ever.

The stage's own failure is 409, which the provider documents as the account's list being full.
That is about the account rather than the decision, so it defers the batch without counting an
attempt and leaves `ListFull` on the row — the one deferred reason the screen names, because
waiting it out is not enough on its own.

`DeliveryDueAt` is the whole queue. Null means nothing is scheduled; a time means something is. The
worker reads a partial index filtered to `IS NOT NULL`, so the scan is the size of the backlog
rather than of every decision ever made. A row that still differs from the provider with nothing
scheduled is one this instance has given up on, which is the one state a screen shows.

Every half-minute, not twice a day: hiding a job is something a person does and then expects to
have happened. The pass takes `SyncLockName.InterestDelivery` — its own advisory lock, so a
catalogue round and a delivery never hold each other up — lists the accounts with something due,
and opens a scope per account so each decision goes out under its own token.

What a failure costs the decision is the substance. 404 and 4xx are given up on immediately, since
repeating them cannot work; 5xx and timeouts are counted against an attempt budget and retried
with a doubling backoff; a 429, a rejected token, an account without access and a missing
credential are deferred *without* being counted, because a busy minute or a token somebody will
replace in an hour must not exhaust the budget of decisions that are perfectly good. Those three
also defer the rest of the batch, since nothing can be delivered for that account right now.

The HTTP client has a circuit breaker and no retry: the outbox is the retry, and a hidden one
would spend three calls inside what the row records as one attempt.

`JobInterestResponse` carries `sync` and `syncFailure` for the row as a whole, and the web parser
refuses a response without them. `Failed` is drawn and `ListFull` is drawn; an ordinary `Pending`
is not, because it resolves itself inside the poll interval. No retry is offered with `Failed`:
none of the reasons a delivery is abandoned is fixed by pressing a button again.

Reasons and alternatives are in [adr/0021](adr/0021-the-hidden-job-outbox.md) and
[adr/0023](adr/0023-delivering-the-pipeline-stage.md).

## The pipeline and its history

The five stages are the provider's, under English names: `Saved`, `Applied`, `InProcess`, `Offer`,
`Closed`, with six outcomes that only `Closed` accepts. Mapping one to one is what will make the
delivery a translation of the word and never of the meaning.

| Piece | Where | What it decides |
| --- | --- | --- |
| The stages | `PipelineStage`, `PipelineOutcome`, `PipelineStages.Board` | the vocabulary and the column order |
| The move | `JobInterest.MoveTo` / `AddNote` | what changed, and the history row it produced |
| The history | `JobInterestEvent` | a stage change or a note, with when it happened |
| The writes | `IJobInterestStore.MoveAsync` / `AddNoteAsync` | the row and its history row, in one transaction |
| The board | `IPipelineStore` / `PipelineStore` | five columns, always, bounded and counted |
| The routes | `PUT /jobs/{slug}/stage`, `POST /jobs/{slug}/events`, `GET /pipeline` | a value set, a row appended, a projection read |
| The screens | `web/src/app/processos`, `_components/pipeline-note-form.tsx` | the board, and writing in a process |

Any stage may follow any other: a process called off and reopened, or an offer that went back to
interviews, is a thing that happens, and a state machine refusing it would model how hiring is
supposed to work rather than how it does.

A note is not a move. Sending the current stage again *with* a note records the note and leaves
the column's clock alone, which keeps the history from filling with "Aplicada → Aplicada" every
time somebody writes down a phone call. The one exception recorded as a move with the same stage
on both sides is correcting a closed process's outcome: "sem resposta" turning out to have been
"não passei" moves nothing and is still worth a row.

A note about a job that is not on the board is a 409 and not a row — the job exists, and "save it
first" is a different sentence from "no such job". It is the one write here that refuses rather
than creating the interest row it is missing.

`JobInterestEvent` carries its own `UserId` as well as its parent's: a child reachable only
through its parent is a row the global query filter cannot see. The history is append-only and
**survives leaving the pipeline**, where the provider's own call destroys it.

The board reads live columns oldest first and `Closed` newest first — a live column is a queue and
the closed one is a log — and is capped at 500 cards with the total counted before the cap, so a
board that was cut says so.

Reasons and alternatives are in [adr/0022](adr/0022-the-pipeline-and-its-history.md).

## The base résumé, in versions

The base résumé is the one document here a person types from scratch rather than syncs, and the
thing the tailored résumé will generate from.

| Piece | Where | What it decides |
| --- | --- | --- |
| The document | `ResumeDocument`, `ResumeHeader`, `ResumeExperience`, `ResumeBullet`, `ResumeEducation`, `ResumeSkill` | the sections, their bounds, and value equality |
| A month | `YearMonth` | month precision, `yyyy-MM`, no day and no offset |
| A version | `ResumeVersion` | the number, the owner, and the frozen document |
| The column | `ResumeVersionConfiguration`, `ResumeDocumentMapping` | one `jsonb` document, with `(UserId, Version)` as an alternate key |
| The writes and reads | `IResumeStore` / `ResumeStore` | the current version, one version, a page of them, and the append |
| The routes | `GET /me/resume`, `GET /me/resume/versions`, `GET /me/resume/versions/{version}`, `PUT /me/resume` | read, list, read one, save |
| The screen | `web/src/app/curriculo`, `_components/resume-form.tsx`, `lib/resume.ts` | the editor and the version list |

A row **is** a version. Saving an edit inserts a new one; the current résumé is the highest number,
counted per user because it is shown. There is no `IsCurrent` column — a flag beside a number is a
second thing that can disagree with the first — and `(UserId, Version)` is unique, so two saves
racing for the same number end in a refusal rather than in two rows both claiming to be version 3.
A version is never updated, which is what lets a stored PDF name the base version it came from.

Saving a document identical to the current version writes nothing and returns that version. The
route answers 200 either way with the version in the body, so a re-sent save is neither an error nor
a second row. That makes `ResumeDocument` equality load-bearing: it compares by value all the way
down, and the lists compare in order, because moving a job to the top is an edit somebody made on
purpose.

The whole document is one `jsonb` column rather than five child tables. A résumé is read whole, a
version is frozen, and nothing queries inside one. Months are stored as `"2024-03"` and skill keys
as `"csharp"`, not as wrapper objects, and a test asserts what landed in the column rather than only
what round-tripped.

A bullet carries canonical `SkillKey` tags. That is what will let the no-LLM mode pick lines by
matching them against a job's skills, and what will keep the prompt down to the relevant lines
rather than a whole career. An untagged bullet is a line always worth printing, not a broken one.

The printed skills are a snapshot and not the profile's: deriving them would make a version read
next year print whatever the profile says then, and a PDF generated from it would no longer match
its own document.

`GET /me/resume` answers 404 before the first save, unlike the profile's empty object: a résumé with
no name is not a shape this model can hold, and the screen has to tell "nothing saved yet" from
"could not read it" — an empty form saved over a résumé that merely failed to load is how an evening
of typing disappears.

Reasons and alternatives are in [adr/0024](adr/0024-the-base-resume-in-versions.md).

## The tailored résumé

A PDF per job, cut from the base résumé. The API queues the request, and the worker tailors, draws
and stores the PDF.

| Piece | Where | What it decides |
| --- | --- | --- |
| The rules | `ResumeTailor.ByRules` | which lines are kept and in what order; nothing is written |
| The rewording | `BulletIds`, `TailoringPrompt`, `RewriteAnswer`, `BulletRewriteCheck`, `IBulletRewriter` / `ChatBulletRewriter` | `Llm` rows only: the kept lines by id, the fenced advert, the strict parse, the line-by-line check |
| The manual mode | `ManualPrompt`, `RewriteAnswer.Extract`, `TailoredResumeStore.GetManualPromptAsync` / `RequestManualAsync` | `Manual` rows only: the same prompt as one block with a fingerprint, rebuilt and compared at paste time and again by the worker; ids tagged by the lines' text (`b1-3fa2`), so an answer about other lines is refused; the fence or sentence around the JSON forgiven, the JSON itself read as strictly as a model's, and its ids checked before the row is created |
| The budget | `LlmPolicy`, `TailoredResumeStore` | tokens per person over 24 h, a reservation per pending row, checked before queueing under a per-person transaction lock |
| A generation | `TailoredResume` | one row per request: `Pending`, then `Ready` or `Failed`, once |
| The request | `ITailoredResumeStore` / `TailoredResumeStore`, `TailoringPolicy` | one pending per job (a click for another kind is refused), the daily limit, the base version fixed at request time; one person's requests weighed one after another (`pg_advisory_xact_lock`) |
| The pass | `TailoringRunner`, `TailoringDispatcher`, `ITailoringBacklog`, `ITailoringTargets` | lock, ids only across users, then a scope per person |
| The drawing | `IResumeRenderer` / `QuestPdfResumeRenderer` | one plain page, embedded font, throws on a missing glyph |
| The file | `IFileStorage` / `LocalFileStorage` | the one key shape, the root check, the atomic write |
| The routes | `POST`/`GET /jobs/{slug}/tailored-resumes`, `GET /jobs/{slug}/tailored-resumes/prompt`, `GET /tailored-resumes/{id}`, `GET /tailored-resumes/{id}/pdf` | queue (a manual one with its answer), list, the prompt to copy, watch, download |
| The screen | `_components/tailored-resumes.tsx`, `_components/manual-tailoring.tsx`, `lib/tailoring.ts` | the buttons, the copy-and-paste panel, the status list, polling while pending, the download link |

```mermaid
sequenceDiagram
    participant Page as job page
    participant Api as api
    participant Db as PostgreSQL
    participant Worker as worker
    participant Files as files volume

    Page->>Api: POST /jobs/{slug}/tailored-resumes
    Api->>Db: pending for this job? daily count? current version?
    Api->>Db: insert Pending row
    Api-->>Page: 202 + Location
    loop every 5 s
        Worker->>Db: who has Pending rows? (ids only)
        Worker->>Db: this person's pending rows + job skills
        Worker->>Worker: ByRules
        opt method = Llm
            Worker->>Worker: kept lines as b1…bN, advert fenced as data
            Worker-->>Worker: model answer (ids → text), checked line by line
        end
        opt method = Manual
            Worker->>Worker: rebuild the prompt, compare the fingerprint
            Worker->>Worker: pasted answer out of its fence, checked line by line
        end
        Worker->>Worker: QuestPDF
        Worker->>Files: tailored/{id}.pdf (temp file, then move)
        Worker->>Db: Ready (document, matched skills, key, size)
    end
    Page->>Api: GET /jobs/{slug}/tailored-resumes (every 3 s while pending)
    Page->>Api: GET /tailored-resumes/{id}/pdf
    Api->>Db: the row, under the owner filter
    Api->>Files: open the key the row names
    Api-->>Page: application/pdf, attachment, no-store
```

What makes this safe to expose:

- **The key never comes from a request.** It is derived from the row id, and the row is read under
  the owner filter, so another person's id is a 404 indistinguishable from one that does not exist.
  `LocalFileStorage` also refuses any key outside `\A[a-z]{1,32}/[0-9a-f]{32}\.pdf\z` and checks the
  resolved path is under the root, in case that rule is ever widened.
- **Nothing in a résumé is interpreted.** QuestPDF draws text: no Markdown, no links, no images, and
  no browser that could be made to fetch anything.
- **Two limits.** A burst limit per user on the route stops a stuck button. A daily limit counted in
  the database survives restarts and answers 429 with `Retry-After`.
- **A model can only reword lines the person wrote.** It gets the kept bullets by id and nothing
  else of the résumé. Its answer is parsed strictly, and a line that adds a number — in digits or in
  words — or a known technology the original did not have keeps its original text. The advert it
  reads is the sanitised one, with every angle bracket defused. An `llm` request is refused before
  it is queued when the person's tokens over 24 hours, with a reservation per pending row, would
  pass the budget; one person's requests are weighed one at a time, so arriving together does not
  slip past it. See [adr/0026](adr/0026-tailored-resume-by-model.md).
- **A pasted answer gets the same check, and only answers its own prompt.** The manual mode hands
  out the prompt with a fingerprint of its text and creates nothing until the answer comes back.
  The API rebuilds the prompt and compares fingerprints before queueing, and the worker does it
  again, so an answer copied before the job or the résumé changed is never printed against other
  lines. The ids carry a tag of the lines' text, so an answer copied from a chat about other lines
  names none of them, and the API refuses it before queueing. The answer is kept on the row only until the row ends. See
  [adr/0027](adr/0027-tailored-resume-by-own-assistant.md).

A ready row keeps the tailored document beside the PDF, through the same `ResumeDocumentMapping` the
base résumé uses. A second owner of a CLR type makes EF Core convert it to a shared-type entity per
owner, and when that happens after the first owner was configured, the element converter on the
bullets' skill list is lost and the model refuses to build. `ResumeDocumentMapping.DeclareOwners`
declares both trees before any configuration runs, so the conversion happens while there is nothing
yet to lose.

`(UserId, BaseVersion)` is a foreign key to the base résumé, with `Restrict`: a version a PDF names
cannot be removed by a future pruning without that pruning deciding about the PDF first.

Reasons and alternatives are in [adr/0025](adr/0025-tailored-resume-by-rules.md) and
[adr/0026](adr/0026-tailored-resume-by-model.md).

## The audit trail

`AuditLog` holds the actions worth a permanent record: today, storing and removing a Rebase token.
It is personal like any other table, so the global query filter and the write-side ownership guard
apply, and it has BOLA tests on both sides — one user's record of what happened to their account is
unreachable from another's session.

Two properties are deliberate. The entry is staged into the same unit of work as the change it
describes, so the record and the change commit together or not at all. And the entity is
append-only by construction: no setters, no mutating methods, and a test that fails the day either
appears. Nothing reads the trail yet; `IAuditTrail` is write-only, like `IProviderCredentialStore`.
See [adr/0008](adr/0008-credential-routes-and-the-audit-trail.md).
