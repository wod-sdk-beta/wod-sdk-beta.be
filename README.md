# wod-sdk-beta.be

> Beta-forever .NET 11 be sdk — wraps the .NET ecosystem behind opinionated, descriptively-named registration extensions (`AddJwtBearerAuthentication`, `AddOpenTelemetryTracing`, `AddPerIpSlidingWindowRateLimit`, …) so a `Program.cs` becomes 1–2 liners per concern instead of 100.

## Capability status

| Phase | Bundle | Status |
|---|---|---|
| P0 | Testing scaffold (parallel track) | ✅ Shipped in the testing packages |
| P1 — foundation | `time`, `errors`, `results`, [validation](./engineering/architecture/package-registry.md#foundation-validation), `serialization`, `guards`, `value-objects` | ✅ Shipped |
| P1 — observability | `logging`, `tracing`, `metrics`, `healthchecks`, `otlp`, `prometheus`, `azure-monitor`, `datadog` | ✅ Shipped |
| P1 — web | `hosting`, `openapi`, `problemdetails`, `ratelimit`, `outputcache`, `secureheaders`, `cors`, `compression`, `versioning` | ✅ Shipped |
| P2 — mediator | `mediator`, `mediator.{validation, logging, authorization, idempotency}` | ✅ Shipped |
| P2 — identity | `identity.{jwt, cookies, oidc}`, `oauth.{16 providers}`, `mfa.{totp, webauthn}`, `password-hashing.argon2`, `otp` + `otp.telegram`, `jwt.issuance` | ✅ shipped |
| P3 | persistence + outbound | 🚧 `data` ✅ · `http` ✅ · `caching` deferred |
| P4 | distributed essentials | 🚧 `comms/email` ✅ · `jobs/hangfire(+postgres)` ✅ · messaging + webhooks planned |
| meta | `AddApiDefaults()` / `UseApiDefaults()` one-import boot floor | ✅ |
| P5 | SaaS-shaped (tenancy + AI + flags) | planned |
| P6 | heavy domain extensions | planned |

Ships eight lockstep NuGets: the production mono library, the BCL-only kernel `WoD.Sdk.Beta.Be.Abstractions`
(Result, AppError, IEvent, ICurrentUserService), web-free data abstractions, the `wod-migrate` tool and four testing
libraries. Area-by-area status and package IDs:
[`engineering/architecture/package-registry.md`](./engineering/architecture/package-registry.md).

OAuth sign-in providers (16): Google, Microsoft, GitHub, Apple, Facebook, LinkedIn, Discord, Slack, GitLab, Amazon, Twitch, Spotify, Yandex, Reddit, Notion, VK. Passwordless: `AddOtpService` + `AddTelegramOtpDelivery` + `AddJwtTokenIssuance`.

## Validation

- [Foundation validation guide](./engineering/codebase/wod-sdk-beta-be/src/Foundation/Validation/validation.md) covers rule declaration, registration and field errors.
- [Validation and result design notes](./engineering/architecture/analysis/validation-and-result-pattern.md) record the design history.

## Quick start

```csharp
using WoD.Sdk.Beta.Be;

var builder = WebApplication.CreateBuilder(args);

// One call = serilog + otel + health + proxy hosting + openapi + problemdetails
//            + rate limit + output cache + compression (all flag-off-able).
builder.AddApiDefaults(o => o.ValidatorAssemblies.Add(typeof(Program).Assembly));

// Per-app concerns stay explicit:
builder.Services
    .AddMediator(typeof(Program).Assembly)
    .AddMediatorValidationBehavior()
    .AddMediatorLoggingBehavior()
    .AddJwtBearerAuthentication(o =>
    {
        o.Issuer   = "https://issuer";
        o.Audience = "my-api";
        o.MetadataAddress = new Uri("https://issuer/.well-known/openid-configuration");
        o.Algorithm = Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256;
    });

var app = builder.Build();
app.UseApiDefaults(pipeline =>
{
    pipeline.UseAuthentication();
    pipeline.UseAuthorization();
});
app.MapGet("/", () => "ok");
app.Run();
```

Need per-concern control? Every piece `AddApiDefaults` wires is a public extension you can call
directly — the expansion is listed in [`src/Meta/Meta.md`](./engineering/codebase/wod-sdk-beta-be/src/Meta/Meta.md).

## Read these first

- [`engineering/architecture/analysis/philosophy/ideas.md`](./engineering/architecture/analysis/philosophy/ideas.md) — encyclopedia of the .NET ecosystem (no verdicts)
- [`engineering/architecture/analysis/philosophy/targets.md`](./engineering/architecture/analysis/philosophy/targets.md) — verdicts (DONE / NOW / NEXT / LATER / MAYBE / SKIP / LOCKED)
- [`engineering/architecture/package-layout.md`](./engineering/architecture/package-layout.md) — repo + per-package shape + three-layer doc strategy

## Build

```bash
cd engineering/codebase/wod-sdk-beta-be/src
ulimit -n 65535          # macOS — avoid EMFILE
export MSBUILDDISABLENODEREUSE=1
dotnet restore WoD.Sdk.Beta.Be.slnx -m:1
dotnet build WoD.Sdk.Beta.Be.slnx --no-restore -m:1
```

## Release

`src/Directory.Build.props` owns the shared `11.y.z-beta` version. Each main push runs
`.github/workflows/publish.yml`: bump once, create the release commit/tag, restore, build, test,
pack and verify all eight NuGets, publish them to GitHub Packages (`https://nuget.pkg.github.com/wod-sdk-beta/index.json`),
push the commit/tag, then verify GitHub Packages and the tag. GitHub Packages is the primary source and restoring from it
needs a token with `read:packages`; job `mirror` then pushes the same versions to nuget.org by trusted publishing. A failed
mirror is re-run on its own, and `gh workflow run publish.yml -f mirror_version=<version>` mirrors an existing version.
The workflow retains the packages and `release-manifest.txt` as one Actions artifact.

## License

MIT.
