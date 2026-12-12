using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Saga;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>An opted-in feature that nothing can serve is refused when the host starts, not left to fall back silently.</summary>
public sealed class MessagingRequirementTests
{
    [Fact]
    public async Task Delayed_retry_without_a_scheduler_refuses_to_start()
    {
        using var host = Build(services => services.AddDelayedEventRetry(), withScheduler: false);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*delayed retry*AddEfScheduledDelivery*");
    }

    [Fact]
    public async Task Second_level_retry_without_a_scheduler_refuses_to_start()
    {
        using var host = Build(services => services.AddSecondLevelEventRetry(), withScheduler: false);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*second-level retry*AddEfScheduledDelivery*");
    }

    [Fact]
    public async Task Delayed_retry_on_a_transport_that_cannot_delay_says_it_cannot_hold_a_message()
    {
        using var host = Build(services => services.AddDelayedEventRetry(), withScheduler: false);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage(
            "The delayed retry (AddDelayedEventRetry) has no scheduler: transport Routing cannot hold a message and no IDelayedDeliveryService is registered. Call AddEfScheduledDelivery<TContext>() or set DelayedRetryOptions.Enabled = false.");
    }

    [Fact]
    public async Task Delayed_retry_on_a_transport_that_delays_says_no_scheduler_is_registered_for_it()
    {
        using var host = Build(services => services.AddDelayedEventRetry(), withScheduler: false, transportDelays: true);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage(
            "The delayed retry (AddDelayedEventRetry) has no scheduler: no IDelayedDeliveryService is registered for transport Routing. Call AddEfScheduledDelivery<TContext>() or set DelayedRetryOptions.Enabled = false.");
    }

    [Fact]
    public async Task Second_level_retry_on_a_transport_that_cannot_delay_says_it_cannot_hold_a_message()
    {
        using var host = Build(services => services.AddSecondLevelEventRetry(), withScheduler: false);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage(
            "The second-level retry (AddSecondLevelEventRetry) has no scheduler: transport Routing cannot hold a message and no IDelayedDeliveryService is registered. Call AddEfScheduledDelivery<TContext>() or set SecondLevelRetryOptions.Enabled = false.");
    }

    [Fact]
    public async Task Second_level_retry_on_a_transport_that_delays_says_no_scheduler_is_registered_for_it()
    {
        using var host = Build(services => services.AddSecondLevelEventRetry(), withScheduler: false, transportDelays: true);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage(
            "The second-level retry (AddSecondLevelEventRetry) has no scheduler: no IDelayedDeliveryService is registered for transport Routing. Call AddEfScheduledDelivery<TContext>() or set SecondLevelRetryOptions.Enabled = false.");
    }

    [Fact]
    public async Task A_saga_with_timeouts_without_a_scheduler_refuses_to_start()
    {
        using var host = Build(services => services.AddSaga<OrderStateMachine, OrderSagaState>(), withScheduler: false);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*OrderStateMachine*AddEfScheduledDelivery*");
    }

    [Fact]
    public async Task A_saga_without_timeouts_starts()
    {
        // StrictOrderStateMachine declares no Schedule; ShipmentStateMachine does, so it would be refused like OrderStateMachine.
        using var host = Build(services => services.AddSaga<StrictOrderStateMachine, StrictOrderSagaState>(), withScheduler: false);

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task Disabled_delayed_retry_starts()
    {
        using var host = Build(services => services.AddDelayedEventRetry(o => o.Enabled = false), withScheduler: false);

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task Every_refusal_is_reported_at_once()
    {
        using var host = Build(
            services =>
            {
                services.AddDelayedEventRetry();
                services.AddSecondLevelEventRetry();
            },
            withScheduler: false);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*delayed retry*").WithMessage("*second-level retry*");
    }

    [Fact]
    public async Task The_in_memory_transport_with_every_feature_starts()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        builder.Services.AddDelayedEventRetry();
        builder.Services.AddSecondLevelEventRetry();
        builder.Services.AddSaga<OrderStateMachine, OrderSagaState>();
        using var host = builder.Build();

        await host.StartAsync();
        await host.StopAsync();
    }

    // The in-memory host with a transport that cannot delay unless asked, and no scheduler unless asked.
    private static IHost Build(Action<IServiceCollection> configure, bool withScheduler, bool transportDelays = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        builder.Services.Replace(ServiceDescriptor.Singleton<ITransportCapabilities>(new ScheduledDeliveryRoutingTests.RoutingCapabilities { NativeScheduling = transportDelays }));
        builder.Services.Replace(ServiceDescriptor.Singleton<ISendTransport>(new ScheduledDeliveryRoutingTests.RecordingSendTransport()));
        if (!withScheduler)
            builder.Services.RemoveAll<IDelayedDeliveryService>();

        configure(builder.Services);
        return builder.Build();
    }
}
