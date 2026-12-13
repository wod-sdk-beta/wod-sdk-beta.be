# Data protection

> A Data Protection key ring that survives restarts, so cookies and tokens outlive a container replacement.

Two key stores; register one.

```csharp
// Files: a mounted volume the app can read.
builder.Services.AddPersistentDataProtection(options =>
{
    options.ApplicationName = "ForeverPin";
    options.KeyDirectory = builder.Configuration["DataProtection:KeyPath"];
});

// PostgreSQL: a table in the app's database, no volume ([details](Postgres/postgres.md)).
builder.Services.AddPersistentDataProtection(options => options.ApplicationName = "ForeverPin");
builder.Services.AddPostgresDataProtectionKeys(options => options.ConnectionString = builder.Configuration.GetConnectionString("app")!);
```

| Store | Fits | Needs |
|---|---|---|
| Key directory (`FileSystemXmlRepository`) | one host, or replicas sharing a volume | a mounted volume only the app can read |
| PostgreSQL (`AddPostgresDataProtectionKeys`) | several replicas, or a host with no volume | the `data_protection_keys` migration set applied by the host's migrate run |

- Outside a local run, deployed dev included, startup fails with neither store: ephemeral keys void every cookie
  on restart. A local run is `Development` without `DEPLOY_ENVIRONMENT` ([configuration](../../Foundation/Configuration/configuration.md#local-run)).
- A host that sets both a `KeyDirectory` and the PostgreSQL store fails at startup: register one key store.
- Hosts that read each other's cookies or tokens share `ApplicationName` and the key store.
- Authentication cookies, antiforgery tokens and guest capabilities all use this key ring.
- Keys are stored unencrypted in both stores: mount the directory on a volume only the app can read, or restrict
  access to the table, or set `KeyManagementOptions.XmlEncryptor`.
- Moving a host from one store to the other starts a new ring: every cookie and token it issued stops unprotecting once.
