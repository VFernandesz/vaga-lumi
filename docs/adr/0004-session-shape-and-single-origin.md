# 4. Session shape: the browser reaches one origin

- Status: accepted
- Date: 2026-12-05

## Context

[PLAN.md](../PLAN.md) describes the front end and the API as same-site — "`app.` and `api.` of the same
domain" — and the runtime diagram in [ARCHITECTURE.md](../ARCHITECTURE.md) drew two arrows out of the
browser: one to `web`, one to `api`. That left the central question of phase 1 open: when the UI needs
data, who does the browser ask? The answer determines where the session cookie lives and how CSRF is
handled, so it has to be settled before any auth code is written.

Phase 0 shipped an answer without the docs noticing. The CSP set in `web/src/proxy.ts` contains
`connect-src 'self'`, and `api.` on the same domain is a *different origin*. A `fetch()` from the page to
the API is therefore blocked by the browser. The deployed code already committed to one of the two shapes:

| | Browser reaches | Session cookie issued for |
| --- | --- | --- |
| **A — single origin** | `web` only | the `web` origin |
| **B — same-site split** | `web` and `api` | the `api` origin |

B would need CORS with credentials, a widened `connect-src`, and a session cookie on an origin the browser
addresses directly.

## Decision

**Option A. The browser reaches exactly one origin: `web`.**

Requests under `/api/*` are forwarded by the Next.js app to `api` inside the compose network. The browser
never names `api`, so there is no second origin, no CORS configuration, and no preflight.

**ASP.NET Core keeps ownership of authentication.** The session cookie, the OAuth exchange, the e-mail
allow-list, Data Protection and the user table stay in the API, where the rest of the security model
already lives. Next.js forwards; it does not authenticate. The alternative — moving the session into
Next.js — would split the security model across two languages and two frameworks for no gain.

Because every browser request goes to the `web` origin, the cookie is first-party there: the API sets it
without a `Domain` attribute and the browser scopes it to the host it actually talked to.

**Antiforgery stays at the API.** `SameSite=Lax` blocks the classic cross-site form POST, and the
antiforgery token covers what `SameSite` does not — a compromised subdomain is *same-site*, so the cookie
would travel. Both, as planned; the antiforgery cookie is deliberately not `HttpOnly`, because the page
must read it to echo it back in a header.

**`api`'s published port stays, as a development convenience.** `127.0.0.1:8080` is for `curl`, the OpenAPI
document and debugging — not part of the browser's path. The diagram now says so.

## Consequences

- `connect-src 'self'` remains correct and becomes load-bearing rather than incidental. No `AddCors` call
  belongs in this solution; if one appears, something has drifted.
- **The API must be told it sits behind a proxy.** Without `UseForwardedHeaders` honouring
  `X-Forwarded-Proto` and `X-Forwarded-Host` — restricted to the known proxy — ASP.NET Core builds the
  OAuth `redirect_uri` from the internal scheme and host, and the GitHub callback fails in a way that is
  tedious to diagnose. This is the first thing to get right in the login task, not an afterthought.
- Logging in depends on `web` being up, even though `api` owns the session. For a single-user self-hosted
  tool that is acceptable; it is worth stating because it is not obvious.
- One extra network hop per request, inside the compose network. Irrelevant at this scale.
- `ARCHITECTURE.md` and `PLAN.md` are corrected in the same change: the second browser arrow is now marked
  development-only, and the "same-site" phrasing in the plan is replaced.
- If a hosted multi-user version ever happens, this shape is the one that survives: the browser keeps
  talking to one origin and `web` keeps holding no secrets.
