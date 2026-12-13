using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PdfSharp.Fonts;
using SkiaSharp;
using WoD.Sdk.Beta.Be.Media.Images;
using WoD.Sdk.Beta.Be.Media.Pdf;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Media;

/// <summary>Font lookups that refresh: a file mounted late is found, a change clears the cache, a miss is never kept.</summary>
public sealed class FontRepositoryTests : IDisposable
{
    private static readonly byte[] FileBytes = "FILE-FONT-BYTES-0123456789"u8.ToArray();
    private static readonly byte[] OtherFileBytes = "OTHER-FONT-BYTES-9876543210"u8.ToArray();
    private static readonly byte[] StandInBytes = "PLATFORM-STAND-IN-BYTES"u8.ToArray();

    private readonly string directory = Directory.CreateTempSubdirectory("wod-fonts-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void APdfFontFileMountedAfterAMissIsFoundOnTheNextLookup()
    {
        var path = Path.Combine(directory, "brand.ttf");
        var options = new PdfOptions();
        options.Fonts["Brand"] = path;
        var platformCalls = 0;
        using var repository = new PdfFontRepository(new TestOptionsMonitor<PdfOptions>(options), (_, _, _) =>
        {
            platformCalls++;
            return null;
        });

        repository.ResolveTypeface("Brand", false, false).Should().BeNull();
        File.WriteAllBytes(path, FileBytes);
        var found = repository.ResolveTypeface("Brand", false, false);

        found.Should().NotBeNull();
        repository.GetFont(found!.FaceName).Should().Equal(FileBytes);
        platformCalls.Should().Be(1);
    }

    [Fact]
    public void APlatformStandInForAMissingConfiguredFileIsReplacedWhenTheFileAppears()
    {
        var path = Path.Combine(directory, "brand.ttf");
        var options = new PdfOptions();
        options.Fonts["Brand"] = path;
        var platformCalls = 0;
        using var repository = new PdfFontRepository(new TestOptionsMonitor<PdfOptions>(options), (_, _, _) =>
        {
            platformCalls++;
            return new PdfFontRepository.Face { Bytes = StandInBytes, SimulateItalic = false };
        });

        var standIn = repository.ResolveTypeface("Brand", false, false);
        repository.GetFont(standIn!.FaceName).Should().Equal(StandInBytes);

        File.WriteAllBytes(path, FileBytes);
        var found = repository.ResolveTypeface("Brand", false, false);

        repository.GetFont(found!.FaceName).Should().Equal(FileBytes);
        platformCalls.Should().Be(1);
    }

    [Fact]
    public void AFamilyThePlatformDoesNotHaveYetIsAskedAgain()
    {
        var calls = 0;
        using var repository = new PdfFontRepository(new TestOptionsMonitor<PdfOptions>(new PdfOptions()), (_, _, _) =>
        {
            calls++;
            return calls == 1 ? null : new PdfFontRepository.Face { Bytes = StandInBytes, SimulateItalic = false };
        });

        repository.ResolveTypeface("Mounted Later", false, false).Should().BeNull();
        var found = repository.ResolveTypeface("Mounted Later", false, false);
        repository.ResolveTypeface("Mounted Later", false, false).Should().NotBeNull();

        repository.GetFont(found!.FaceName).Should().Equal(StandInBytes);
        calls.Should().Be(2);
    }

    [Fact]
    public void AFoundFaceIsServedFromTheCacheWithoutReadingAgain()
    {
        var path = Path.Combine(directory, "brand.ttf");
        File.WriteAllBytes(path, FileBytes);
        var options = new PdfOptions();
        options.Fonts["Brand"] = path;
        using var repository = new PdfFontRepository(new TestOptionsMonitor<PdfOptions>(options), (_, _, _) => throw new InvalidOperationException("The platform must not be asked."));

        var first = repository.ResolveTypeface("Brand", false, false);
        File.Delete(path);
        var second = repository.ResolveTypeface("Brand", false, false);

        second!.FaceName.Should().Be(first!.FaceName);
        repository.GetFont(second.FaceName).Should().Equal(FileBytes);
    }

    [Fact]
    public void AnOptionsChangeClearsTheFaceCache()
    {
        var pathA = Path.Combine(directory, "a.ttf");
        var pathB = Path.Combine(directory, "b.ttf");
        File.WriteAllBytes(pathA, FileBytes);
        File.WriteAllBytes(pathB, OtherFileBytes);
        var options = new PdfOptions();
        options.Fonts["Brand"] = pathA;
        var monitor = new TestOptionsMonitor<PdfOptions>(options);
        using var repository = new PdfFontRepository(monitor);

        var before = repository.ResolveTypeface("Brand", false, false);
        options.Fonts["Brand"] = pathB;
        var stillCached = repository.ResolveTypeface("Brand", false, false);
        var cachedBytes = repository.GetFont(stillCached!.FaceName);
        monitor.Set(options);
        var after = repository.ResolveTypeface("Brand", false, false);

        before.Should().NotBeNull();
        cachedBytes.Should().Equal(FileBytes);
        repository.GetFont(after!.FaceName).Should().Equal(OtherFileBytes);
    }

    [Fact]
    public void AFaceStillReadsWhenTheCacheIsClearedBetweenTheLookupAndTheRead()
    {
        var path = Path.Combine(directory, "brand.ttf");
        File.WriteAllBytes(path, FileBytes);
        var options = new PdfOptions();
        options.Fonts["Brand"] = path;
        var monitor = new TestOptionsMonitor<PdfOptions>(options);
        using var repository = new PdfFontRepository(monitor);

        var info = repository.ResolveTypeface("Brand", true, true);
        monitor.Set(options);

        repository.GetFont(info!.FaceName).Should().Equal(FileBytes);
    }

    [Fact]
    public void DisposingTheRepositoryStopsItListeningToOptionChanges()
    {
        var monitor = new TestOptionsMonitor<PdfOptions>(new PdfOptions());
        var repository = new PdfFontRepository(monitor);
        monitor.ListenerCount.Should().Be(1);

        repository.Dispose();

        monitor.ListenerCount.Should().Be(0);
    }

    [Fact]
    public void OnlyTheFirstRepositoryBecomesThePdfsharpResolverForTheProcess()
    {
        var first = new TestOptionsMonitor<PdfOptions>(new PdfOptions());
        PdfFontRepository.EnsureInstalled(first);
        var installed = GlobalFontSettings.FallbackFontResolver;

        using var second = new PdfFontRepository(new TestOptionsMonitor<PdfOptions>(new PdfOptions()));
        PdfFontRepository.EnsureInstalled(new TestOptionsMonitor<PdfOptions>(new PdfOptions()));

        installed.Should().BeOfType<PdfFontRepository>();
        second.Install().Should().BeFalse();
        GlobalFontSettings.FallbackFontResolver.Should().BeSameAs(installed);
    }

    [Fact]
    public void AddPdfProcessingBuildsOneFontRepositorySingletonWithThePdfService()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging();
        services.AddPdfProcessing();

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(PdfFontRepository) && descriptor.Lifetime == ServiceLifetime.Singleton);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IPdfService>().Should().BeSameAs(provider.GetRequiredService<IPdfService>());

