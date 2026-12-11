# Package layout

*Last updated: 2026-12-07*

> SDK-internal architecture — the repo/package shape, layering rule, package-id grammar, and the three-layer doc strategy for this mono-lib.
> Code-style conventions (naming, documentation) are **centralized** in `wod-ws/conventions/` and apply to this repo too; only layout/registry live here.

## Repo structure

```
wod-sdk-beta.be/
├── README.md · CLAUDE.md · .github/workflows/   ← entry docs + CI (root-pinned)
└── engineering/
    ├── engineering.md
    ├── planning/                                ← backlog.md
    ├── research/                                ← per-vector deep-dives (research.md lead)
    ├── scripts/                                 ← sweep.sh convention checks
    ├── architecture/                            ← this folder
    │   ├── package-layout.md                    ← this file
    │   ├── package-registry.md                  ← per-area shipped-status lookup table
    │   ├── templates/                           ← reusable templates
    │   └── analysis/philosophy/                 ← ideas.md + targets.md
    └── codebase/
        ├── codebase.md
        └── wod-sdk-beta-be/                 ← the one code dir → src/ below
```

Shell shape follows [`sdk-structure.md`](../../../../../conventions/development/repo/structure/sdk-structure.md).

## Code dir — `engineering/codebase/wod-sdk-beta-be/`

Paths below are code-dir-relative; `src/` moved here verbatim, so every MSBuild path is unchanged.

```
src/
├── WoD.Sdk.Beta.Be.slnx           ← solution at src/ root (.slnx — canonical)
├── WoD.Sdk.Beta.Be.csproj         ← core lib (globs every shipping folder)
├── Abstractions/                      ← kernel WoD.Sdk.Beta.Be.Abstractions — BCL-only, own csproj
│   ├── Foundation/Results/ · Foundation/Errors/ · Messaging/ · Identity/CurrentUser/   ← moved types, namespaces kept
│   └── abstractions.md
├── Properties/KernelTypeForwarders.cs ← core's [TypeForwardedTo] per type moved to the kernel
├── Directory.Build.props              ← shared MSBuild properties
├── Directory.Packages.props           ← centralized package versions
├── .editorconfig                      ← rules for entire src/
│
├── Meta/                             ← host composition in the core package
│
├── Foundation/                        ← P1 — leaf-level deps
│   ├── Time/         → WoD.Sdk.Beta.Be.Foundation.Time
│   ├── Errors/       → WoD.Sdk.Beta.Be.Foundation.Errors (exception mapping; value types in the kernel)
│   ├── Validation/   → WoD.Sdk.Beta.Be.Foundation.Validation
│   └── Serialization/ → WoD.Sdk.Beta.Be.Foundation.Serialization
│
├── Observability/                     ← P1
│   ├── Logging/
│   ├── Tracing/
│   ├── Metrics/
│   └── HealthChecks/
│
├── Web/                               ← P1
│   ├── Hosting/
│   ├── OpenApi/
│   ├── ProblemDetails/
│   ├── RateLimit/
│   ├── OutputCache/
│   ├── SecureHeaders/
│   └── Cors/
│
├── Mediator/                          ← P2
├── Data/                              ← P3
├── Caching/                           ← P3
├── Http/                              ← P3
├── Messaging/                         ← P4
├── Jobs/                              ← P4
├── Comms/                             ← P4
├── Tenancy/                           ← P5
├── Ai/                                ← P5
├── FeatureFlags/                      ← P5
├── Realtime/                          ← P6
├── Storage/                           ← P6
├── Search/                            ← P6
├── Workflow/                          ← P6
│
└── Testing/                           ← P0 — parallel, ships continuously
    ├── Assertions/
    ├── Containers/
    ├── Verify/
    ├── Bogus/
    └── WireMock/

apps/                                  ← (planned) sandbox sibling of src/
└── playground/                        ← Aspire AppHost end-to-end demo
```

## Core capability folder shape

