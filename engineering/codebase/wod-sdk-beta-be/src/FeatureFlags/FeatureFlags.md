# FeatureFlags

*Feature toggles via Microsoft.FeatureManagement (default) or any OpenFeature provider, behind one `IFeatureFlags`.*

Namespace root: `WoD.Sdk.Beta.Be.FeatureFlags`.

## Surface

| Folder | Surface | Role |
|---|---|---|
| `Core/` | `AddFeatureFlags()`, `IFeatureFlags` / `FeatureManagerAdapter` | Microsoft.FeatureManagement + vendor-neutral facade |
| `OpenFeature/` | `AddOpenFeatureFlags(configure)`, `OpenFeatureFeatureFlags`, `AddOpenFeatureClient(clientName?)` | `IFeatureFlags` over an OpenFeature `IFeatureClient`; vendor SDKs plug in as OpenFeature providers |

## Quickstart — config-driven flags

```csharp
builder.Services.AddFeatureFlags();     // reads the "FeatureManagement" config section; enables [FeatureGate]

public sealed class Checkout(IFeatureFlags flags)
{
    public async Task PayAsync(CancellationToken ct)
    {
        if (await flags.IsEnabledAsync("NewPaymentFlow", ct)) { /* … */ }
    }
}
```

```jsonc
// appsettings.json
"FeatureManagement": { "NewPaymentFlow": true, "BetaBanner": { "EnabledFor": [ { "Name": "Percentage", "Parameters": { "Value": 25 } } ] } }
```

`AddFeatureFlags()` returns the `IFeatureManagementBuilder`, so you can chain `.AddFeatureFilter<MyFilter>()` or
`.WithTargeting()` (user = `User.Identity.Name`, groups = role claims). `[FeatureGate("Name")]` gates MVC actions/controllers.

## Gates

```csharp
app.MapGroup("/pricing").RequireFeatures("NewPricing");          // minimal APIs: 404 while any flag is off

services.AddMediatorFeatureGatingInterceptor();                    // mediator: IFeatureGated requests → NotFound
public sealed record PreviewInvoiceQuery(Guid Id) : IQuery<InvoiceDto>, IFeatureGated
{
    public IReadOnlyList<string> RequiredFeatures => ["NewPricing"];
}
```

A disabled feature answers as missing (`404` / `AppErrorType.NotFound`), so dark features reveal nothing.

## Quickstart — OpenFeature (vendor providers)

```csharp
builder.Services.AddOpenFeatureFlags(openFeature => openFeature.AddProvider(_ => new MyVendorProvider(apiKey)));

public sealed class Banner(IFeatureFlags flags)      // the same call sites as the Microsoft.FeatureManagement path
{
    public ValueTask<bool> ShowAsync(CancellationToken ct) => flags.IsEnabledAsync("beta-banner", ct);
}
app.MapGroup("/beta").RequireFeatures("beta-banner");   // 404 while the provider says off
```

`AddOpenFeatureFlags(Action<OpenFeatureBuilder>)` sits on OpenFeature's own packages (`OpenFeature.DependencyInjection`,
`OpenFeature.Hosting`, both `2.2.0`, matching `OpenFeature`). It calls `AddOpenFeature`, adds the hosted lifecycle (the provider is
set when the host starts and shut down when it stops), keeps an `IFeatureClient` registered (OpenFeature's own, else
`AddOpenFeatureClient`) and serves `IFeatureFlags` as `OpenFeatureFeatureFlags` (scoped), so `RequireFeatures`, the mediator
feature gate and every `IFeatureFlags` consumer read the provider. `AddOpenFeatureClient` stays for code that takes `IFeatureClient`
directly (variants, strings, numbers, objects).

- **One provider per host.** OpenFeature wins over `AddFeatureFlags()` whichever is called first; `[FeatureGate]` and `IFeatureManager`
  stay on Microsoft.FeatureManagement.
- **Default is off.** `IsEnabledAsync` asks for a boolean with default `false`: a flag the provider does not know, a provider that is
  not ready and an evaluation error all read as off, so the gate answers `404`, the same as a missing Microsoft.FeatureManagement flag.
- **In-memory provider for tests.** `builder.AddProvider(_ => new InMemoryProvider(flags))`. In `OpenFeature.DependencyInjection` 2.2.0 the
  `AddInMemoryProvider(Action<...>)` shortcut leaves the options' `HasDefaultProvider` false, so the provider is never set and every flag
  reads as off with `ProviderNotReady`; use `AddProvider`.
- OpenFeature's `Api.Instance` is process-wide: tests that set a provider must not run in parallel with each other.

Tests: `Web.Tests/FeatureFlags/OpenFeatureFlagsTests.cs` (adapter, gate on either provider, registration order), `FeatureGateTests.cs`
(Microsoft.FeatureManagement path).

## Roadmap (not yet built)

Vendor adapters as OpenFeature providers: ConfigCat · LaunchDarkly · GrowthBook · Unleash · Esquio. Variant assignment + experiment tracking.
Known and not changed here: `FeatureManagerAdapter` checks the token before the call only and is registered scoped.
