# 1. Layered solution structure

- Status: accepted
- Date: 2026-12-04

## Context

Vaga.Lumi has two entry points (an HTTP API and a background worker) that share the same rules,
talks to a third-party API whose contract is in beta, and must keep personal data isolated per user.
The repository is public, so the structure itself is part of what a reviewer judges.

Two things have to stay true as the project grows:

- The scoring and pipeline rules must be testable without a database, an HTTP server or the Rebase API.
- When the Rebase contract changes — it is beta and expected to change — the blast radius must be one layer.

Layer conventions written only in a document get broken by the first `using` statement nobody reviews.

## Decision

Five projects under `src/`, with a one-way dependency rule:

| Project | May reference | Role |
| --- | --- | --- |
| `Vaga.Lumi.Domain` | nothing | entities, value objects, domain rules |
| `Vaga.Lumi.Application` | Domain | use cases, ports (interfaces), DTOs |
| `Vaga.Lumi.Infrastructure` | Application, Domain | EF Core, Rebase client, file storage, LLM adapters |
| `Vaga.Lumi.Api` | Application, Infrastructure, Domain | ASP.NET Core entry point (BFF) |
| `Vaga.Lumi.Worker` | Application, Infrastructure, Domain | scheduled jobs entry point |

`Domain` has no project and no package references at all: the `.csproj` is empty on purpose.
Ports are declared in `Application` and implemented in `Infrastructure`, so the dependency on an
external service always points inwards through an interface.

The rule is enforced, not just documented. `tests/Vaga.Lumi.ArchitectureTests` uses NetArchTest to assert that:

- `Domain` depends on no other layer;
- `Application` does not depend on `Infrastructure`, `Api` or `Worker`;
- `Infrastructure` does not depend on `Api` or `Worker`;
- `Api` and `Worker` do not depend on each other;
- `Domain` does not depend on `Microsoft.EntityFrameworkCore`, `Microsoft.AspNetCore` or `Npgsql`,
  a guard put in place before those packages enter the solution.

Each library carries one public marker type (`DomainAssemblyMarker` and friends) so tests and, later,
DI registration can resolve the assembly without reflection over strings.

We use `NetArchTest.eNhancedEdition` rather than the original `NetArchTest.Rules`: same fluent API and
MIT license, but maintained (1.4.5, June 2025 against 1.3.2, May 2021) and it reports *why* a type failed.

## Consequences

- A wrong `using` fails CI with the offending type named, not in review months later.
- Some ceremony is unavoidable: a use case that only reads data still crosses Application to reach a port.
  Accepted — it is what keeps the rules unit-testable without infrastructure.
- A `Domain -> Infrastructure` reference is in fact caught even earlier, by MSBuild, because it closes a
  project cycle. The architecture tests cover the cases MSBuild cannot see, such as `Api -> Worker`.
- Both entry points stay thin: composition and HTTP or hosting concerns only.
