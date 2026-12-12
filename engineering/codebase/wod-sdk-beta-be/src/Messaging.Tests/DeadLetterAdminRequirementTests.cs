using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>The dead-letter admin needs a store that receives dead letters: on a broker it refuses to start without a durable one, instead of listing nothing for ever.</summary>
public sealed class DeadLetterAdminRequirementTests
{
    [Fact]
    public async Task The_admin_on_a_broker_without_a_durable_store_refuses_to_start()
    {
        using var host = BuildOnBroker(services => services.AddDeadLetterAdmin());

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*dead-letter admin*").WithMessage("*AddEfDeadLetterStore*");
    }

    [Fact]
    public async Task The_admin_on_a_broker_with_only_the_in_memory_store_refuses_to_start()
    {
        using var host = BuildOnBroker(
            services =>
            {
                services.AddDeadLetterAdmin();
                services.AddInMemoryDeadLetterQueryStore(); // resolves, but a broker never writes its dead letters here
            });

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*AddEfDeadLetterStore*");
    }

    [Fact]
    public async Task The_admin_on_a_broker_with_a_durable_store_starts()
    {
        using var host = BuildOnBroker(
            services =>
            {
                services.AddDeadLetterAdmin();
                services.Replace(ServiceDescriptor.Singleton<IDeadLetterRepository>(new DurableStub()));
            });

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task The_admin_on_the_in_memory_transport_starts()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        builder.Services.AddDeadLetterAdmin();
        builder.Services.AddInMemoryDeadLetterQueryStore();
        using var host = builder.Build();

        await host.StartAsync();
        await host.StopAsync();
    }

    // The in-memory host with a transport that is not in-memory: what the startup check sees on a broker.
    private static IHost BuildOnBroker(Action<IServiceCollection> configure)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        builder.Services.Replace(ServiceDescriptor.Singleton<ITransportCapabilities>(new ScheduledDeliveryRoutingTests.RoutingCapabilities()));
        builder.Services.Replace(ServiceDescriptor.Singleton<ISendTransport>(new ScheduledDeliveryRoutingTests.RecordingSendTransport()));
        configure(builder.Services);
        return builder.Build();
    }

    /// <summary>A store that only claims to be durable: the check looks at the marker, not at what the store does.</summary>
    private sealed class DurableStub : IDurableDeadLetterRepository
    {
        public ValueTask DeadLetterAsync(DeadLetterRecord record, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public async IAsyncEnumerable<DeadLetterRecord> ReadAsync(string source, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask ReplayAsync(string messageId, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public async IAsyncEnumerable<DeadLetterRecord> QueryAsync(DeadLetterQuery query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask<DeadLetterRecord?> FindAsync(string messageId, CancellationToken cancellationToken) => ValueTask.FromResult<DeadLetterRecord?>(null);

        public ValueTask<bool> UpdateAsync(DeadLetterRecord record, CancellationToken cancellationToken) => ValueTask.FromResult(false);

        public ValueTask<bool> RemoveAsync(string messageId, CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }
}
