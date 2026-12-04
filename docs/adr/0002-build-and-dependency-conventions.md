# 2. Build and dependency conventions

- Status: accepted
- Date: 2026-12-04

## Context

The repository is public and the plan treats supply chain as part of the threat model: a package or a feed
is as much an entry point as an HTTP endpoint. Builds also need to be reproducible on a machine that has
more than one .NET SDK installed — the development machine has both 9.0.304 and 10.0.404.

## Decision

**Solution format.** `Vaga.Lumi.slnx`, the XML solution format, which the .NET 10 SDK produces by default.
The classic `.sln` carries duplicated GUIDs and configuration blocks that make every diff noisy and
every merge a conflict. Supported by the SDK CLI, Visual Studio 2022 17.14+, Rider and the C# Dev Kit.

**SDK pinning.** `global.json` pins `10.0.404` with `rollForward: latestFeature`, so the 9.x SDK on the
machine is never selected and a newer 10.0.4xx patch still works.

**Central Package Management.** `Directory.Packages.props` holds every version
(`ManagePackageVersionsCentrally`), including transitive pins (`CentralPackageTransitivePinningEnabled`).
One place to audit, one place for Dependabot to patch. Microsoft runtime packages stay on the `10.0.*`
line: `11.0.*` packages already exist on nuget.org and would silently mismatch `net10.0`.

**Lockfiles.** `RestorePackagesWithLockFile` is on and every `packages.lock.json` is committed.
CI restores in locked mode, so a resolved graph cannot change without a reviewed diff.

**Feeds.** `NuGet.config` clears inherited sources, leaves only nuget.org, and maps every package pattern
to it. A machine-level or user-level feed cannot inject a package into this build.

**Vulnerability audit.** `NuGetAudit` with `NuGetAuditMode=all` and `NuGetAuditLevel=low`, combined with
`TreatWarningsAsErrors`, means a known CVE in a direct *or* transitive package fails the build.

**Warnings are errors.** `TreatWarningsAsErrors`, `EnforceCodeStyleInBuild` and
`AnalysisLevel=latest-recommended` in the root `Directory.Build.props`. The `.editorconfig` rules
(file-scoped namespaces, explicit accessibility modifiers) are part of the build, not just the editor.

**Test stack.** xUnit v3 on Microsoft.Testing.Platform. The .NET 10 SDK dropped VSTest support for MTP
test projects, so `global.json` carries `"test": { "runner": "Microsoft.Testing.Platform" }` and the test
projects are executables (`OutputType=Exe`, required by xUnit v3). Coverage comes from
`Microsoft.Testing.Extensions.CodeCoverage`; the VSTest-era `coverlet.collector` and
`xunit.runner.visualstudio` do not apply in this mode.

## Consequences

- Adding a package is two steps: a `PackageVersion` entry plus a restore to refresh the lockfiles.
- A newly published CVE can break a build that touched no code. That is the intended trade-off here:
  a red build is how a public repository learns it is shipping a vulnerable dependency.
- `CA1848` is in effect, so logging goes through source-generated `[LoggerMessage]` partial methods.
  `CA1707` is switched off under `tests/` only, where the `Member_Scenario_Expectation` naming is the point.
- Any tool older than Visual Studio 2022 17.14 cannot open the solution file.
