# IP location

> Country, and optionally city, for an IP address from a MaxMind DB file — free now, paid later, one contract.

```csharp
// Free: DB-IP Lite, downloaded monthly into a writable volume.
builder.Services.AddDbIpLiteIpLocation(options =>
{
    options.DatabaseDirectory = "/data/geo";
    options.DownloadTimeout = TimeSpan.FromMinutes(10);   // default; one attempt, headers and body
});

// Or a provisioned file: GeoLite2, a paid GeoIP2 database, or a DB-IP file baked into the image.
builder.Services.AddMmdbIpLocation(options => options.DatabasePath = "/data/geo/GeoIP2-Country.mmdb");

// Request path: in-memory and synchronous.
IpLocationModel? location = broker.Locate(httpContext.Connection.RemoteIpAddress!);
string? country = location?.CountryCode;
```

## Behavior

- `IIpLocationBroker.Locate` returns `null` for private, reserved and unknown addresses.
- The broker reads the whole file into memory; `Locate` is a memory read and never does file IO or blocks on a lock.
- A reload builds the new reader first and swaps it in with one atomic write, so a lookup runs against the old database or the new one, never a mix. Each reader sits in a holder with a reference count: a lookup takes one lease (a lock-free compare-and-swap) and gives it back when done, and the replaced reader is disposed when the last lookup holding it finishes, never under a lookup and never left to leak (a memory-mode reader owns a native mapping of the whole database, about the file size, that no finalizer frees). Disposing the broker releases the current reader the same way, and lookups after that resolve nothing.
- A reload runs off the request path, in two ways: the DB-IP download service signals it right after it moves a new file into place, and a timer checks the file's write time every `ReloadCheckInterval` (default one minute) for a file replaced from outside, such as a volume refreshed by another job or a file that appears after startup.
- The first file read happens when the host starts, not on the first request: `AddMmdbIpLocation` registers a hosted warm-up service (once, `TryAddEnumerable`) that builds the broker and loads the file in `StartAsync`; `AddDbIpLiteIpLocation` includes it ahead of the download loop. A missing file at start is one warning (event 7102), the host starts, and the timer loads the file when it appears. Without a host (a plain `ServiceProvider`), the file is read when the broker is first resolved.
- A missing or corrupt file resolves nothing, logs, and keeps the last good database.
- An IPv4-only database returns `null` for IPv6 clients; IPv4-mapped IPv6 addresses resolve.
- `RemoteIpAddress` is the real client only when forwarded headers come from trusted proxies.

## DB-IP Lite refresh

- `AddDbIpLiteIpLocation` downloads `dbip-{edition}-lite-{yyyy-MM}.mmdb.gz` at startup and each `RefreshInterval`.
- Before the current month is published, the previous month's release fills the gap.
- A release replaces the local file only after it opens as a valid database, within `MaxDatabaseBytes`.
- One download attempt, response body included, may take `DownloadTimeout` (default 10 minutes, must be above zero and at most 2147483647 milliseconds, the `HttpClient.Timeout` limit, and not infinite; it is also the named client's `HttpClient.Timeout`, `IpLocationConstants.DbIpLiteHttpClientName`). A timeout keeps the installed database, logs a warning and retries at the next `RefreshInterval`; it never faults the hosted service or stops the host. A host shutdown still cancels the refresh.
- Any other refresh fault, or a cancellation the host did not ask for, is logged and retried at the next interval as well.
- `Edition = City` adds subdivision, city and coordinates; the download is far larger.
- `EnableDownload = false` serves only a file already in the directory, such as a test fixture's.

## Licensing

- DB-IP Lite data is licensed CC BY 4.0. Show **IP Geolocation by DB-IP** linking to <https://db-ip.com>.
- GeoLite2 needs a free MaxMind account and licence key; GeoIP2 is paid. Both use `AddMmdbIpLocation`.
- The reader is `MaxMind.Db` (Apache-2.0). No database file ships inside the SDK package.
