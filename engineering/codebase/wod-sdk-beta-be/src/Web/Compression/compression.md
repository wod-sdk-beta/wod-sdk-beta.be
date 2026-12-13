# WoD.Sdk.Beta.Be.Web.Compression

> Response compression — Brotli + Gzip with `Fastest` level.

## Install

```
dotnet add package WoD.Sdk.Beta.Be.Web.Compression
```

## Usage

```csharp
builder.Services.AddBrotliGzipCompression();

var app = builder.Build();
app.UseResponseCompression();
```

## What stays uncompressed

Compressing a secret next to input the caller shapes lets the encoded size leak it (BREACH), so two kinds of response
go out as written even when the client accepts `br` or `gzip`:

- a response that says `Cache-Control: no-store`, in any casing and next to other directives (`private, no-store, max-age=0`) — the mark of a token or another secret;
- an endpoint or group marked `.WithoutResponseCompression()`:

```csharp
app.MapPost("/session/export", ExportAsync).WithoutResponseCompression();
```

### Set `no-store` before the body starts

The framework decides at the first write of the body, ahead of the `Response.OnStarting` callbacks, so the mark has to be
on the response by then:

- middleware ahead of `next` (`context.Response.Headers.CacheControl = "no-store"; await next(context);`);
- `[ResponseCache(NoStore = true)]` on a controller or an action;
- endpoint code, before it writes.

A `Cache-Control: no-store` set inside `Response.OnStarting` is too late: the body is already encoded and goes out
compressed. Mark such an endpoint `.WithoutResponseCompression()` instead. A host that sends `no-store` on every answer
sends every answer uncompressed.

Cacheable JSON and the rest keep compressing. `AddBrotliGzipCompression` registers the provider that makes the choice;
a host that registers its own `IResponseCompressionProvider` afterwards owns the rule.
