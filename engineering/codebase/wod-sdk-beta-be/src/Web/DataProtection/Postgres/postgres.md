# DataProtection.Postgres

*A PostgreSQL table as the Data Protection key ring, so every replica of an application shares one ring and a restart
or container replacement keeps every cookie, antiforgery token and capability, with no volume.*

Namespace: `WoD.Sdk.Beta.Be.Web.DataProtection.Postgres`.

## Use

```csharp
builder.Services.AddPersistentDataProtection(o => o.ApplicationName = "ForeverPin");   // no KeyDirectory
builder.Services.AddPostgresDataProtectionKeys(o => o.ConnectionString = cfg.GetConnectionString("app")!);

// The host's migrate run applies the store's set beside its own:
//   deploy → `app migrate`; local run → MigrateBespokeOnStartupAsync().
await app.Services.MigrateBespokeOnStartupAsync(app.Lifetime.ApplicationStopping);
```

```json
{ "DataProtection": { "Postgres": { "ConnectionString": "Host=db;Database=app;…", "Schema": "data_protection" } } }
```

| Setting (`DataProtection:Postgres`, applied last) | Default | Rule |
|---|---|---|
| `ConnectionString` | — | required; validated when the host starts |
| `Schema` | `data_protection` | lowercase identifier; the set claims it for one owner instance |
| `TableName` | `data_protection_keys` | lowercase identifier; fixed once applied |

## Semantics

- `GetAllElements` reads every row in `id` order; `StoreElement` inserts one row. Both are synchronous Npgsql calls: the
  key manager's contract is synchronous and it caches the ring.
- The XML is stored as the key manager gave it (`SaveOptions.DisableFormatting`, never trimmed or re-encoded) and read
  back with its whitespace (`LoadOptions.PreserveWhitespace`), so a key equals the key stored.
- `friendly_name` is unique. The insert is `ON CONFLICT (friendly_name) DO NOTHING`: a repeated name keeps the first
  copy and logs it, so a retried store or an import run twice never fails and never overwrites. Two replicas creating
  their first key at once each store their own (`key-{guid}`); the key manager reads both.
- An element offered without a friendly name is stored under `unnamed-{guid}`, so it is never lost to a clash.
- Every value is a parameter; schema and table are validated identifiers, quoted. The log line names the friendly name
  and never the key material (event 7113 stored, 7114 already stored).
- The store never creates its table: before the set is applied, a read or store throws `42P01`.
- **Keys are stored unencrypted** unless the host sets `KeyManagementOptions.XmlEncryptor`. Restrict access to the table.
- `AddPersistentDataProtection` needs no `KeyDirectory` when this store is registered, in any registration order, and
  refuses a host that sets both: register one key store.
- Safe to call again: each call adds its configure, the services register once. Also registers Data Protection itself,
  so the store works without `AddPersistentDataProtection` (a default application name then isolates the ring).

## Migration set `data_protection_keys`

- Embedded in the SDK under `Web/DataProtection/Postgres/Migrations/`; `001-data-protection-keys` creates
  `{schema}.data_protection_keys` (`id bigint identity`, `friendly_name`, `xml`, `created_at`, unique `friendly_name`).
- Owns `Schema` as owner kind `module`: history in `{schema}.data_protection_keys_migration_history`, its own advisory
  lock, the owner marker. Two applications sharing one database set different schemas.
- Connects through `ConnectionString` (a data source keyed `data_protection_keys`), unless a migrate run's key connects
  every set. Its `Release` is the SDK's version.
- `app migrate sets` describes it without a connection string; only the store and an apply need one.
- A renamed table is rewritten into the scripts in process, so only the default name applies through `wod-migrate`
  reading the SDK assembly; the image's own `app migrate` applies any name.
- Sits beside the `distributed_cache` set on one database: each set owns its own schema.

## See also

- [Data protection](../data-protection.md) — the two stores, when each fits.
- [Bespoke migrations](../../../Data/Migrations/Bespoke/bespoke.md) — named sets, schema owners, the migrate tree.
- [Caching.Postgres](../../../Caching/Postgres/postgres.md) — the sibling set this one is modeled on.
- Underlying lib: [Npgsql](https://www.npgsql.org/doc/) · [Data Protection key management](https://learn.microsoft.com/aspnet/core/security/data-protection/implementation/key-management).
