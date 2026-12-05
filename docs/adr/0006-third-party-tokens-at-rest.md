# 6. Third-party tokens at rest

Date: 2026-12-05

## Status

Accepted.

## Context

Security rule 2 requires the Rebase personal token to be encrypted at rest, write-only through the
API, never returned in a response and never logged. Three questions had to be answered to implement
it, and the plan had the wrong answer to one of them.

**How the token is validated.** `docs/PLAN.md` and `CLAUDE.md` both said the token is validated
against `GET /api/v1/meta`. They also both say `/meta` requires no token. Both statements are
correct, which makes the validation worthless: `/meta` answers 200 for a valid token, an expired
token, a random string and no token at all. The Rebase documentation says so directly — *"Respondem
sem token: o índice (`/api/v1`), o `meta`, o `openapi.json` e este arquivo."* There is no
token-introspection or whoami endpoint to use instead.

**What a rejection means.** The API distinguishes two rejections, and the plan collapsed them.
401 is a missing, invalid or revoked token. 403 is a *valid* token on an account without catalogue
access, which the documentation says is not fixed by generating another token — *"Gerar outro token
não resolve: é a conta que precisa de acesso"* — and usually means the account stopped accepting the
"Novidades" e-mails.

**Where the encryption keys live.** The API container runs non-root with a read-only root
filesystem, so a key ring needs somewhere writable that survives the container.

## Decision

**Probe `GET /api/v1/eu/skills`.** It is account-scoped, token-protected and small. The status code
is the whole answer, so the response body is never read: the body is third-party input, and the code
carries everything needed. `GET /api/v1/companies` was considered and rejected — it has no
pagination and returns the whole list to answer one yes-or-no question.

**Map the statuses to five distinct outcomes**, because the user has to do something different about
each:

| Status | Outcome | Credential | What the user is told |
| --- | --- | --- | --- |
| 200 | `Valid` | stored | nothing to do |
| 401 | `Invalid` | not stored; existing one kept | generate a new token |
| 403 | `AccountWithoutAccess` | not stored; existing one kept | fix the account, **not** the token |
| 429 | `RateLimited` | not stored; existing one kept | wait and retry |
| other | `Unavailable` | not stored; existing one kept | Rebase is down, not you |

A failed probe never discards a stored credential. Reading an outage as a bad token would mean
somebody else's downtime wiping local state.

**Encrypt with ASP.NET Data Protection**, purpose `Vaga.Lumi.ProviderCredential.<Provider>.dp.v1`.
It is first-party, it is already how ASP.NET Core protects cookies, and the key id travels in the
payload, so rotating the key ring does not strand rows written before the rotation. The purpose
string binds a ciphertext to its provider cryptographically. `ProviderCredential.KeyVersion` records
the *scheme* (`dp.v1`), not the key — the key is in the payload.

**The probe runs before the encryption, which runs before the write.** A token that does not work
never becomes a row, so a stored credential always means "this worked at `LastValidatedAt`".

**Persist the key ring to a named volume** (`dpkeys:/keys`), with `SetApplicationName("Vaga.Lumi")`
so both hosts derive the same purposes. The directory is created in the build stage and copied into
the chiseled final image with `--chown=$APP_UID:$APP_UID`.

**Refuse to start when `DataProtection__KeysDirectory` is unset.**

## Consequences

The key ring is stored as unencrypted XML. The container logs this at start-up: *"No XML encryptor
configured."* It is accepted rather than worked around, because the alternatives on Linux need a
certificate or a KMS, and neither exists in a self-hosted scope. The honest statement of what this
protects: **the tokens are protected against a database dump — a leaked backup, a stolen volume, a
`SELECT` through a SQL injection — and not against an attacker who already has the host.** A
database dump is the realistic threat for a single-machine deployment; host compromise is not
mitigated by keys stored on that host, whatever the mechanism.

Losing the `dpkeys` volume does not lose the rows, it makes them undecryptable, and the user pastes
the token again. That is the intended failure.

Two decisions here exist only because the failure they prevent is silent, and both were confirmed by
reproducing that failure rather than by reading documentation:

- **The `--chown` on the key directory.** Without it, Docker seeds the named volume root-owned, and
  the non-root process cannot write. Verified: the API **starts successfully and reports healthy**
  while logging `UnauthorizedAccessException: Access to the path '/keys/....tmp' is denied`, then
  falls back to an in-memory key. Every token saved in that run would be unreadable after the next
  restart, with nothing failing in between.
- **The fatal missing-directory check.** Left unset in a container, Data Protection finds no profile
  directory, warns, and keeps the key ring in memory — the same silent outcome, from a different
  cause. A warning in a log is not a control, so it stops start-up instead.

When the worker starts reading credentials in phase 2 it must mount the same volume and use the same
application name, or it will not be able to decrypt what the API wrote.

The HTTP endpoint (`PUT /me/credentials/rebase`) and the settings screen need an authenticated user,
so they arrive with the login task. What is in place without them is the pipeline: the probe, the
encryption, the store and their tests.

The client requires an `https` base address: the token travels in an `Authorization` header on every
call, so a plain-HTTP base would put it on the wire in clear text. The probe tests therefore drive
the client directly instead of going through the configured, validated path, and the HTTPS
requirement is asserted by its own test over `RebaseOptions`.
