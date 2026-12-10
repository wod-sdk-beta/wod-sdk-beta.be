# WoD.Sdk.Beta.Be.Guards

> Re-exports [Ardalis.GuardClauses](https://github.com/ardalis/GuardClauses) + adds wod-specific guards (slug, ULID).

## Install

```
dotnet add package WoD.Sdk.Beta.Be.Guards
```

## Usage

```csharp
using Ardalis.GuardClauses;
using WoD.Sdk.Beta.Be.Guards;

public sealed class ProductHandle
{
    public string Slug { get; }

    public ProductHandle(string slug)
    {
        Slug = Guard.Against.NotSlug(slug, nameof(slug));
    }
}
```

## See also

- [Ardalis.GuardClauses](https://github.com/ardalis/GuardClauses)
