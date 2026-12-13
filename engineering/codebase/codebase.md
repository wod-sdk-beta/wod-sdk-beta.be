# codebase

*Last updated: 2026-12-13*

One NuGet mono-lib, one code dir (per [`sdk-structure.md`](../../../../../conventions/development/repo/structure/sdk-structure.md)).

- [`wod-sdk-beta-be/`](./wod-sdk-beta-be/) — the `WoD.Sdk.Beta.Be` package: `src/` holds every csproj, `WoD.Sdk.Beta.Be.slnx`, `Directory.{Build,Packages}.props`, and `.editorconfig`.

| Run from | Command |
|---|---|
| `wod-sdk-beta-be/src` | `dotnet build WoD.Sdk.Beta.Be.slnx -m:1` (`-m:1` + `MSBUILDDISABLENODEREUSE=1` + `ulimit -n 65535` avoid EMFILE on macOS) |
| repo root (CI) | `publish.yml` sets `defaults.run.working-directory: engineering/codebase/wod-sdk-beta-be` — every `src/…` path in the workflow is code-dir-relative |

Package conventions + layering rules: repo-root [`CLAUDE.md`](../../CLAUDE.md) · shape: [`../architecture/package-layout.md`](../architecture/package-layout.md).

## Area-to-suite map

The seven test suites split by the host a test needs, not by source area, so a source folder's tests may sit in several suites (audit BE1-26: a mirror split would add about four csprojs and CI time for no coverage change). Run a suite from `wod-sdk-beta-be/src` with `dotnet test <Suite>.Tests --no-build -nologo`.

| Suite | Host it needs | Holds the tests of | Docker |
|---|---|---|---|
| `Architecture.Tests` | none: reads assemblies and an EF model | layer rules (`Dependencies/LayerRulesTests`, the migration engine's web freedom), entity naming, the naming kits' self-tests | no |
| `Foundation.Tests` | none: pure unit | `Foundation` (Errors, Results, Options, Security, Time, …) and the host-free parts of Audit, Caching, Codes, Comms, Geo, Jobs, Localization, Media, Storage | no |
| `Mediator.Tests` | in-process, SQLite | `Mediator` pipeline and interceptors, and the unit tests of the `Idempotency` stores (in-memory, SQL on SQLite, Redis) | Redis store tests |
| `Web.Tests` | ASP.NET `TestServer` | `Web` (hosting, errors, rate limits, quotas, HTTP idempotency, secure headers, …), plus the Http, Observability, Tenancy resolution, Ai, FeatureFlags, Realtime, Integrations and Webhooks surfaces mounted in a host | Redis and PostgreSQL tests |
| `Data.Tests` | PostgreSQL, Azurite and S3Mock containers | `Data` (EF and Dapper repositories, sessions and units, transactions, tenancy stamping), Postgres caches, blob stores, the Postgres idempotency store | yes |
| `Messaging.Tests` | in-memory, plus RabbitMQ, Kafka, NATS, Redis and PostgreSQL containers | `Messaging` (buses, outbox and inbox, sagas, webhooks) and its broker adapters | broker and Postgres tests |
| `Migrations.Tests` | SQLite temp-file databases; PostgreSQL for the locking and enum cases | `Data/Migrations` (engine, CLI, verbs) | Postgres cases |

Rule of thumb: a test that needs no host goes to `Foundation.Tests` (or `Architecture.Tests` when it reads assemblies); one that mounts a request pipeline goes to `Web.Tests`; one that needs a real database or broker goes to `Data.Tests`, `Messaging.Tests` or `Migrations.Tests`. Layer rules always go to `Architecture.Tests`.
