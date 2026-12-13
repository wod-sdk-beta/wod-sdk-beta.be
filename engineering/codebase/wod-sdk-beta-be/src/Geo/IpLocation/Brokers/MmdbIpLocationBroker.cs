using System.Collections;
using System.Net;
using System.Net.Sockets;
using MaxMind.Db;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Geo.Coordinates;
using WoD.Sdk.Beta.Be.Geo.IpLocation.Models;
using WoD.Sdk.Beta.Be.Http.Safety.Validators;

namespace WoD.Sdk.Beta.Be.Geo.IpLocation.Brokers;

/// <summary>Integrates MaxMind DB files — free DB-IP Lite or GeoLite2, or paid GeoIP2 — for IP location.</summary>
/// <remarks>
///   - reads the whole file into memory when the broker is built, so a lookup is a memory read
///   - <see cref="Locate"/> never does IO and never takes a lock: it reads the current reader with <see cref="Volatile"/>
///   - a reload swaps the reader atomically; it runs off the request path, either when <see cref="Reload"/> is called after the file was replaced,
///     or on a timer every <see cref="MmdbIpLocationOptions.ReloadCheckInterval"/> for a file replaced from outside
///   - each reader sits in a <see cref="ReaderHolder"/> with a reference count: a lookup leases the current holder, and a swapped-out reader is disposed when the last lookup holding it is done,
///     never under a lookup (a fatal access violation) and never left undisposed (each reader owns a native mapping of the whole database)
///   - <see cref="Dispose"/> releases the broker's own reference the same way; lookups after it resolve nothing
///   - a missing or unreadable file resolves nothing and keeps the last good database
///   - lookups never throw for data faults; they return <see langword="null"/>
/// </remarks>
public sealed partial class MmdbIpLocationBroker : IIpLocationBroker, IIpLocationReloader, IDisposable
{
    private readonly MmdbIpLocationOptions _options;
    private readonly ILogger<MmdbIpLocationBroker> _logger;
    private readonly OutboundAddressValidator _addresses = new();
    private readonly Lock _gate = new();
    private readonly ITimer _checkTimer;
    private readonly Func<string, Reader> _openReader;
    private ReaderHolder? _current;
    private DateTime _loadedWriteTimeUtc;
    private bool _reportedMissing;
    private bool _disposed;

    /// <summary>Creates the broker over the configured database file and reads it once.</summary>
    /// <param name="options">The database path and reload check interval.</param>
    /// <param name="clock">The clock that paces the background check for a replaced file.</param>
    /// <param name="logger">The logger for load and lookup failures.</param>
    public MmdbIpLocationBroker(MmdbIpLocationOptions options, TimeProvider clock, ILogger<MmdbIpLocationBroker> logger)
        : this(options, clock, logger, OpenMemoryReader)
    {
    }

    // The test seam: tests pass a reader factory that can hold a read open to control what runs at the same time.
    internal MmdbIpLocationBroker(MmdbIpLocationOptions options, TimeProvider clock, ILogger<MmdbIpLocationBroker> logger, Func<string, Reader> openReader)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(openReader);
        _options = options;
        _logger = logger;
        _openReader = openReader;

