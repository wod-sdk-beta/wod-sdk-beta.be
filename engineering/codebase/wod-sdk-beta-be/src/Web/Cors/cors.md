# WoD.Sdk.Beta.Be.Web.Cors

> CORS policy presets.

## Install

```
dotnet add package WoD.Sdk.Beta.Be.Web.Cors
```

## Usage

```csharp
builder.Services.AddDefaultCorsPolicy("https://example.com", "https://app.example.com");

var app = builder.Build();
app.UseCors(CorsServiceCollectionExtensions.DefaultPolicyName);
```

Pass no origins → `ArgumentException`: an empty list is never read as any origin. A host that serves one origin skips the
registration; `AddApiDefaults` registers the policy only when `CorsOrigins` is not empty.
