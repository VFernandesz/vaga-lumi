# 3. Web app conventions

- Status: accepted
- Date: 2026-12-05

## Context

Phase 0 needed the front-end slot filled with a foundation, not with screens: the job list, the
filters and the kanban belong to phase 3. What the foundation has to settle is the shape of the
app — how it reaches the API, what the browser is allowed to execute, how it is built into a
container, and how it is verified in CI. Those are the decisions that are expensive to revisit
once screens exist.

Two constraints came from the repository rather than from Next.js: the browser must never hold a
token or talk to a third party (the BFF shape), and every claim the README makes about security
has to be checkable.

## Decision

**Next.js 16.5 with the App Router**, TypeScript strict, Tailwind 4, under `web/`. Scaffolded with
`create-next-app`, so the baseline matches what the framework's own tooling expects.

**TypeScript stays below 7.** `typescript@7` (the native port) is published, but
`eslint-config-next@16.5.0` declares `typescript: ">=4.8.4 <6.1.0"`, so the 7.x line breaks
`npm run lint` at install time. The dependency is held at `^5` and Dependabot is told to skip the
major until Next widens the range.

**Node 22.13 or newer**, recorded in `web/.nvmrc` and in the `engines` field. ESLint 10's own
dependencies declare `^20.19.0 || ^22.13.0 || >=24`, so 22.12 installs with warnings and is not a
supported floor. CI and the images run Node 26.

**`npm run typecheck` runs `next typegen` first.** Next 16 generates route and layout types
(`LayoutProps`, `PageProps`) into `.next/types`, which do not exist in a clean checkout. Without
the typegen step the script fails on a fresh clone, which would make it worse than no script.

**One module owns API access.** `src/lib/api.ts` is the only code that calls the API. It reads
`API_BASE_URL` — never `NEXT_PUBLIC_*`, which would inline the address into the browser bundle —
and maps the response onto a closed union (`healthy | unhealthy | unreachable`) rather than
returning the body. A surprising payload therefore cannot reach the page even as escaped text, and
a connection error cannot leak an internal hostname into the HTML.

**CSP with a per-request nonce, in `src/proxy.ts`.** Next 16 renamed `middleware.ts` to `proxy.ts`
and the exported function to `proxy`. The policy uses `strict-dynamic` with a fresh nonce per
request, so an injected `<script src>` does not execute even if it reaches the HTML; Next applies
the nonce to its own scripts. `'unsafe-eval'` is development-only. Headers that do not vary per
request — `X-Content-Type-Options`, `Referrer-Policy`, `X-Frame-Options`, `Permissions-Policy` —
live in `next.config.ts`, together with `poweredByHeader: false`.

A nonce only exists per request, so the page cannot be fully prerendered. With Cache Components
enabled, the data access sits inside `<Suspense>`: the shell is static and the API status streams
in. `await connection()` marks that boundary as request-bound.

**Vitest in the `node` environment.** Nothing tested needs a DOM, so there is no jsdom and no
Testing Library — one dependency instead of a tree of them. Component tests can add an environment
when a component justifies one.

**Container: standalone output, non-root.** `output: "standalone"` is built in a pinned
`node:26.14.0-bookworm-slim` builder and copied into a floating `node:26-bookworm-slim` runtime that
carries no npm and no dev dependencies, running as `node` (uid 1000). The same pinned-builder /
floating-runtime split as the .NET images. `NEXT_TELEMETRY_DISABLED=1` in both stages.

**CI asserts the headers instead of trusting the config.** The `Container images` job fetches the
running page and fails if the CSP, its nonce, or any of the static headers is missing, or if
`X-Powered-By` appears. `npm audit --audit-level=low` matches the `NuGetAudit` threshold on the
.NET side, and `npm ci` is the counterpart of `dotnet restore --locked-mode`.

## Consequences

- `main` now requires six status checks from five jobs: CodeQL contributes one context per language.
- A read-only root filesystem means `web` needs a tmpfs at `.next/cache`, which Next.js writes at
  runtime. The same class of constraint as the Data Protection keys in phase 1.
- `web/AGENTS.md` is committed. `next dev` regenerates it, so ignoring it would leave the tree
  permanently dirty.
- The status page is the only screen. It exists to make the BFF arrow in `docs/ARCHITECTURE.md`
  true and verifiable rather than aspirational, and it is the natural thing to replace in phase 3.
- shadcn/ui is deliberately absent: it installs components by copying them into the repository, and
  there is nothing yet for them to do. It arrives in phase 3 with the first real screens.
