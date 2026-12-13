using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Geo.IpLocation;
using WoD.Sdk.Beta.Be.Geo.IpLocation.BackgroundServices;
using WoD.Sdk.Beta.Be.Geo.IpLocation.Services;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Geo.IpLocation;

/// <summary>A DB-IP download that hangs or times out is logged and retried; it never faults the hosted service or stops the host.</summary>
public sealed class DbIpLiteTimeoutTests : IDisposable
{
    private const int TimedOutEvent = 7111;
    private const int CancelledEvent = 7112;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wod-dbip-timeout", Guid.NewGuid().ToString("N"));
    private readonly CapturingLoggerProvider _logs = new();

    [Fact]
    public async Task HostedRefreshKeepsTheHostUpWhenTheDownloadHangsPastTheTimeout()
    {
        var handler = new HangingHandler();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 9, 27, 12, 0, 0, TimeSpan.Zero));
        using IHost host = BuildHost(handler, clock, TimeSpan.FromMilliseconds(250));
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var worker = host.Services.GetServices<IHostedService>().OfType<DbIpLiteDownloadBackgroundService>().Single();

        await host.StartAsync();
        await WaitFor(() => _logs.Count(TimedOutEvent) == 1);

        lifetime.ApplicationStopping.IsCancellationRequested.Should().BeFalse("a DB-IP timeout must not stop the host");
        worker.ExecuteTask!.IsCompleted.Should().BeFalse("the refresh loop keeps waiting for the next interval");
        _logs.HasLevelAtLeast(LogLevel.Error).Should().BeFalse();

        clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));
        await WaitFor(() => _logs.Count(TimedOutEvent) == 2);

        handler.Requests.Should().Be(2, "the next interval retries");
        worker.ExecuteTask.IsCompleted.Should().BeFalse();
        lifetime.ApplicationStopping.IsCancellationRequested.Should().BeFalse();

        await host.StopAsync();
        worker.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue("shutdown ends the loop cleanly");
    }

    [Fact]
    public async Task HostedRefreshKeepsRunningWhenARefreshCancelsItselfWithoutAHostStop()
    {
        var worker = new DbIpLiteDownloadBackgroundService(
            new DbIpLiteDownloadService(
                new SingleClientFactory(new HangingHandler()),
                Options(),
                new CancellingClock(),
                NullLogger<DbIpLiteDownloadService>.Instance),
            Options(),
            new FakeTimeProvider(),
            _logs.For<DbIpLiteDownloadBackgroundService>());

        await worker.StartAsync(CancellationToken.None);
        await WaitFor(() => _logs.Count(CancelledEvent) == 1);

        worker.ExecuteTask!.IsCompleted.Should().BeFalse("a cancellation the host did not ask for is not a shutdown");
        await worker.StopAsync(CancellationToken.None);
        worker.Dispose();
    }

    [Fact]
    public async Task ShutdownDuringARefreshStopsTheServiceCleanlyWithoutFaulting()
    {
        var handler = new HangingHandler();
        using IHost host = BuildHost(handler, new FakeTimeProvider(new DateTimeOffset(2026, 9, 27, 12, 0, 0, TimeSpan.Zero)), TimeSpan.FromMinutes(10));
        var worker = host.Services.GetServices<IHostedService>().OfType<DbIpLiteDownloadBackgroundService>().Single();

        await host.StartAsync();
        await WaitFor(() => handler.Requests == 1);

        await host.StopAsync().WaitAsync(Patience);

        worker.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue("a host stop during a refresh ends the loop without a fault or a cancellation");
        _logs.Count(CancelledEvent).Should().Be(0, "a host stop is not an unrequested cancellation");
        _logs.HasLevelAtLeast(LogLevel.Error).Should().BeFalse();
    }

    [Fact]
    public async Task RefreshReturnsFalseAndKeepsTheInstalledFileWhenTheServerNeverAnswers()
    {
        string installed = InstallDatabase();
        byte[] before = await File.ReadAllBytesAsync(installed);
        var service = CreateService(new HangingHandler(), TimeSpan.FromMilliseconds(250), clientTimeout: TimeSpan.FromMilliseconds(250));

        bool replaced = await service.RefreshAsync(CancellationToken.None).WaitAsync(Patience);

        replaced.Should().BeFalse();
        (await File.ReadAllBytesAsync(installed)).Should().Equal(before);
        Directory.GetFiles(_directory, "*.download").Should().BeEmpty();
        _logs.Count(TimedOutEvent).Should().Be(1);
    }

    [Fact]
    public async Task RefreshReturnsFalseWhenTheResponseBodyStalls()
    {
        InstallDatabase();
        var service = CreateService(new StallingBodyHandler(), TimeSpan.FromMilliseconds(250), clientTimeout: Timeout.InfiniteTimeSpan);

        bool replaced = await service.RefreshAsync(CancellationToken.None).WaitAsync(Patience);

        replaced.Should().BeFalse("DownloadTimeout bounds the body copy too, not only the response headers");
        _logs.Count(TimedOutEvent).Should().Be(1);
    }

    [Fact]
    public async Task RefreshStillCancelsWhenTheCallerAsksToStop()
    {
        var service = CreateService(new HangingHandler(), TimeSpan.FromMinutes(10), clientTimeout: Timeout.InfiniteTimeSpan);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        Func<Task> refresh = () => service.RefreshAsync(stop.Token).WaitAsync(Patience);

        await refresh.Should().ThrowAsync<OperationCanceledException>("the host asked to stop, so this is not a timeout");
        _logs.Count(TimedOutEvent).Should().Be(0);
    }

    [Fact]
    public void RegistrationAppliesTheDownloadTimeoutToTheNamedClient()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDbIpLiteIpLocation(options =>
        {
            options.DatabaseDirectory = _directory;
            options.DownloadTimeout = TimeSpan.FromSeconds(42);
        });
        using var provider = services.BuildServiceProvider();

        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(IpLocationConstants.DbIpLiteHttpClientName);

        client.Timeout.Should().Be(TimeSpan.FromSeconds(42));
    }

    [Fact]
    public void DownloadTimeoutDefaultsToTenMinutes()
    {
        new DbIpLiteOptions().DownloadTimeout.Should().Be(TimeSpan.FromMinutes(10));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void RegistrationRejectsADownloadTimeoutThatIsNotPositive(int seconds)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDbIpLiteIpLocation(options =>
        {
            options.DatabaseDirectory = _directory;
            options.DownloadTimeout = TimeSpan.FromSeconds(seconds);
        });
        using var provider = services.BuildServiceProvider();

        var resolve = () => provider.GetRequiredService<DbIpLiteOptions>();

        resolve.Should().Throw<OptionsValidationException>().WithMessage("*DownloadTimeout*");
    }

    [Theory]
    [InlineData(2147483648.0)]
    [InlineData(2592000000.0)]
    public void RegistrationRejectsADownloadTimeoutAboveTheHttpClientMaximum(double milliseconds)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDbIpLiteIpLocation(options =>
        {
            options.DatabaseDirectory = _directory;
            options.DownloadTimeout = TimeSpan.FromMilliseconds(milliseconds);
        });
        using var provider = services.BuildServiceProvider();

        var resolve = () => provider.GetRequiredService<DbIpLiteOptions>();

        resolve.Should().Throw<OptionsValidationException>().WithMessage("*DownloadTimeout*");
    }

    [Fact]
    public void RegistrationAcceptsTheLargestDownloadTimeoutAnHttpClientAllows()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDbIpLiteIpLocation(options =>
        {
            options.DatabaseDirectory = _directory;
            options.DownloadTimeout = TimeSpan.FromMilliseconds(int.MaxValue);
        });
        using var provider = services.BuildServiceProvider();

        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(IpLocationConstants.DbIpLiteHttpClientName);

        client.Timeout.Should().Be(TimeSpan.FromMilliseconds(int.MaxValue));
    }

    [Fact]
    public void RegistrationRejectsAnInfiniteDownloadTimeout()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDbIpLiteIpLocation(options =>
        {
            options.DatabaseDirectory = _directory;
            options.DownloadTimeout = Timeout.InfiniteTimeSpan;
        });
        using var provider = services.BuildServiceProvider();

        var resolve = () => provider.GetRequiredService<DbIpLiteOptions>();

        resolve.Should().Throw<OptionsValidationException>().WithMessage("*DownloadTimeout*");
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
        catch (UnauthorizedAccessException)
        {
            // A leaked temp directory must not fail a test.
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The expected log entry never appeared.");
            }

            await Task.Delay(20);
        }
    }

    private IHost BuildHost(HttpMessageHandler handler, TimeProvider clock, TimeSpan downloadTimeout)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Logging.AddProvider(_logs);
        builder.Services.AddSingleton(clock);
        builder.Services.AddDbIpLiteIpLocation(options =>
        {
            options.DatabaseDirectory = _directory;
            options.DownloadUrlFormat = "https://releases.test/dbip-{0}-lite-{1:yyyy-MM}.mmdb.gz";
            options.DownloadTimeout = downloadTimeout;
        });
        builder.Services.AddHttpClient(IpLocationConstants.DbIpLiteHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return builder.Build();
    }

    private DbIpLiteOptions Options(TimeSpan? downloadTimeout = null) => new()
    {
        DatabaseDirectory = _directory,
        DownloadUrlFormat = "https://releases.test/dbip-{0}-lite-{1:yyyy-MM}.mmdb.gz",
        DownloadTimeout = downloadTimeout ?? TimeSpan.FromMilliseconds(250),
    };

    private DbIpLiteDownloadService CreateService(HttpMessageHandler handler, TimeSpan downloadTimeout, TimeSpan clientTimeout) => new(
        new SingleClientFactory(handler, clientTimeout),
        Options(downloadTimeout),
        new FakeTimeProvider(new DateTimeOffset(2026, 9, 27, 12, 0, 0, TimeSpan.Zero)),
        _logs.For<DbIpLiteDownloadService>());

    private string InstallDatabase()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "dbip-country-lite.mmdb");
        MmdbTestDatabaseWriter.Write(path, [("1.2.3.0/24", IpLocationTestData.Country("AU", "Australia", "OC"))]);
        return path;
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("A hanging handler never answers.");
        }
    }

    private sealed class StallingBodyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) });
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Throws a cancellation no host stop asked for, as a refresh step might.</summary>
    private sealed class CancellingClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new OperationCanceledException("Cancelled by something other than the host.");
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler, TimeSpan? timeout = null) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            var client = new HttpClient(handler, disposeHandler: false);
            if (timeout is { } value)
            {
                client.Timeout = value;
            }

            return client;
        }
    }
}