The core project compiles these folders into `WoD.Sdk.Beta.Be`. The [package registry](package-registry.md#published-package-family)
lists the projects that produce NuGets.

```
src/<area>/<package>/
├── <Module>Module.cs                      ← `Add<Module>` IServiceCollection extension
├── <Public types>.cs                      ← API surface
├── Internal/                              ← anything `internal class`
├── <Module>.standard.md                   ← RFC 2119 behavioral contract
├── <Module>.spec.md                       ← API + usage snippets
├── <Module>.tests.cs                      ← runnable examples (xUnit)
└── <Folder>.md                            ← folder lead doc (PascalCase folder name, e.g. `Time.md`) — 1-screen quickstart. NOT `README.md` (only the repo root may be `README.md`)
```

> No `tests/` separate folder. Test files live next to the wrapper they document.
> Folder lead doc is `{Folder}.md` (PascalCase, matching the folder), never a per-folder `README.md` — see `repo-structure.md` §3.

## Package-id grammar

The package-id / folder / namespace shape is SDK-architecture and lives here. **Symbol-level naming** (extension-class / registration-method / options / predicates / data-verbs / acronyms / banned symbols) is centralized in `wod-ws/conventions/development/backend/code-style/naming.md` and applies to this repo.

- **NuGet package id**: `WoD.Sdk.Beta.Be[.<Role>]` — the eight IDs are listed in the [package registry](package-registry.md#published-package-family)
- **Folder name**: `PascalCase`, matching the package-id / namespace segment 1:1 (`Time/`, `OutputCache/`, `FeatureFlags/`). Provider leaves nest under their concept parent — `Comms/Email/MailKit/` → `…Comms.Email.MailKit`, not a flat `Comms/EmailMailKit/`
- **Namespace**: follows the folder tree under `WoD.Sdk.Beta.Be`, file-scoped (`namespace WoD.Sdk.Beta.Be.Time;`)
- **Linux CI is case-sensitive** — build-file path globs (`DefaultItemExcludes`, `.slnx` paths, workflow `dotnet pack` paths) must match the on-disk PascalCase exactly; a lowercased path silently no-ops on `ubuntu-latest`

The core package ID is `WoD.Sdk.Beta.Be`. Its capability namespaces include
`WoD.Sdk.Beta.Be.Foundation.Validation` and `WoD.Sdk.Beta.Be.Caching.Redis`.

## Layering rule

**Foundation can not import domain packages.** Foundation = `time`, `errors`, `results`, `validation`, `serialization`. Domain = everything else.

Domain packages can reference any sibling domain. Convention: keep dependencies one-way where natural; cycles never.

**Kernel.** `WoD.Sdk.Beta.Be.Abstractions` (`src/Abstractions/`) sits below core and references nothing — no
`FrameworkReference`, no `PackageReference`. Core references it and never a package from a domain repo; a domain's
`{Domain}.Abstractions` contract references the kernel only. A type enters the kernel only when it is BCL-only and
core's own code reads it or the contracts of two repos use it; it keeps its namespace and core forwards it
(`src/Properties/KernelTypeForwarders.cs`). Rule: `wod-ws/conventions/development/repo/structure/domain-structure.md` § Kernel.

This mirrors the UI lib's foundation/domain rule. Future: enforce via custom Roslyn analyzer.

## Per-package file conventions

- Use **file-scoped namespaces** (`namespace WoD.Sdk.Beta.Be.Time;`)
- Use **C# 13+** features freely (primary constructors, collection expressions, partial properties)
- **Nullable enabled** + warnings as errors for nullability
- **`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`** on every csproj
- **Every public type has XML doc comment** (enforced via analyzer)
- **No `internal sealed class _<Helper>`** style — prefer `internal sealed class XxxHelper`

## Solution organization

Single `WoD.Sdk.Beta.Be.slnx` at `src/` root, split into `Libraries` and `Tests` solution folders.

## Versioning

- All packages ship as `11.y.z-beta`.
- Single version across all eight packages — bumped together by CI on push to `main`; the kernel versions in lockstep with core.
- Consumers should pin exact versions for stability

## Doc strategy (three layers)

We wrap the .NET ecosystem (~10K+ packages reachable via composition). We can't maintain samples for every underlying lib — they change weekly. We maintain docs for **our wrappers**, whose cadence is our cadence. (The wrapper-doc *format* — `*.standard.md` / `*.spec.md` / xUnit-as-docs — is in `wod-ws/conventions/.../code-style/documentation.md`; the *strategy* is here.)

- **Layer 1 — wrapper code (always)**: each wrapper folder ships its `<Module>.standard.md` (RFC 2119 contract), `<Module>.spec.md` (API + usage), `<Module>.tests.cs` (runnable xUnit examples — the "Storybook for backend"), and the `{folder}.md` lead doc (1-screen quickstart + see-also)
- **Layer 2 — playground (one per repo)**: `apps/playground/` — a single .NET Aspire AppHost booting the meta-package end-to-end (DB, cache, messaging, identity, OTel dashboard). For onboarding, pre-release smoke, and cross-package debugging. Updated per major release, not per-wrapper
- **Layer 3 — underlying-lib reference (lazy)**: we do **not** maintain showcase content for EF Core / Polly / Serilog etc. — the wrapper's XML `<remarks>` and `spec.md` `## See also` link to canonical lib docs; subtle findings land **reactively** in the `wod-kb` org, never preemptively

**Cadence rule** — doc churn = *our* wrapper churn. If a wrapper doesn't change this month, its docs don't either; an underlying lib shipping 12 patch releases is irrelevant unless one breaks our wrapper (then bump the wrapper + update its spec). **Never write a sample app per underlying lib** — that's the 10K-packages trap.

## Build / pack

Eight release projects produce NuGets. Seven test projects evaluate `IsPackable=false`.
CI tests and verifies the release revision before publishing the family in lockstep.

Adding a published package (first done for the kernel, `10.0.77-beta`), all in one commit; paths from the code dir:

1. Create the project under `src/`, `PackageId` `WoD.Sdk.Beta.Be.{Name}`, namespaces `WoD.Sdk.Beta.Be.*`.
2. Add it to `src/WoD.Sdk.Beta.Be.slnx` under `/Libraries/`.
3. Add its folder to the mono-lib's `DefaultItemExcludes` in on-disk casing; add a `ProjectReference` if core depends on it.
4. Add its `dotnet pack` line to `.github/workflows/publish.yml` (repo root).
5. Add the id to `scripts/verify-release-packages.sh`, `scripts/verify-published-packages.sh`, `scripts/test-verify-published-packages.py` and `scripts/unlist-packages.sh`.
6. Add its row to [package-registry.md](package-registry.md) and update the count above.
7. Check locally: a Release pack of every project, then `scripts/verify-release-packages.sh`.

- No registry step: the first push of the workflow's `GITHUB_TOKEN` creates a new id in the `wod-sdk-beta` GitHub
  Packages feed (`https://nuget.pkg.github.com/wod-sdk-beta/index.json`); no policy or secret exists. Symbol packages
  stay in the retained Actions artifact.
- nuget.org mirror: GitHub Packages is first and nuget.org holds the same version. Job `mirror` runs only after the
  publish job succeeded, pushes the retained packages by trusted publishing (`NuGet/login`, no stored token) and
  derives its ids from `scripts/verify-published-packages.sh`. A failed mirror re-runs its own job, never a new version,
  and leaves the release as it is. `gh workflow run publish.yml -f mirror_version=11.0.12-beta` builds and publishes
  nothing: it downloads that version from GitHub Packages and mirrors it (without symbol packages).
- Deleting: GitHub Packages has no unlist. `gh workflow run publish.yml -f unlist=10.0.85-beta` (the family) or
  `-f unlist='<id>@<version> …'` releases nothing, deletes those versions through `scripts/unlist-packages.sh`, then
  unlists them on nuget.org; a deleted version cannot be restored and its number cannot be pushed again.
- Recovery after a failed publish: the bump is pushed only after the publish, so main still holds the old version;
  `gh workflow run publish.yml` with no `unlist` releases again with no source change, and `--skip-duplicate` skips
  any package already pushed at that number.
- Types moved out of core also get a `[TypeForwardedTo]` line in `src/Properties/KernelTypeForwarders.cs`.
- A companion package with a `ProjectReference` to core (`Testing.Data`, `Testing.Integrations`, `Testing.Messaging`)
  adds `<FrameworkReference Include="Microsoft.AspNetCore.App" />`, or restore fails with `NU1109`: core pulls DI
  `>= 10.0.9` transitively while `Directory.Packages.props` pins it at `10.0.3`. The base `Testing` package references
  no core and needs none.

## What does NOT live in src/

- Product-specific tests; SDK contract and integration tests live in the seven `*.Tests` projects.
- Sample apps for individual packages — only `apps/playground/` end-to-end
- Documentation generators — `engineering/` is hand-authored markdown