        Load(force: false);
        _checkTimer = clock.CreateTimer(
            static state => ((MmdbIpLocationBroker)state!).CheckForReplacedFile(),
            this,
            options.ReloadCheckInterval,
            options.ReloadCheckInterval);
    }

    /// <summary>Gets the holder lookups currently lease, or <see langword="null"/> before the first load and after <see cref="Dispose"/>.</summary>
    internal ReaderHolder? CurrentHolder => Volatile.Read(ref _current);

    /// <inheritdoc />
    public IpLocationModel? Locate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (!_addresses.IsAllowed(ip))
        {
            return null;
        }

        // Lease the current reader. A holder swapped out between the read and the acquire has no references left and refuses the lease, so the loop reads the newer one.
        ReaderHolder? holder;
        do
        {
            holder = Volatile.Read(ref _current);
            if (holder is null)
            {
                return null;
            }
        }
        while (!holder.TryAcquire());

        try
        {
            Reader reader = holder.Reader;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6 && reader.Metadata.IPVersion == 4)
            {
                return null;
            }

            return reader.Find<Dictionary<string, object>>(ip) is { } record ? ToModel(record) : null;
        }
        catch (InvalidDatabaseException exception)
        {
            LogLookupFailed(exception);
            return null;
        }
        finally
        {
            holder.Release();
        }
    }

    /// <inheritdoc />
    public void Reload()
    {
        lock (_gate)
        {
            Load(force: true);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            // Lookups find no holder from here on; the reader is disposed once the lookups still holding it are done.
            Interlocked.Exchange(ref _current, null)?.Release();
        }

        _checkTimer.Dispose();
    }

    // Reads the file now if it was not read yet or changed; a no-op when the constructor already loaded the current file.
    internal void Warm()
    {
        lock (_gate)
        {
            Load(force: false);
        }
    }

    internal static Reader OpenMemoryReader(string path) => new(path, FileAccessMode.Memory);

    private void CheckForReplacedFile()
    {
        // A check that finds a reload still running skips this tick; the next tick looks again.
        if (!_gate.TryEnter())
        {
            return;
        }

        try
        {
            Load(force: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A timer callback must never throw: an unhandled exception here ends the process.
            LogDatabaseLoadFailed(exception, _options.DatabasePath);
        }
        finally
        {
            _gate.Exit();
        }
    }

    // Callers hold _gate. Builds the new reader first and swaps it in with one exchange, so a lookup sees the old or the new, never a mix.
    private void Load(bool force)
    {
        if (_disposed)
        {
            return;
        }

        string path = _options.DatabasePath;
        if (!File.Exists(path))
        {
            if (!_reportedMissing)
            {
                _reportedMissing = true;
                LogDatabaseMissing(path);
            }

            return;
        }

        _reportedMissing = false;
        DateTime writeTime = File.GetLastWriteTimeUtc(path);
        if (!force && _current is not null && writeTime == _loadedWriteTimeUtc)
        {
            return;
        }

        try
        {
            Reader reader = _openReader(path);
            Metadata metadata = reader.Metadata;
            ReaderHolder? old = Interlocked.Exchange(ref _current, new ReaderHolder(reader));
            _loadedWriteTimeUtc = writeTime;

            // The broker's own reference to the replaced reader: it is disposed now if no lookup holds it, else by the last lookup that does.
            old?.Release();
            LogDatabaseLoaded(path, metadata.DatabaseType, metadata.BuildDate);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDatabaseException)
        {
            LogDatabaseLoadFailed(exception, path);
        }
    }

    private static IpLocationModel? ToModel(Dictionary<string, object> record)
    {
        IDictionary<string, object>? country = Map(record, "country") ?? Map(record, "registered_country");
        if (Text(country, "iso_code") is not { Length: 2 } code)
        {
            return null;
        }

        IDictionary<string, object>? location = Map(record, "location");
        return new IpLocationModel
        {
            CountryCode = code.ToUpperInvariant(),
            CountryName = EnglishName(country),
            ContinentCode = Text(Map(record, "continent"), "code"),
            Subdivision = EnglishName(First(record, "subdivisions")),
            City = EnglishName(Map(record, "city")),
            Coordinate = Number(location, "latitude") is { } latitude and >= -90 and <= 90
                && Number(location, "longitude") is { } longitude and >= -180 and <= 180
                ? new GeoCoordinate(latitude, longitude)
                : null,
        };
    }

    private static IDictionary<string, object>? Map(IDictionary<string, object>? parent, string key) =>
        parent is not null && parent.TryGetValue(key, out object? value) ? value as IDictionary<string, object> : null;

    private static IDictionary<string, object>? First(Dictionary<string, object> parent, string key) =>
        parent.TryGetValue(key, out object? value) && value is IList { Count: > 0 } items
            ? items[0] as IDictionary<string, object>
            : null;

    private static string? Text(IDictionary<string, object>? parent, string key) =>
        parent is not null && parent.TryGetValue(key, out object? value) ? value as string : null;

    private static string? EnglishName(IDictionary<string, object>? parent) => Text(Map(parent, "names"), "en");

    private static double? Number(IDictionary<string, object>? parent, string key) =>
        parent is not null && parent.TryGetValue(key, out object? value) && value is double number && double.IsFinite(number)
            ? number
            : null;

    [LoggerMessage(EventId = 7101, Level = LogLevel.Information, Message = "Loaded IP location database {Path} ({DatabaseType}, built {BuildDate})")]
    private partial void LogDatabaseLoaded(string path, string databaseType, DateTime buildDate);

    [LoggerMessage(EventId = 7102, Level = LogLevel.Warning, Message = "IP location database {Path} is missing; lookups resolve nothing until it appears")]
    private partial void LogDatabaseMissing(string path);

    [LoggerMessage(EventId = 7103, Level = LogLevel.Error, Message = "IP location database {Path} could not be loaded; the previous database stays active")]
    private partial void LogDatabaseLoadFailed(Exception exception, string path);

    [LoggerMessage(EventId = 7104, Level = LogLevel.Warning, Message = "IP location lookup failed on a corrupt database record")]
    private partial void LogLookupFailed(Exception exception);
}
