using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenFeature;
using OpenFeature.DependencyInjection;
using OpenFeature.Providers.Memory;
using WoD.Sdk.Beta.Be.FeatureFlags.Core;
using WoD.Sdk.Beta.Be.FeatureFlags.OpenFeature;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.FeatureFlags;

/// <summary>
/// The OpenFeature seam: <see cref="IFeatureFlags"/> over an OpenFeature client, wired with <c>AddOpenFeatureFlags</c>,
/// and the endpoint gate on either provider. OpenFeature's API is a process-wide singleton, so every test that sets a
/// provider lives in this one class (xunit runs a class serially).
/// </summary>
public sealed class OpenFeatureFlagsTests
{
    // AddProvider with the in-memory provider: in OpenFeature.DependencyInjection 2.2.0 the AddInMemoryProvider(Action)
    // shortcut leaves HasDefaultProvider false, so the provider is never set (see FeatureFlags.md).
    private static void Flags(OpenFeatureBuilder builder) => builder.AddProvider(_ => new InMemoryProvider(new Dictionary<string, Flag>
    {
        ["checkout"] = new Flag<bool>(new Dictionary<string, bool> { ["on"] = true, ["off"] = false }, "on"),
        ["pricing"] = new Flag<bool>(new Dictionary<string, bool> { ["on"] = true, ["off"] = false }, "off"),
    }));

    private static async Task<WebApplication> StartAsync(Action<IServiceCollection> register, Action<WebApplication> map)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        register(builder.Services);
        var app = builder.Build();
        map(app);
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task TheAdapterAnswersWhatTheProviderSaysForAFlagThatIsOnOrOff()
    {
        await using var app = await StartAsync(services => services.AddOpenFeatureFlags(Flags), _ => { });
        using var scope = app.Services.CreateScope();
        var flags = scope.ServiceProvider.GetRequiredService<IFeatureFlags>();

        flags.Should().BeOfType<OpenFeatureFeatureFlags>();
        (await flags.IsEnabledAsync("checkout")).Should().BeTrue();
        (await flags.IsEnabledAsync("pricing")).Should().BeFalse();
    }

    [Fact]
    public async Task AFlagTheProviderDoesNotKnowIsOffLikeAMissingFeatureManagementFlag()
    {
        await using var app = await StartAsync(services => services.AddOpenFeatureFlags(Flags), _ => { });
        using var scope = app.Services.CreateScope();
        var flags = scope.ServiceProvider.GetRequiredService<IFeatureFlags>();

        (await flags.IsEnabledAsync("nobody-defined-this")).Should().BeFalse();
    }

    [Fact]
    public async Task ACancelledTokenStopsTheCheckBeforeTheProviderIsAsked()
    {
        await using var app = await StartAsync(services => services.AddOpenFeatureFlags(Flags), _ => { });
        using var scope = app.Services.CreateScope();
        var flags = scope.ServiceProvider.GetRequiredService<IFeatureFlags>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var check = async () => await flags.IsEnabledAsync("checkout", cancelled.Token);

        await check.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TheAdapterOverAClientReadsTheFlagsOfTheGlobalProvider()
    {
        await Api.Instance.SetProviderAsync(new InMemoryProvider(new Dictionary<string, Flag>
        {
            ["live"] = new Flag<bool>(new Dictionary<string, bool> { ["on"] = true, ["off"] = false }, "on"),
        }));
        var flags = new OpenFeatureFeatureFlags(Api.Instance.GetClient());

        (await flags.IsEnabledAsync("live")).Should().BeTrue();
        (await flags.IsEnabledAsync("dark")).Should().BeFalse();
        var blank = () => flags.IsEnabledAsync(" ").AsTask();
        await blank.Should().ThrowAsync<ArgumentException>();
        var noClient = () => new OpenFeatureFeatureFlags(null!);
        noClient.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task RequireFeaturesLetsARequestThroughWhileTheOpenFeatureFlagIsOnAndAnswers404WhileItIsOff()
    {
        await using var app = await StartAsync(
            services => services.AddOpenFeatureFlags(Flags),
            web =>
            {
                web.MapGet("/checkout", () => "ok").RequireFeatures("checkout");
                web.MapGet("/pricing", () => "ok").RequireFeatures("pricing");
                web.MapGet("/both", () => "ok").RequireFeatures("checkout", "pricing");
                web.MapGet("/unknown", () => "ok").RequireFeatures("nobody-defined-this");
            });
        var client = app.GetTestServer().CreateClient();

        (await client.GetAsync("/checkout")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/pricing")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync("/both")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync("/unknown")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task OpenFeatureWinsOverTheFeatureManagementFacadeInEitherRegistrationOrder()
    {
        foreach (var openFeatureFirst in new[] { true, false })
        {
            await using var app = await StartAsync(
                services =>
                {
                    if (openFeatureFirst)
                    {
                        services.AddOpenFeatureFlags(Flags);
                        services.AddFeatureFlags();
                    }
                    else
                    {
                        services.AddFeatureFlags();
                        services.AddOpenFeatureFlags(Flags);
                    }
                },
                _ => { });
            using var scope = app.Services.CreateScope();

            scope.ServiceProvider.GetRequiredService<IFeatureFlags>().Should().BeOfType<OpenFeatureFeatureFlags>($"OpenFeature first: {openFeatureFirst}");
        }
    }

    [Fact]
    public void RegistrationRefusesMissingArguments()
    {
        var noServices = () => ((IServiceCollection)null!).AddOpenFeatureFlags(Flags);
        noServices.Should().Throw<ArgumentNullException>();
        var noConfigure = () => new ServiceCollection().AddOpenFeatureFlags(null!);
        noConfigure.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task TheProviderIsShutDownWhenTheHostStops()
    {
        var provider = new ShutdownRecordingProvider();
        var app = await StartAsync(services => services.AddOpenFeatureFlags(builder => builder.AddProvider(_ => provider)), _ => { });

        provider.ShutdownCalls.Should().Be(0);
        await app.StopAsync();
        await app.DisposeAsync();

        provider.ShutdownCalls.Should().Be(1);
    }

    private sealed class ShutdownRecordingProvider : InMemoryProvider
    {
        public int ShutdownCalls { get; private set; }

        public override Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            ShutdownCalls++;
            return base.ShutdownAsync(cancellationToken);
        }
    }
}
