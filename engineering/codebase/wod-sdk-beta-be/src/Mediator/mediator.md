# WoD.Sdk.Beta.Be.Mediator

> In-process MediatR-API-compatible mediator. No MediatR dependency — WoD implementation under MIT.

## Why

MediatR moved to a commercial license in 2025. This package preserves the same surface (`IRequest<T>`, `IRequestHandler<,>`, `INotification`, `INotificationHandler<>`, `IPipelineBehavior<,>`, `IMediator`) so existing code migrates with a namespace swap.

## Install

```
dotnet add package WoD.Sdk.Beta.Be.Mediator
```

## Usage

```csharp
using WoD.Sdk.Beta.Be.Mediator;

builder.Services.AddMediator(typeof(Program).Assembly);

// register pipeline behaviors
builder.Services.AddMediatorBehavior(typeof(LoggingBehavior<,>));
```

### CQRS + result (`Cqrs/` · `Result/`)

Intent markers + the standard result union layered over the primitives:

```csharp
public sealed record GetCodeQuery(Guid Id) : IQuery<AppResult<GetCodeResult.Success, GetCodeResult.Failure>>;

// dispatch via the SendAsync facade, collapse via .Match
(await sender.SendAsync(new GetCodeQuery(id), ct)).Match<IActionResult>(
    onSuccess: ok => Ok(ok.Data),       // or () => NoContent() for void-ish commands
    onFailure: fail => Problem(fail.Error.ErrorMessage));
```

- `Cqrs/` — `IQuery<T>` / `ICommand<T>` / `ICommand` + `IQueryHandler` / `ICommandHandler` (markers over `IRequest`/`IRequestHandler`; same DI scan) + `SendAsync` on `ISender`.
- `Result/` — `AppResult<TSuccess, TFailure>` closed union (`Success`/`Failure` cases) + `ISuccessResult` / `IFailureResult` / context markers + `.Match`. See `wod-ws/conventions/development/backend/foundation/result-pattern.md`.

See [Mediator.spec.md](./Mediator.spec.md) for the full surface and patterns.

## Registration

`AddMediator` is safe to repeat: handlers and interceptors register once per type, `MediatorOptions` once per container,
and a later call's `configure` runs after an earlier one. `ExceptionToResult = false` makes the always-registered
exception interceptor pass through, so a module's opt-out survives the service's own `AddMediator`.
## See also

- [Standard](./Mediator.standard.md) · [Spec](./Mediator.spec.md)
- Companion behaviors: `Mediator.Validation`, `Mediator.Logging`, `Mediator.Authorization`, `Mediator.Idempotency` (its stores live in the [Idempotency](../Idempotency/idempotency.md) area)
