# ProblemDetails

*Last updated: 2026-12-13*

> RFC 9457 HTTP errors and trace context from `WoD.Sdk.Beta.Be`.

```csharp
using WoD.Sdk.Beta.Be.Web.ProblemDetails;
builder.Services.AddHttpProblemDetails();
var app = builder.Build();
app.UseHttpProblemDetails();
```

`AddTraceAwareProblemDetails()` remains the lower-level registration.
The complete opt-in HTTP boundary adds the SDK exception chain, status pages and MVC result normalization.

## One pipeline

`AddApiDefaults`/`UseApiDefaults` call `AddHttpProblemDetails`/`UseHttpProblemDetails`, so a malformed body or a missing
`required` member answers `400`, an oversized one `413`, and 404/405 carry problem bodies with `no-store`.
`AddTraceAwareProblemDetails` and `AddAppExceptionHandling` stay as `[Obsolete]` entry points for existing hosts.

A `BadHttpRequestException` that reaches the exception chain is the client's mistake, so it answers a problem with its own status (`400` validation, `413` payload too large, `415` unsupported media type), never the `500` fallback:
a minimal API where `RouteHandlerOptions.ThrowOnBadRequest` is on (Development), and a route that reads its body by hand past Kestrel's body limit.
`AddAppExceptionHandling` carries `BadHttpRequestExceptionHandler` (Information log, no wire text in the response); under `AddHttpProblemDetails`, `HttpRequestProblemExceptionHandler` takes it first.
Outside Development a minimal API answers a binding failure itself (`400` with a problem body, `415` with none) and throws nothing.

A minimal-API endpoint renders an `AppError` with `error.ToProblemResult()`, and a `Result`, `Result<T>` or
`AppResult<T>` with `ToHttpResult(onSuccess)` (`MinimalApiResultExtensions`): the registered factory decides status and body.
## Document responses

A public site's document routes answer their own HTML error page; every other route keeps problem JSON.

```csharp
[DocumentResponses]                                   // a controller or an action
public sealed class JournalController : Controller { /* return a ContentResult with status 404 */ }

app.MapGroup("/journal").WithDocumentResponses();     // an endpoint, a route group or MapControllers()
```

- A marked endpoint keeps what it writes: the MVC result filter leaves its `4xx`/`5xx` results alone.
- Status-code pages skip it, so an empty `NotFound()` stays an empty 404.
- An unhandled exception there still answers problem JSON, with the usual trace ids.
- Its error statuses still carry `Cache-Control: no-store`.
- `[ApiController]` maps client errors itself; leave it off document controllers.

[API](HttpProblemDetails.spec.md) · [Contract](HttpProblemDetails.standard.md) ·
[ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/error-handling) ·
[RFC 9457](https://www.rfc-editor.org/rfc/rfc9457)
