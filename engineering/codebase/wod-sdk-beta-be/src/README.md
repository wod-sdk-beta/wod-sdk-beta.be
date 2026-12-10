# WoD.Sdk.Beta.Be

> Beta-forever .NET 11 be sdk — **one class library, divided by folders**. Foundation, observability, web, mediator, identity, and data concerns ship in a single package.

## Why a mono-lib

Granular per-concern packages cost a create-csproj → wire-references → build-graph → version-bump cycle on every change. This package collapses that: one build, one push, fast iteration. The folder tree under `src/` is the division (`data/dapper/`, `foundation/errors/`, `identity/jwt/`, …); namespaces are unchanged (`WoD.Sdk.Beta.Be.Data.Dapper`, etc.).

Granular packages return once the surface is mature and saturated. Cost accepted until then: a large transitive closure (every DB driver, OpenTelemetry, Serilog, …).

Test helpers ship separately as **`WoD.Sdk.Beta.Be.Testing`** so xUnit / Testcontainers never enter a production reference.

Two BCL-only packages arrive with this one, on the same version: **`WoD.Sdk.Beta.Be.Abstractions`** (the kernel — `Result`, `AppError`, `IEvent`, `ICurrentUserService`, namespaces unchanged) and **`WoD.Sdk.Beta.Be.Data.Abstractions`**. A domain contract references the kernel alone.

## Layout

```
src/
├── WoD.Sdk.Beta.Be.csproj        ← this lib (globs every shipping folder)
├── foundation/  observability/  web/  mediator/  identity/  data/
└── testing/                          ← separate mono-lib (test helpers)
```

## Build

```bash
cd src
dotnet restore WoD.Sdk.Beta.Be.slnx -m:1
MSBUILDDISABLENODEREUSE=1 dotnet build WoD.Sdk.Beta.Be.slnx --no-restore -m:1
```

Each concern keeps its own folder lead doc `{folder}.md` / `*.spec.md` / `*.standard.md` in its folder as documentation (lead doc is `{folder}.md`, never a sub-folder `README.md`).
