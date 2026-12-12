using System.Text;
using AwesomeAssertions;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using WoD.Sdk.Beta.Be.Messaging.AzureServiceBus;
using WoD.Sdk.Beta.Be.Messaging.AzureServiceBus.Transports;
using WoD.Sdk.Beta.Be.Messaging.RabbitMq;
using WoD.Sdk.Beta.Be.Messaging.RabbitMq.Transports;
using WoD.Sdk.Beta.Be.Messaging.Serialization.Serializers;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// The id a RabbitMQ or Service Bus transport gives a message whose producer stamped none. A redelivery of the same message must
/// get the same id, or the inbox cannot dedupe it. The transports are built from DI and never started, so no broker is needed.
/// </summary>
public sealed class FallbackMessageIdTests
{
    private static readonly string EventType = typeof(RedeliveryProbeEvent).FullName!;

    [Fact]
    public async Task An_id_less_rabbitmq_message_keeps_its_id_across_a_redelivery()
    {
        await using var provider = BuildRabbitMq();
        var transport = (RabbitMqReceiveTransport)provider.GetRequiredService<IReceiveTransport>();

        var first = transport.TryReconstruct(RabbitDelivery(provider, "payload-a", redelivered: false));
        var redelivered = transport.TryReconstruct(RabbitDelivery(provider, "payload-a", redelivered: true));
        var other = transport.TryReconstruct(RabbitDelivery(provider, "payload-b", redelivered: false));

        first.Should().NotBeNull();
        first!.MessageId.Should().StartWith("rabbitmq:");
        redelivered!.MessageId.Should().Be(first.MessageId);
        other!.MessageId.Should().NotBe(first.MessageId);
    }

    [Fact]
    public async Task An_id_less_service_bus_message_keeps_its_id_across_a_redelivery()
    {
        await using var provider = BuildServiceBus();
        var transport = (AzureServiceBusReceiveTransport)provider.GetRequiredService<IReceiveTransport>();

        const string entity = "events/Subscriptions/orders";
        var first = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 42, deliveryCount: 1), entity);
        var redelivered = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 42, deliveryCount: 2), entity);
        var other = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 43, deliveryCount: 1), entity);

        first.Should().NotBeNull();
        first!.MessageId.Should().Be("servicebus:events/Subscriptions/orders:42");
        redelivered!.MessageId.Should().Be(first.MessageId);
        other!.MessageId.Should().NotBe(first.MessageId);
    }

    [Fact]
    public async Task A_service_bus_message_with_a_delivery_count_header_adds_its_native_redeliveries()
    {
        await using var provider = BuildServiceBus();
        var transport = (AzureServiceBusReceiveTransport)provider.GetRequiredService<IReceiveTransport>();

        var fresh = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 1, deliveryCount: 1, countHeader: "3"), "orders-queue");
        var redelivered = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 1, deliveryCount: 2, countHeader: "3"), "orders-queue");
        var unmarked = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 2, deliveryCount: 2), "orders-queue");

        fresh!.DeliveryCount.Should().Be(3); // three deliveries before this copy, the first of the copy itself
        redelivered!.DeliveryCount.Should().Be(4);
        unmarked!.DeliveryCount.Should().Be(2); // no header: the native count alone
    }

    [Fact]
    public async Task The_same_service_bus_sequence_number_on_two_entities_gives_two_ids()
    {
        await using var provider = BuildServiceBus();
        var transport = (AzureServiceBusReceiveTransport)provider.GetRequiredService<IReceiveTransport>();

        var onQueue = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 7, deliveryCount: 1), "orders-queue");
        var onSubscription = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 7, deliveryCount: 1), "events/Subscriptions/orders");
        var onOtherSubscription = transport.TryReconstruct(ServiceBusDelivery(provider, sequenceNumber: 7, deliveryCount: 1), "events/Subscriptions/billing");

        new[] { onQueue!.MessageId, onSubscription!.MessageId, onOtherSubscription!.MessageId }.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void A_nats_message_without_stream_metadata_gets_an_id_from_its_subject_and_body()
    {
        var body = Encoding.UTF8.GetBytes("payload");

        var first = FallbackMessageId.NatsUnsequenced("events.ping", body);

        first.Should().StartWith("nats:");
        FallbackMessageId.NatsUnsequenced("events.ping", body).Should().Be(first); // a redelivery keeps its id
        FallbackMessageId.NatsUnsequenced("events.pong", body).Should().NotBe(first);
        FallbackMessageId.NatsUnsequenced("events.ping", Encoding.UTF8.GetBytes("other")).Should().NotBe(first);
    }

    private static ServiceProvider BuildRabbitMq()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScannedHandlerDependencies();
        services.AddRabbitMqEventBus(o => o.ConnectionString = "amqp://guest:guest@localhost:5672", typeof(PingHandler).Assembly);
        return services.BuildServiceProvider();
    }

    private static ServiceProvider BuildServiceBus()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScannedHandlerDependencies();
        services.AddAzureServiceBusEventBus(
            o => o.ConnectionString = "Endpoint=sb://unused.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=ZmFrZQ==",
            typeof(PingHandler).Assembly);
        return services.BuildServiceProvider();
    }

    private static BasicDeliverEventArgs RabbitDelivery(IServiceProvider provider, string value, bool redelivered)
    {
        var properties = new BasicProperties
        {
            CorrelationId = "corr-1",
            Timestamp = new AmqpTimestamp(1_700_000_000),
            Headers = new Dictionary<string, object?>
            {
                [MessageHeaderConstants.EventType] = Encoding.UTF8.GetBytes(EventType),
                [MessageHeaderConstants.ContentType] = Encoding.UTF8.GetBytes("application/json"),
            },
        };
        return new BasicDeliverEventArgs("consumer", 1, redelivered, "ex", "rk", properties, Body(provider, value));
    }

    private static ServiceBusReceivedMessage ServiceBusDelivery(IServiceProvider provider, long sequenceNumber, int deliveryCount, string? countHeader = null)
    {
        var properties = new Dictionary<string, object>
        {
            [AzureServiceBusHeaderConstants.EventType] = EventType,
            [AzureServiceBusHeaderConstants.ContentType] = "application/json",
        };
        if (countHeader is not null)
            properties[MessageHeaderConstants.DeliveryCount] = countHeader;

        return ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromBytes(Body(provider, "v")),
            sequenceNumber: sequenceNumber,
            deliveryCount: deliveryCount,
            properties: properties);
    }

    private static byte[] Body(IServiceProvider provider, string value)
        => provider.GetRequiredService<IMessageSerializer>().Serialize(new RedeliveryProbeEvent { Value = value }, typeof(RedeliveryProbeEvent));
}
