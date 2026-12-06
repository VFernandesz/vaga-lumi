# 7. GitHub login and server-side sessions

Date: 2026-12-06

## Status

Accepted.

## Context

`docs/PLAN.md` specified login with GitHub, a BFF cookie, antiforgery on state-changing requests,
an allow-list of e-mails, and — in the same bullet list — "sessão com expiração deslizante curta e
**logout que invalida no servidor**".

That last promise is not what ASP.NET Core's cookie authentication does by default. The cookie *is*
the session: an encrypted ticket the server never records. `SignOutAsync` asks the browser to drop
it, and a cookie that was copied beforehand keeps working until it expires. The documentation
claimed a security property the default implementation does not have — the same shape of problem as
the readiness probe with no checks and the token "validated" against a tokenless endpoint.

## Decision

**Keep tickets server-side, in PostgreSQL, through `ITicketStore`.** The cookie carries only a
session key; the ticket lives in `UserSessions`. Deleting the row ends the session for whoever holds
a copy of the cookie, and revoking every session a user has is one `DELETE`.

Three properties make that table safe without the per-user query filter every other personal table
has:

| Property | Why it is needed |
| --- | --- |
| Primary key is 32 random bytes, base64url | The table **cannot** have a query filter: it is read in order to discover who the caller is, so a filter comparing against the current user would need the answer it is being asked to produce. Reaching a row means already holding the key. |
| Expiry checked on read | A cleanup job that fails, or simply has not run, must not leave expired sessions authenticating. |
| Ticket encrypted with Data Protection, own purpose | The ticket holds the verified e-mail among its claims. The key ring already exists ([adr/0006](0006-third-party-tokens-at-rest.md)); not using it would put personal data in every database dump for nothing. |

The exemption from the "every entity with a `UserId` implements `IUserOwned`" rule is recorded as a
named list inside the test that enforces it, so adding a second exemption is a visible decision with
a reason attached rather than a test that quietly keeps passing.

**`RenewAsync` does not create.** The cookie middleware renews on its own schedule; an upsert there
would resurrect a session that had just been signed out, undoing every logout that raced a copied
cookie.

**Plain OAuth 2.0, not OIDC.** A GitHub OAuth app issues no `id_token` and publishes no discovery
document, so `AddOpenIdConnect` does not apply and `AddOAuth` is used. (GitHub Actions OIDC, which
the deploy step will use, is a different and real thing.)

**Only a verified e-mail can authenticate.** Anyone can add any address to a GitHub account; only
the person who receives the mail can verify it. Unverified addresses are filtered out *before* the
allow-list is consulted, so an unverified match can never be the reason somebody gets in. Every
verified address is considered, not only the primary one, since the owner may keep the allow-listed
address as a secondary.

**The local account is keyed on the e-mail, not on GitHub's account id**, because the allow-list is
a list of addresses. Keyed on the provider id, the same person signing in from a second GitHub
account would become a second user with a second set of data.

**Nothing GitHub says enters the identity.** `ClaimActions` is cleared and the principal is rebuilt
with two claims: `NameIdentifier` set to the **local** user id, and the verified e-mail. That
matters concretely: the per-user query filter compares against it, and GitHub's numeric id would
not parse as a `Guid`, so every personal query would silently return nothing.

**The API answers with status codes, never redirects to a login page.** A 302 would arrive at a
`fetch` as a followed redirect, and the caller would receive the login page as its data.

**Antiforgery is an explicit endpoint filter.** Minimal APIs validate antiforgery automatically only
for form posts. On a JSON API, `UseAntiforgery` alone sits in the pipeline and enforces nothing — a
control that exists in the middleware list and not in fact. The token goes in `X-CSRF-TOKEN`.

Both cookies stay `HttpOnly`. This first shipped with the antiforgery cookie's flag cleared, on the
reasoning that a double submit needs the page to read one half back — which describes Angular's
`XSRF-TOKEN`, not this design. Here the page reads its request token from the body of
`GET /auth/antiforgery`, and the cookie holds the half only the server ever compares. Nothing reads
it from script, so clearing the flag was exposure bought for nothing. Code scanning flagged it on
the pull request, against a test that had pinned the mistake in place.

**`/api/*` is relayed by a Next.js route handler, not a `next.config.ts` rewrite.** The API builds
the OAuth `redirect_uri` from the forwarded scheme and host, which
[adr/0004](0004-session-shape-and-single-origin.md) calls the first thing to get right; a handler
sets that chain explicitly instead of leaving it to whatever the framework happens to do.
`X-Forwarded-*` prefers what arrived, so an outer proxy that terminates TLS is believed over this
process's own view.

**The login return target is restricted to a path on this origin.** Anything else is replaced with
`/`. Otherwise this is an open redirect: the victim signs in for real and is then handed somewhere
that asks for something.

## Consequences

A session is a row, so a login writes to the database and every authenticated request reads one.
That is the cost of the logout promise. The row is small, the lookup is by primary key, and the
alternative was a documented property that did not hold.

Expired rows accumulate until something deletes them. `RemoveExpiredAsync` exists for that; it is
not yet scheduled, because the worker does not run application services yet. Nothing depends on it:
expiry is enforced on read, so an unscheduled cleanup costs disk, not safety.

**A consequence [adr/0005](0005-no-local-tls.md) did not anticipate.** That ADR accepted no local
TLS and listed the costs as Safari refusing `Secure` cookies on localhost and the `__Host-` prefix
being unavailable. It missed this: the antiforgery system does not merely set the `Secure` flag, it
checks the request scheme and throws *"the current request is not an SSL request"* when the policy
is `Always` over plain HTTP. With `CookieSecurePolicy.Always`, every state-changing request in the
shipped configuration answers 500. The antiforgery cookie therefore uses `SameAsRequest`, which
tracks the real scheme — filled in by `UseForwardedHeaders` — and becomes `Secure` the moment this
runs behind TLS. The session cookie keeps `Always`, because the cookie middleware does not make that
check and the browser accepts `Secure` on localhost.

Two tests pin that down from both sides: one asserts the endpoint works over plain HTTP and the
cookie is not marked `Secure`, the other sends `X-Forwarded-Proto: https` and asserts it is. Without
them the fix would be a comment.

**The session lookup reads without tracking.** Found by the test for an undecryptable payload,
which failed by returning the *original* ticket. A tracked EF query resolves the row it just read
against whatever the context already holds, so the lookup answered from the change tracker and
ignored the database. The adapter opens a scope per request, which means production was never
exposed — and that is the problem: the store would have depended on its caller's scoping for a
correct answer on the authentication path. `FindAsync` now reads with `AsNoTracking`, since it
returns decrypted bytes rather than an entity; only the renewal path, which changes the row, still
tracks. Removing `AsNoTracking` fails that test again.

What is **not** here: the screen for the Rebase token and `PUT /me/credentials/rebase`. The
encryption, the probe and the store shipped in [adr/0006](0006-third-party-tokens-at-rest.md); the
route and the screen need an authenticated user, which now exists, so they are the next task rather
than part of this one.
