# 5. No TLS in the local environment

- Status: accepted
- Date: 2026-12-05

## Context

Security rule 6 requires the session cookie to carry `Secure`, and `Secure` means HTTPS. The plan
said this would be met with "HTTPS locally using the .NET development certificate".

[ADR 0004](0004-session-shape-and-single-origin.md) made that mechanism inapplicable. The browser no
longer reaches the API, so the API's certificate is irrelevant to the browser; TLS would have to
terminate at `web`. The Next.js standalone server has no built-in HTTPS, so "HTTPS locally" now means
adding a TLS-terminating service to the compose file, a Caddyfile or equivalent, and a local CA to
trust — a new infrastructure dependency, against security rule 12 and dependency rule 11.

What makes that avoidable is browser behaviour that was verified rather than assumed: `localhost` is
a trustworthy origin, so **Chrome and Firefox accept `Secure` cookies over plain `http://localhost`**
(Firefox since 75, Chrome since 89).

The exceptions matter and are the cost of this decision:

| | Over `http://localhost` |
| --- | --- |
| Chrome, Edge, Firefox | `Secure` cookies accepted |
| Safari | **Refused.** It requires a genuinely secure transport, localhost included |
| `__Host-` / `__Secure-` prefixes | Not available, Chrome included |

## Decision

**No TLS in the local environment.** `web` and `api` keep serving HTTP on `127.0.0.1`, the session
cookie still carries `Secure`, and Chrome, Edge and Firefox honour it.

**The cookie prefixes are not used.** `__Host-` would be the stronger choice — it pins a cookie to
one host with no `Domain` attribute — but it cannot work locally, and a cookie name that differs
between development and production is a worse trade than not using the prefix at all.

**`UseForwardedHeaders` is configured now**, not later, because ADR 0004 put a proxy in front of the
API permanently and the OAuth `redirect_uri` is built from the scheme and host it reports.

**HSTS and `UseHttpsRedirection` stay out.** Both describe a deployment that does not exist. HSTS in
particular is close to irreversible for a hostname once a browser has seen it.

## Consequences

- Testing the login flow in Safari requires a real HTTPS deployment. For a self-hosted single-user
  tool this is a known gap, not a blocker, and it is written here so it is not rediscovered as a bug.
- A reverse proxy terminating TLS is the natural place to revisit this, together with HSTS, the
  `__Host-` prefix and `UseHttpsRedirection`. None of them belong in the local compose file.
- `ARCHITECTURE.md` already notes that `Strict-Transport-Security` is deliberately absent from the
  `web` response headers. That absence is now a recorded decision rather than an omission.
- If this project ever gets a hosted deployment, this ADR is the checklist for that task.

## Later

This ADR's list of costs turned out to be incomplete. The antiforgery system checks the request
scheme rather than only setting the `Secure` flag, so `CookieSecurePolicy.Always` makes every
state-changing request fail over plain HTTP. See
[adr/0007](0007-github-login-and-server-side-sessions.md); the decision here is unchanged.
