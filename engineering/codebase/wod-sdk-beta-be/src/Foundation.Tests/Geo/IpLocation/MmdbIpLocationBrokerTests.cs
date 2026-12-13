using System.Collections.Concurrent;
using System.Net;
using AwesomeAssertions;
using MaxMind.Db;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Geo.IpLocation;
using WoD.Sdk.Beta.Be.Geo.IpLocation.Brokers;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Geo.IpLocation;

/// <summary>The MMDB broker resolves public addresses from memory, ignores private ones and swaps in a replaced file off the lookup path.</summary>
public sealed class MmdbIpLocationBrokerTests : IDisposable
{
    private const int LoadedEvent = 7101;
    private const int LoadFailedEvent = 7103;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SkipPatience = TimeSpan.FromSeconds(10);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wod-ip-location", Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 9, 27, 12, 0, 0, TimeSpan.Zero));
    private readonly CapturingLoggerProvider _logs = new();

    public MmdbIpLocationBrokerTests() => Directory.CreateDirectory(_directory);

    private string DatabasePath => Path.Combine(_directory, "test.mmdb");

    [Fact]
    public void Locate_ResolvesACountryRecord()
    {
        MmdbTestDatabaseWriter.Write(DatabasePath, [("1.2.3.0/24", IpLocationTestData.Country("AU", "Australia", "OC"))]);
        using var broker = CreateBroker();

        var location = broker.Locate(IPAddress.Parse("1.2.3.4"));

        location.Should().NotBeNull();
        location!.CountryCode.Should().Be("AU");
        location.CountryName.Should().Be("Australia");
        location.ContinentCode.Should().Be("OC");
        location.City.Should().BeNull();
        location.Coordinate.Should().BeNull();
    }

    [Fact]
    public void Locate_ResolvesACityRecord()
    {
        MmdbTestDatabaseWriter.Write(DatabasePath, [("8.8.8.0/24", IpLocationTestData.City())]);
        using var broker = CreateBroker();

        var location = broker.Locate(IPAddress.Parse("8.8.8.8"));

        location!.CountryCode.Should().Be("US");
        location.Subdivision.Should().Be("California");
        location.City.Should().Be("Mountain View");
        location.Coordinate!.Latitude.Should().Be(37.386);
        location.Coordinate.Longitude.Should().Be(-122.0838);
    }

