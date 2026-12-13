# WoD.Sdk.Beta.Be.Mediator.Logging

> Request interceptor — opens a `WoD.Mediator` span and logs request start, completion and a thrown failure at Debug through source-generated log methods.

## Install

```
dotnet add package WoD.Sdk.Beta.Be.Mediator.Logging
```

## Usage

```csharp
builder.Services.AddMediator(typeof(Program).Assembly);
builder.Services.AddMediatorLoggingBehavior();
```

Debug output (events 1001 start, 1002 completed):
```
→ GetUser
← GetUser in 4ms
```

A thrown failure propagates after one Debug line (event 1003: the exception's type name) and never an Error log; the
exception/result handling boundary records it once.

The span's status carries the outcome: an exception sets `Error` and the tag `exception.type`; a failed result
(`IsSuccess: false`) sets `Error` and, when it carries an `AppError`, the tag `error.code` (the `AppErrorType` name). A
success leaves the status unset.
