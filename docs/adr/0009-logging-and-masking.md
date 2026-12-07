# 9. Logging and masking

Date: 2026-12-06

## Status

Accepted. Closes the last item of phase 1.

## Context

Security rule 10 asks for Serilog with masking for tokens, cookies, `Authorization` headers and
e-mails. `docs/GLOSSARY.md` had already committed to how: make the data hard to log by construction,
add a destructuring policy for whole objects, and use an **inclusion list** in the request log,
because an exclusion list only protects against what somebody remembered.

That left the harder half unanswered. A destructuring policy covers objects. An inclusion list
covers the request log. Neither covers a secret that arrives as a plain string in a property, is
interpolated into a message before Serilog sees it, or appears inside the text of an exception —
which is the text nobody writes deliberately and nobody reviews.

## Decision

**Masking happens in an `ITextFormatter` that wraps another one.** A sink writes through a
formatter, so a formatter is the single point every log event crosses before it leaves the process.
`MaskingTextFormatter` renders with the inner formatter into a buffer, redacts the result, then
writes. Message, properties, exception and stack are all just text by then, so all are covered by
one rule set rather than by each call site remembering.

The cost is one buffered render per event. A formatter that streamed straight to the sink could
only redact what it had not already written, which is not a trade worth making at this volume.

**Two kinds of rule, because they fail differently.** *Patterns* catch shapes — an e-mail address,
`Bearer …`, a Rebase `rbj_` token, a Data Protection payload, this application's cookies by name, a
`Password=` in a connection string. They work on values nobody registered, including ones arriving
from a dependency. *Literals* are exact values read from configuration at start-up: the OAuth client
secret and the database password. Those have no recognisable shape — a client secret is hex and
looks like any other hex — so a pattern could never catch them, and a literal rule is the only thing
that can. Literals shorter than eight characters are ignored: a two-character "secret" would match
everywhere and redact the log into uselessness, which is worse than the problem.

**The sink is wired in code, not configuration.** Levels come from the `Serilog` section, so an
operator can turn the volume up without a rebuild. The sink and its formatter do not, so an
unmasked console sink is not one JSON key away. Configuration can still *add* a sink; what it
cannot do is remove this one or unwrap it.

**The request log is an inclusion list, as the glossary promised.** Method, path, status, duration.
No headers, no query string, and `EnrichDiagnosticContext` is left empty on purpose — it is the hook
that would add claims or headers, and there is nothing for it to add. Verified against a running
container: `GET /auth/login?returnUrl=/a-secret-path-xyz` is logged as `RequestPath: "/auth/login"`.

**Compact JSON outside Development, readable lines inside it.** A log worth searching is a log of
fields; a log being watched in a terminal is a log of sentences. Both go through the same formatter,
so neither environment is the one where masking happens not to apply, and a test asserts that for
both shapes.

## Consequences

**Masking is the second line, not the first.** A secret that is neither registered nor shaped like
one of the patterns passes through. The first line is not logging it: `ProviderToken.ToString`
returns the marker, the destructuring policy refuses whole objects of known-sensitive types, the
`[LoggerMessage]` templates in the Rebase probe take no string parameters, and the request log has
nowhere to put a header. Saying masking "protects the logs" without that qualification would
overstate it.

**The destructuring policy is an exclusion list and is the weakest ring.** It names types. A
sensitive type added later and not listed is not covered by it — but it is still covered by the
masker downstream, which works on shape rather than on a name somebody remembered to add.

**A claim in an early draft did not survive being checked.** The connection-string rule was written
on the premise that Npgsql puts connection details into its own exception messages. Run against a
real failure — a container pointed at an unreachable host, calling `/health/ready` — the message
names the host and not the password, and no exception reached the log at all: the health check
reports `Unhealthy` without one. The rule stayed, since a connection string quoted in a
configuration error is a likelier route than a driver leaking it, but the justification in the code
now says what was observed instead of what was assumed.

**Four code-scanning alerts are dismissed as "used in tests".** CodeQL reports *exposure of
private information* on the formatter tests, because they log an e-mail address to a logger. The
pattern is real and the context is the point: the address is `owner@example.com`, on the domain
RFC 2606 reserves for exactly this, and each test asserts it does **not** appear in the output. The
alternatives were worse. Renaming the constant makes the alert disappear without changing anything
the test does, which is answering the scanner instead of the question. Dropping the e-mail from
these tests would leave one of the four data kinds rule 10 names without a test proving it is
redacted. The dismissals carry that reasoning as their comment, so they are visible in the security
tab rather than silent.

**Levels moved from `Logging` to `Serilog` in both hosts' `appsettings.json`.** The `Logging`
section no longer does anything, so leaving it would be a setting that looks live and is not.
