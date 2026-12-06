# 8. Credential routes and the audit trail

Date: 2026-12-06

## Status

Accepted. Completes the half of the Rebase-token task that
[adr/0006](0006-third-party-tokens-at-rest.md) deferred: the encryption, the probe and the store
shipped there, and the HTTP routes and the screen needed an authenticated user, which
[adr/0007](0007-github-login-and-server-side-sessions.md) provided.

## Context

Three questions had to be answered to put the stored token behind HTTP.

**What a screen can show about a secret it must never receive.** The API has no route that returns
a token, by design, and `IProviderCredentialStore` has no method that could. But a settings screen
with no idea whether a token is stored is a screen that invites someone to paste over a working
credential, or to wonder whether the last save took.

**How the two refusals reach the user.** Rebase answers 401 for a bad token and 403 for a valid
token on an account without catalogue access. adr/0006 records why these must not be conflated:
a new token fixes the first and cannot fix the second. That distinction is only worth keeping if it
survives the trip to the person reading the screen.

**What the plan means by "Registrado no `AuditLog`".** `docs/PLAN.md` attaches that note to
`DELETE /me/credentials/rebase` and lists "troca de token" among the audited actions, but the
entity did not exist. `docs/ARCHITECTURE.md` said it "arrives with the actions it records", and
these are the first two.

## Decision

**`GET /me/credentials/rebase` returns presence and a date, nothing else.** `{ "configured": true,
"lastValidatedAt": "…" }`. Not a prefix, not a length, not a masked form — a prefix is still part of
a secret, and a field that sometimes holds one is a field that ends up in a log. The date is proof
the credential works without being evidence of what it is.

**The refusals keep their own status codes.** `Invalid` is 400: the caller sent a value that was
rejected, and pasting a new one is the fix. `AccountWithoutAccess` is 422: the request was
well-formed and the token genuinely works, and no token will fix it, so the body says to ask Rebase
for catalogue access rather than to generate another. `RateLimited` is 429 and anything else is 503,
because an outcome we do not recognise is not the caller's fault. The default arm of the mapping is
the cautious one, so a status added later fails safe.

**The audit entry is staged, not saved.** `IAuditTrail.Record` adds a row to the context and
returns; the credential store's own `SaveChangesAsync` commits both. A trail written in its own
transaction can keep an entry for a change that was rolled back, or lose one for a change that
succeeded, and either turns the trail into something you have to corroborate rather than something
you can rely on.

**The store audits, not the endpoint.** An endpoint can forget to call the trail; a store that
cannot write a credential without recording it cannot. The removal is recorded only when a row was
actually deleted, since the route is idempotent and a record of a deletion that did not happen
describes a token the user never had.

**`AuditLog` is a personal entity like any other.** It implements `IUserOwned`, so the global query
filter and the write-side ownership guard both apply, and it has its own BOLA tests on both sides.
That matters more here than elsewhere: this is the table someone would consult after suspecting a
compromise, and the write test is about a false record rather than a missing one.

The entity is append-only by construction — no setters, no mutating methods — and a reflection test
fails the day either appears. `IpAddress` is stored and deliberately never logged: security rule 10
keeps it out of the log stream, so it stays in the one table meant to hold it.

## Consequences

**FluentValidation enters the dependency list.** The first endpoint with a body arrives here, so
the pattern is set rather than retrofitted. `ProviderToken` already enforces the same rules, but it
enforces them by throwing, which is right for a domain invariant and wrong as an HTTP response: an
unhandled `ArgumentException` is a 500 that tells the caller nothing. Only the core package — the
ASP.NET integration package would buy an assembly scan, and a validator nobody registered should
fail loudly at the endpoint rather than silently not run.

The body is capped at 4 KiB independently of the validator, because validation runs after the
server has already buffered whatever was sent.

**Both audited actions are credential changes.** Login is on the plan's list and is not here: it
sits in the authentication flow that merged a day earlier, and widening this change to reach into it
would have made a PR that is harder to review for no gain in safety. `AuditAction` has two members
and grows as the actions do.

**Nothing reads the trail yet.** There is no route and no screen for it — `IAuditTrail` is
write-only in the same way `IProviderCredentialStore` is, so there is no path by which one user's
history could reach another. A reader arrives when something needs one.
