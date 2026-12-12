using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using WoD.Sdk.Beta.Be.Messaging.InMemory;
using WoD.Sdk.Beta.Be.Messaging.AzureServiceBus;
using WoD.Sdk.Beta.Be.Messaging.Buses;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Reliability.Services;
using WoD.Sdk.Beta.Be.Messaging.Saga;
using WoD.Sdk.Beta.Be.Messaging.Transport;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>One route for every delay: the transport when it holds a message, else the registered scheduler, else a refusal.</summary>
public sealed class ScheduledDeliveryRoutingTests
{
    [Fact]
    public async Task A_delayed_publish_on_a_transport_without_delay_goes_to_the_scheduler()
    {
        var send = new RecordingSendTransport();
        var scheduler = new RecordingScheduler();
        using var host = await StartAsync(new RoutingCapabilities(), send, scheduler);

        await host.Services.GetRequiredService<IEventBus>().PublishAsync(new PingEvent { Value = "later" }, new PublishOptions { Delay = TimeSpan.FromMinutes(5) });

        scheduler.Scheduled.Should().ContainSingle().Which.NotBeforeUtc.Should().NotBeNull();
        send.Sent.Should().BeEmpty(); // not sent early
    }

    [Fact]
    public async Task A_delayed_publish_without_a_scheduler_throws_before_anything_is_sent()
    {
        var send = new RecordingSendTransport();
        using var host = await StartAsync(new RoutingCapabilities(), send, scheduler: null);

        var publish = async () => await host.Services.GetRequiredService<IEventBus>().PublishAsync(new PingEvent { Value = "later" }, new PublishOptions { Delay = TimeSpan.FromMinutes(5) });

        (await publish.Should().ThrowAsync<NotSupportedException>()).WithMessage("*AddEfScheduledDelivery*");
        send.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task A_delayed_publish_on_a_delaying_transport_is_sent_with_not_before()
    {
        var send = new RecordingSendTransport();
        var scheduler = new RecordingScheduler();
        using var host = await StartAsync(new RoutingCapabilities { NativeScheduling = true }, send, scheduler);

        await host.Services.GetRequiredService<IEventBus>().PublishAsync(new PingEvent { Value = "later" }, new PublishOptions { Delay = TimeSpan.FromMinutes(5) });

        send.Sent.Should().ContainSingle().Which.NotBeforeUtc.Should().NotBeNull();
        scheduler.Scheduled.Should().BeEmpty();
    }

    [Fact]
    public async Task Delayed_retry_is_active_with_a_scheduler_on_a_transport_without_delay()
    {
        using var host = await StartAsync(new RoutingCapabilities(), new RecordingSendTransport(), new RecordingScheduler(), services => services.AddDelayedEventRetry());

        host.Services.GetRequiredService<DelayedRetryService>().IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task A_saga_timeout_on_a_transport_without_delay_goes_through_the_scheduler()
    {
        var scheduler = new RecordingScheduler();
        using var host = await StartAsync(
            new RoutingCapabilities(),
            send: null, // feeds the in-memory channel, so the saga consumes OrderPlaced
            scheduler,
            services =>
            {
                services.AddMessagingRecorder();
                services.AddSaga<OrderStateMachine, OrderSagaState>();
            });
        var harness = MessagingTestHarness.Attach(host.Services);

        await host.Services.GetRequiredService<IEventBus>().PublishAsync(new OrderPlaced { OrderId = "order-route", Total = 10m });

        // The timeout is an ordinary bus publish that the bus parked on the scheduler.
        await harness.Published.WaitForAsync<PaymentOverdue>(timeout: TimeSpan.FromSeconds(10));
        var scheduled = scheduler.Scheduled.Should().ContainSingle(e => e.BodyType == typeof(PaymentOverdue)).Which;
        scheduled.Headers.Should().ContainKey(SagaHeaderConstants.TimeoutName);
        scheduled.Headers.Should().ContainKey(SagaHeaderConstants.TimeoutToken);
        scheduled.CorrelationId.Should().Be("order-route");
        scheduled.PartitionKey.Should().Be("order-route");
    }

    [Fact]
    public async Task Transport_scheduled_delivery_sends_now_with_not_before()
    {
        var send = new RecordingSendTransport();
        var due = DateTimeOffset.UtcNow.AddMinutes(3);
        var envelope = new EventEnvelopeModel { MessageId = "m-1", Body = new PingEvent { Value = "x" }, BodyType = typeof(PingEvent) };

        await new TransportScheduledDeliveryService(send).ScheduleAsync(envelope, due, CancellationToken.None);

        send.Sent.Should().ContainSingle().Which.NotBeforeUtc.Should().Be(due);
    }

    [Fact]
    public void Service_bus_registration_adds_the_transport_scheduler()
    {
        var services = new ServiceCollection();
        services.AddAzureServiceBusEventBus(
            o => o.ConnectionString = "Endpoint=sb://unused.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=ZmFrZQ==",
            typeof(PingHandler).Assembly);

        services.Should().Contain(d => d.ServiceType == typeof(IDelayedDeliveryService) && d.ImplementationType == typeof(TransportScheduledDeliveryService));
    }

    private static async Task<IHost> StartAsync(
        RoutingCapabilities capabilities,
        RecordingSendTransport? send,
        RecordingScheduler? scheduler,
        Action<IServiceCollection>? configure = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        builder.Services.Replace(ServiceDescriptor.Singleton<ITransportCapabilities>(capabilities));
        builder.Services.RemoveAll<IDelayedDeliveryService>();
        if (scheduler is not null)
            builder.Services.AddSingleton<IDelayedDeliveryService>(scheduler);

        // A recording transport that still feeds the in-memory channel, so a published message is consumed as usual.
        builder.Services.Replace(ServiceDescriptor.Singleton<ISendTransport>(provider =>
            new RecordingSendTransport(provider.GetRequiredService<InMemoryEventChannel>(), forward: send is null)));
        if (send is not null)
            builder.Services.Replace(ServiceDescriptor.Singleton<ISendTransport>(send));

        configure?.Invoke(builder.Services);
        var host = builder.Build();
        await host.StartAsync();
        return host;
    }

    /// <summary>A transport that holds nothing back by default, so the bus has to route a delay itself.</summary>
    internal sealed class RoutingCapabilities : ITransportCapabilities
    {
        public bool NativeScheduling { get; init; }

        public bool NativeDeadLetter => false;

        public bool NativeDelay => false;

        public bool NativeDedupe => false;

        public bool NativeOrdering => false;

        public bool NativePriority => false;

        public bool NativeTimeToLive => false;

        public bool NativeSessions => false;

        public bool NativePublisherConfirms => false;

        public bool NativeTransactions => false;

        public bool NativeRequestReply => false;

        public bool SettlesInContext => false;

        public bool ThreadAffineConsume => false;
    }

    internal sealed class RecordingSendTransport(InMemoryEventChannel? channel = null, bool forward = false) : ISendTransport
    {
        private readonly ConcurrentQueue<EventEnvelopeModel> _sent = new();

        public IReadOnlyCollection<EventEnvelopeModel> Sent => _sent;

        public ValueTask SendAsync(EventEnvelopeModel envelope, CancellationToken cancellationToken)
        {
            _sent.Enqueue(envelope);
            return forward && channel is not null ? channel.Writer.WriteAsync(envelope, cancellationToken) : ValueTask.CompletedTask;
        }
    }

    internal sealed class RecordingScheduler : IDelayedDeliveryService
    {
        private readonly ConcurrentQueue<EventEnvelopeModel> _scheduled = new();

        public IReadOnlyCollection<EventEnvelopeModel> Scheduled => _scheduled;

        public ValueTask ScheduleAsync(EventEnvelopeModel envelope, DateTimeOffset notBeforeUtc, CancellationToken cancellationToken)
        {
            _scheduled.Enqueue(envelope with { NotBeforeUtc = notBeforeUtc });
            return ValueTask.CompletedTask;
        }
    }
}
