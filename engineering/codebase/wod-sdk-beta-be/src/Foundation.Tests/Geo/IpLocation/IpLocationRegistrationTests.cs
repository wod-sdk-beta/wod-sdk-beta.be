using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Geo.IpLocation;
using WoD.Sdk.Beta.Be.Geo.IpLocation.BackgroundServices;
using WoD.Sdk.Beta.Be.Geo.IpLocation.Brokers;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Geo.IpLocation;

/// <summary>The DB-IP Lite registration points the broker at the file its refresh maintains.</summary>
public sealed class IpLocationRegistrationTests
{
    [Fact]
    public void AddDbIpLiteIpLocation_PointsTheBrokerAtTheDownloadedFile()
    {
        string directory = Path.Combine(Path.GetTempPath(), "wod-dbip-registration");
        var services = new ServiceCollection().AddLogging();
        services.AddDbIpLiteIpLocation(options => options.DatabaseDirectory = directory);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<MmdbIpLocationOptions>().DatabasePath
            .Should().Be(Path.Combine(directory, "dbip-country-lite.mmdb"));
        provider.GetRequiredService<IIpLocationBroker>().Should().BeOfType<MmdbIpLocationBroker>();
        provider.GetServices<IHostedService>().Select(service => service.GetType()).Should()
            .Equal(typeof(MmdbIpLocationWarmupService), typeof(DbIpLiteDownloadBackgroundService));
    }

    [Fact]
    public void AddMmdbIpLocationResolvesOneBrokerForTheLookupAndTheReload()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMmdbIpLocation(options => options.DatabasePath = Path.Combine(Path.GetTempPath(), "wod-mmdb-registration", "none.mmdb"));
        using var provider = services.BuildServiceProvider();

        IIpLocationBroker lookup = provider.GetRequiredService<IIpLocationBroker>();

        provider.GetRequiredService<IIpLocationReloader>().Should().BeSameAs(lookup);
        provider.GetRequiredService<MmdbIpLocationBroker>().Should().BeSameAs(lookup);
    }

    [Fact]
    public void TheDbIpLiteRefreshServiceBuildsTheBrokerSoTheFileIsReadAtStartup()
    {
        string directory = Path.Combine(Path.GetTempPath(), "wod-dbip-startup", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            MmdbTestDatabaseWriter.Write(Path.Combine(directory, "dbip-country-lite.mmdb"), [("1.2.3.0/24", IpLocationTestData.Country("AU", "Australia", "OC"))]);
            var logs = new CapturingLoggerProvider();
            var services = new ServiceCollection().AddLogging(builder => builder.AddProvider(logs));
            services.AddDbIpLiteIpLocation(options => options.DatabaseDirectory = directory);
            using var provider = services.BuildServiceProvider();

            _ = provider.GetServices<IHostedService>().ToList();

            logs.Count(7101).Should().Be(1, "the broker is built, and reads its file, when the host builds its hosted services, not on the first request");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TheFirstLoadHappensAtHostStartNotOnTheFirstLookup()
    {
        string directory = Path.Combine(Path.GetTempPath(), "wod-mmdb-hoststart", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "host.mmdb");
            MmdbTestDatabaseWriter.Write(path, [("1.2.3.0/24", IpLocationTestData.Country("AU", "Australia", "OC"))]);
            var logs = new CapturingLoggerProvider();
            HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(settings: null);
            builder.Logging.AddProvider(logs);
            builder.Services.AddMmdbIpLocation(options => options.DatabasePath = path);
            using IHost host = builder.Build();

            await host.StartAsync();

            logs.Count(7101).Should().Be(1, "the file is read when the host starts, before any lookup or any resolve of the broker");
            host.Services.GetRequiredService<IIpLocationBroker>().Locate(System.Net.IPAddress.Parse("1.2.3.4"))!.CountryCode.Should().Be("AU");
            logs.Count(7101).Should().Be(1, "the first lookup reads nothing");
            await host.StopAsync();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TheHostStartsAndWarnsOnceWhenTheDatabaseFileIsMissing()
    {
        var logs = new CapturingLoggerProvider();
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Logging.AddProvider(logs);
        builder.Services.AddMmdbIpLocation(options => options.DatabasePath = Path.Combine(Path.GetTempPath(), "wod-mmdb-hoststart-none", "none.mmdb"));
        using IHost host = builder.Build();

        await host.StartAsync();

        logs.Count(7102).Should().Be(1, "a missing file at start is one warning, as before");
        logs.HasLevelAtLeast(LogLevel.Error).Should().BeFalse();
        host.Services.GetRequiredService<IIpLocationBroker>().Locate(System.Net.IPAddress.Parse("1.2.3.4")).Should().BeNull();
        await host.StopAsync();
    }

    [Fact]
    public void AddDbIpLiteIpLocation_RejectsAMissingDirectory()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDbIpLiteIpLocation(_ => { });
        using var provider = services.BuildServiceProvider();

        var resolve = () => provider.GetRequiredService<DbIpLiteOptions>();

        resolve.Should().Throw<OptionsValidationException>();
    }
}