        provider.GetRequiredService<PdfFontRepository>().Should().BeSameAs(provider.GetRequiredService<PdfFontRepository>());
        GlobalFontSettings.FallbackFontResolver.Should().BeOfType<PdfFontRepository>();
    }

    [Fact]
    public void BuildingThePdfServiceResolvesTheFontRepositoryBeforeTheFirstRender()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging();
        services.AddPdfProcessing();
        var created = 0;
        services.Replace(ServiceDescriptor.Singleton(_ =>
        {
            created++;
            return new PdfFontRepository(new TestOptionsMonitor<PdfOptions>(new PdfOptions()), (_, _, _) => null);
        }));
        using var provider = services.BuildServiceProvider();

        _ = provider.GetRequiredService<IPdfService>();

        created.Should().Be(1);
    }

    [Fact]
    public void ASkiaFontFileMountedAfterAMissIsOpenedOnTheNextLookup()
    {
        var path = Path.Combine(directory, "brand.ttf");
        var options = new ImageOptions();
        options.Fonts["Brand"] = path;
        var opened = new List<string>();
        var repository = new SkiaFontRepository(new TestOptionsMonitor<ImageOptions>(options), file =>
        {
            opened.Add(file);
            return SKTypeface.Default;
        });

        repository.Find("Brand", false, false, string.Empty);
        opened.Should().BeEmpty();

        File.WriteAllBytes(path, FileBytes);
        repository.Find("Brand", false, false, string.Empty);
        repository.Find("Brand", false, false, string.Empty);

        opened.Should().Equal(path);
    }

    [Fact]
    public void ASkiaFontFileThatCannotBeOpenedIsTriedAgainOnTheNextLookup()
    {
        var path = Path.Combine(directory, "brand.ttf");
        File.WriteAllBytes(path, FileBytes);
        var options = new ImageOptions();
        options.Fonts["Brand"] = path;
        var attempts = 0;
        var repository = new SkiaFontRepository(new TestOptionsMonitor<ImageOptions>(options), _ => ++attempts == 1 ? null : SKTypeface.Default);

        repository.Find("Brand", false, false, string.Empty);
        repository.Find("Brand", false, false, string.Empty);
        repository.Find("Brand", false, false, string.Empty);

        attempts.Should().Be(2);
    }
}