    [Theory]
    [InlineData("9.9.9.9")]
    [InlineData("10.0.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("127.0.0.1")]
    [InlineData("2001:4860:4860::8888")]
    public void Locate_ReturnsNull_ForUnknownPrivateAndUnsupportedAddresses(string address)
    {
        MmdbTestDatabaseWriter.Write(DatabasePath, [("1.2.3.0/24", IpLocationTestData.Country("AU", "Australia", "OC"))]);
        using var broker = CreateBroker();

        broker.Locate(IPAddress.Parse(address)).Should().BeNull();
    }

    [Fact]
    public void Locate_ResolvesAnIpv4MappedIpv6Address()
    {
        MmdbTestDatabaseWriter.Write(DatabasePath, [("1.2.3.0/24", IpLocationTestData.Country("AU", "Australia", "OC"))]);
        using var broker = CreateBroker();

        broker.Locate(IPAddress.Parse("::ffff:1.2.3.4"))!.CountryCode.Should().Be("AU");
    }

    [Fact]
    public void Locate_ReturnsNull_WhenTheDatabaseIsMissing()
    {
        using var broker = CreateBroker();

        broker.Locate(IPAddress.Parse("1.2.3.4")).Should().BeNull();
    }

    [Fact]
    public void LocateDoesNotReloadWhenTheCheckIntervalElapses()
    {
        Install("AU");
        using var broker = CreateBroker();
        Replace("NZ");

        _clock.Advance(TimeSpan.FromMinutes(5));

        Country(broker).Should().Be("AU", "a lookup never reads the file, however long ago the last check was");
    }

    [Fact]
    public void LocateAnswersFromMemoryWhenTheFileIsDeleted()
    {
        Install("AU");
        using var broker = CreateBroker();

        File.Delete(DatabasePath);
        _clock.Advance(TimeSpan.FromMinutes(5));

        Country(broker).Should().Be("AU");
        _clock.FireTimers();
        Country(broker).Should().Be("AU", "a missing file keeps the last good database");
    }

    [Fact]
    public void LocateAnswersFromMemoryWhileTheFileIsReplacedByGarbage()
    {
        Install("AU");
        using var broker = CreateBroker();

        File.WriteAllBytes(DatabasePath, [1, 2, 3, 4, 5]);

        Country(broker).Should().Be("AU");
    }

    [Fact]
    public void TheBackgroundCheckSwapsInAFileReplacedFromOutside()
    {
        Install("AU");
        using var broker = CreateBroker();
        Replace("NZ");
        Country(broker).Should().Be("AU", "nothing has checked yet");

        _clock.FireTimers();

        Country(broker).Should().Be("NZ");
    }

    [Fact]
    public void TheBackgroundCheckLoadsAFileThatAppearsAfterStartup()
    {
        using var broker = CreateBroker();
        Country(broker).Should().BeNull();

        Install("AU");
        _clock.FireTimers();

        Country(broker).Should().Be("AU");
    }

    [Fact]
    public void TheBackgroundCheckLeavesAnUnchangedFileAlone()
    {
        Install("AU");
        using var broker = CreateBroker();

        _clock.FireTimers();
        _clock.FireTimers();

        _logs.Count(LoadedEvent).Should().Be(1, "the file was read once, at startup");
        Country(broker).Should().Be("AU");
    }

    [Fact]
    public void TheBackgroundCheckKeepsTheLastGoodDatabaseWhenTheReplacementIsCorrupt()
    {
        Install("AU");
        using var broker = CreateBroker();

        File.WriteAllBytes(DatabasePath, [1, 2, 3, 4, 5]);
        File.SetLastWriteTimeUtc(DatabasePath, DateTime.UtcNow.AddMinutes(5));
        _clock.FireTimers();

        Country(broker).Should().Be("AU");
        _logs.Has(LogLevel.Error, LoadFailedEvent).Should().BeTrue();
    }

    [Fact]
    public void ReloadSwapsToTheNewFileEvenWhenItsWriteTimeIsUnchanged()
    {
        Install("AU");
        DateTime written = File.GetLastWriteTimeUtc(DatabasePath);
        using var broker = CreateBroker();

        MmdbTestDatabaseWriter.Write(DatabasePath, [("1.2.3.0/24", IpLocationTestData.Country("NZ", "New Zealand", "OC"))]);
        File.SetLastWriteTimeUtc(DatabasePath, written);
        _clock.FireTimers();
        Country(broker).Should().Be("AU", "the background check compares write times");

        broker.Reload();

        Country(broker).Should().Be("NZ", "a signalled reload does not trust the write time");
    }

    [Fact]
    public void ReloadKeepsTheLastGoodDatabaseWhenTheFileIsMissingOrCorrupt()
    {
        Install("AU");
        using var broker = CreateBroker();

        File.WriteAllBytes(DatabasePath, [1, 2, 3, 4, 5]);
        broker.Reload();
        Country(broker).Should().Be("AU");

        File.Delete(DatabasePath);
        broker.Reload();
        Country(broker).Should().Be("AU");
    }

    [Fact]
    public async Task LookupsStayCorrectWhileTheReaderIsSwappedRepeatedly()
    {
        // Driven by counts, not by wall time: each swap waits until the readers have done more lookups, and the run ends only when both
        // the swaps and the lookups have happened, so a starved thread only makes it slower.
        const int Swaps = 40;
        const int LookupsPerSwap = 25;
        const int MinimumLookups = 4_000;
        Install("AU");
        using var broker = CreateBroker();
        using var stop = new CancellationTokenSource();
        var wrong = new ConcurrentBag<string>();
        var retired = new List<ReaderHolder>();
        var lookups = 0;
        DateTime deadline = DateTime.UtcNow + Patience;

        Task[] readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                string? code = Country(broker);
                if (code is not ("AU" or "NZ"))
                {
                    wrong.Add(code ?? "null");
                }

                Interlocked.Increment(ref lookups);
            }
        })).ToArray();

        for (int round = 0; round < Swaps; round++)
        {
            int target = Volatile.Read(ref lookups) + LookupsPerSwap;
            await WaitUntil(() => Volatile.Read(ref lookups) >= target, deadline);
            retired.Add(broker.CurrentHolder!);
            string replacement = Path.Combine(_directory, "next.mmdb");
            MmdbTestDatabaseWriter.Write(replacement, [("1.2.3.0/24", IpLocationTestData.Country(round % 2 == 0 ? "NZ" : "AU", "Country", "OC"))]);
            File.Move(replacement, DatabasePath, overwrite: true);
            broker.Reload();
        }

        await WaitUntil(() => Volatile.Read(ref lookups) >= MinimumLookups, deadline);
        stop.Cancel();
        await Task.WhenAll(readers).WaitAsync(Patience);

        wrong.Should().BeEmpty("every lookup runs against a whole reader, the old one or the new one");
        retired.Should().HaveCount(Swaps).And.OnlyContain(holder => holder.DisposeCount == 1, "every replaced reader is disposed exactly once, after its last lookup");
        broker.CurrentHolder!.DisposeCount.Should().Be(0);
    }

    [Fact]
    public void ASwappedOutReaderIsDisposedOnceNoLookupHoldsIt()
    {
        Install("AU");
        using var broker = CreateBroker();
        Country(broker).Should().Be("AU");
        ReaderHolder old = broker.CurrentHolder!;

        Replace("NZ");
        broker.Reload();

        Country(broker).Should().Be("NZ");
        old.DisposeCount.Should().Be(1, "the lookup before the swap released its lease, so the swap dropped the last reference");
        broker.CurrentHolder.Should().NotBeSameAs(old);
        broker.CurrentHolder!.DisposeCount.Should().Be(0, "the reader in service is never disposed");
        old.TryAcquire().Should().BeFalse("a disposed reader cannot be leased again");
    }

    [Fact]
    public void ASwappedOutReaderStaysOpenUntilTheLastLookupHoldingItIsDone()
    {
        Install("AU");
        using var broker = CreateBroker();
        ReaderHolder old = broker.CurrentHolder!;
        old.TryAcquire().Should().BeTrue("a lookup is in flight on the old reader");

        Replace("NZ");
        broker.Reload();

        old.DisposeCount.Should().Be(0, "a reader is not disposed under a lookup");
        old.Reader.Find<Dictionary<string, object>>(IPAddress.Parse("1.2.3.4")).Should().NotBeNull("the in-flight lookup still reads the old database");
        Country(broker).Should().Be("NZ", "new lookups already use the new reader");

        old.Release();

        old.DisposeCount.Should().Be(1, "the last lookup disposes the reader it was holding");
    }

    [Fact]
    public void DisposingTheBrokerDisposesTheCurrentReader()
    {
        Install("AU");
        var broker = CreateBroker();
        ReaderHolder current = broker.CurrentHolder!;

        broker.Dispose();
        broker.Dispose();

        current.DisposeCount.Should().Be(1, "the reader is disposed once, however often the broker is disposed");
        broker.CurrentHolder.Should().BeNull();
    }

    [Fact]
    public void DisposingTheBrokerWaitsForALookupThatStillHoldsTheReader()
    {
        Install("AU");
        var broker = CreateBroker();
        ReaderHolder current = broker.CurrentHolder!;
        current.TryAcquire().Should().BeTrue();

        broker.Dispose();

        current.DisposeCount.Should().Be(0);
        current.Release();
        current.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task ATickDuringARunningReloadIsSkippedAndNeitherBlocksNorQueues()
    {
        Install("AU");
        using var gate = new ReaderGate();
        using var broker = CreateBroker(openReader: gate.Open);
        Replace("NZ");
        gate.BlockNextOpen();
        Task reload = Task.Run(broker.Reload);
        try
        {
            gate.WaitUntilEntered(Patience).Should().BeTrue("the reload is running and holds the broker's gate");
            Replace("FR", minutesAhead: 10);

            await Task.Run(_clock.FireTimers).WaitAsync(SkipPatience);
            (await Task.Run(() => Country(broker)).WaitAsync(SkipPatience)).Should().Be("AU", "a lookup takes no lock, so it answers while a reload runs");
        }
        finally
        {
            gate.Release();
        }

        await reload.WaitAsync(Patience);
        Country(broker).Should().Be("NZ", "the reload published the file it had read; the skipped tick did not load the newer one behind it");
        gate.Calls.Should().Be(2, "one read at startup and one for the reload; the skipped tick read nothing");

        _clock.FireTimers();

        Country(broker).Should().Be("FR", "the next tick looks again");
        gate.Calls.Should().Be(3);
    }

    [Fact]
    public async Task ASecondReloadWaitsForTheFirstSoAnOlderFileIsNeverPublishedAfterANewerOne()
    {
        Install("AU");
        using var gate = new ReaderGate();
        using var broker = CreateBroker(openReader: gate.Open);
        Replace("NZ");
        gate.BlockNextOpen();
        Task first = Task.Run(broker.Reload);
        Task second = Task.CompletedTask;
        try
        {
            gate.WaitUntilEntered(Patience).Should().BeTrue("the first reload has read the older file and is about to publish it");
            Replace("FR", minutesAhead: 10);
            second = Task.Run(broker.Reload);
            try
            {
                await second.WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (TimeoutException)
            {
                // Expected: with the gate held the second reload waits. An unlocked reload would already be done.
            }
        }
        finally
        {
            gate.Release();
        }

        await Task.WhenAll(first, second).WaitAsync(Patience);

        Country(broker).Should().Be("FR", "the older read is published first and the newer one replaces it, never the other way round");
        gate.MaxActive.Should().Be(1, "two reloads never read the file at the same time");
        gate.Calls.Should().Be(3);
    }

    [Fact]
    public async Task ManyConcurrentReloadsNeverOverlapAndEachReadsTheFileOnce()
    {
        Install("AU");
        using var gate = new ReaderGate(readDelay: TimeSpan.FromMilliseconds(2));
        using var broker = CreateBroker(openReader: gate.Open);

        await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(broker.Reload))).WaitAsync(Patience);

        gate.MaxActive.Should().Be(1);
        gate.Calls.Should().Be(25, "one read at startup and one per reload");
        Country(broker).Should().Be("AU");
    }

    [Fact]
    public void TheBackgroundCheckRunsOnceEveryReloadCheckIntervalOfTheClock()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 9, 27, 12, 0, 0, TimeSpan.Zero));
        Install("AU");
        using var broker = CreateBroker(clock);
        Replace("NZ");

        clock.Advance(TimeSpan.FromSeconds(59));
        Country(broker).Should().Be("AU", "the interval has not elapsed, so nothing has checked the file");

        clock.Advance(TimeSpan.FromSeconds(1));
        Country(broker).Should().Be("NZ", "the check runs when the interval elapses");

        Replace("AU", minutesAhead: 10);
        clock.Advance(TimeSpan.FromSeconds(59));
        Country(broker).Should().Be("NZ", "the check repeats every interval, not only once after the first");

        clock.Advance(TimeSpan.FromSeconds(1));
        Country(broker).Should().Be("AU");
    }

    [Fact]
    public void ADisposedBrokerAnswersNothingAndStopsReloading()
    {
        Install("AU");
        var broker = CreateBroker();
        broker.Dispose();

        Country(broker).Should().BeNull();
        broker.Reload();
        Country(broker).Should().BeNull();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leaked temp directory must not fail a test.
        }
    }

    private MmdbIpLocationBroker CreateBroker(TimeProvider? clock = null, Func<string, Reader>? openReader = null) => new(
        new MmdbIpLocationOptions { DatabasePath = DatabasePath, ReloadCheckInterval = TimeSpan.FromMinutes(1) },
        clock ?? _clock,
        _logs.For<MmdbIpLocationBroker>(),
        openReader ?? MmdbIpLocationBroker.OpenMemoryReader);

    private static async Task WaitUntil(Func<bool> condition, DateTime deadline)
    {
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The expected count was never reached.");
            }

            await Task.Delay(1);
        }
    }

    private static string? Country(MmdbIpLocationBroker broker) => broker.Locate(IPAddress.Parse("1.2.3.4"))?.CountryCode;

    private void Install(string code) =>
        MmdbTestDatabaseWriter.Write(DatabasePath, [("1.2.3.0/24", IpLocationTestData.Country(code, code, "OC"))]);

    private void Replace(string code, int minutesAhead = 5)
    {
        Install(code);
        File.SetLastWriteTimeUtc(DatabasePath, DateTime.UtcNow.AddMinutes(minutesAhead));
    }

    /// <summary>Opens readers like the broker does, and can hold one open after it was read so a test controls what runs at the same time.</summary>
    private sealed class ReaderGate(TimeSpan readDelay = default) : IDisposable
    {
        private readonly ManualResetEventSlim _entered = new(initialState: false);
        private readonly ManualResetEventSlim _release = new(initialState: true);
        private int _blockNext;
        private int _calls;
        private int _active;
        private int _maxActive;

        public int Calls => Volatile.Read(ref _calls);

        public int MaxActive => Volatile.Read(ref _maxActive);

        public void BlockNextOpen()
        {
            _entered.Reset();
            _release.Reset();
            Volatile.Write(ref _blockNext, 1);
        }

        public bool WaitUntilEntered(TimeSpan timeout) => _entered.Wait(timeout);

        public void Release() => _release.Set();

        public void Dispose()
        {
            _entered.Dispose();
            _release.Dispose();
        }

        public Reader Open(string path)
        {
            Interlocked.Increment(ref _calls);
            int active = Interlocked.Increment(ref _active);
            int seen;
            while (active > (seen = Volatile.Read(ref _maxActive)) && Interlocked.CompareExchange(ref _maxActive, active, seen) != seen)
            {
            }

            try
            {
                Reader reader = MmdbIpLocationBroker.OpenMemoryReader(path);
                if (readDelay > TimeSpan.Zero)
                {
                    Thread.Sleep(readDelay);
                }

                if (Interlocked.Exchange(ref _blockNext, 0) == 1)
                {
                    _entered.Set();
                    _release.Wait();
                }

                return reader;
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }
}
