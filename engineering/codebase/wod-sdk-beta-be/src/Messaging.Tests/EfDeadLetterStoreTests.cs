using System.Data.Common;
using System.Text;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;
using WoD.Sdk.Beta.Be.Messaging.Buses;
using WoD.Sdk.Beta.Be.Messaging.InMemory;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.RabbitMq;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;
using WoD.Sdk.Beta.Be.Messaging.Services;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// The EF dead-letter store against a real Postgres: a failure is written before the broker is acknowledged, then browsed, redriven to the failing endpoint and purged.
/// </summary>
/// <remarks>
///   - the RabbitMQ tests give each test its own container, as <see cref="BrokerScheduledDeliveryTests"/> does, so a queue name never carries messages over from another test
///   - the repository-level tests run over the in-memory transport and call the store directly, with explicit instants
/// </remarks>
public sealed class EfDeadLetterStoreTests(PostgresOutboxFixture fixture) : IClassFixture<PostgresOutboxFixture>, IAsyncLifetime, IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset Hour = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds()); // whole seconds: the column keeps microseconds

    private readonly RecordingLoggerProvider _logs = new();
    private readonly List<IHost> _hosts = [];
    private RabbitMqContainer? _rabbit;

    public Task InitializeAsync() => fixture.ResetAsync();

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            try
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await host.StopAsync(stop.Token); // a failed assertion must not leave a consumer running into the container's disposal
            }
            catch (OperationCanceledException)
            {
                // a host that is already stopped, or too slow to stop, is not this test's failure
            }

            host.Dispose();
        }

        if (_rabbit is not null)
            await _rabbit.DisposeAsync();
    }

    public void Dispose() => _logs.Dispose();

    [Fact]
    public async Task A_handler_failure_on_rabbitmq_is_stored_and_not_sent_to_the_dead_letter_queue()
    {
        await StartRabbitAsync();
        var probe = new BrokerProbe(int.MaxValue);
        await StartBrokerHostAsync("svc-a", probe);
        await WaitForConsumerAsync("svc-a");
        var id = "stored-" + Guid.NewGuid().ToString("N");

        await _hosts[0].Services.GetRequiredService<IEventBus>().PublishAsync(new BrokerProbeEvent { Value = "stored" }, new PublishOptions { MessageId = id });

        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.DeadLetterRowCountAsync(fixture) == 1, Timeout)).Should().BeTrue("the failure is written to the table");
        await Task.Delay(TimeSpan.FromSeconds(1.5)); // a native dead letter would have arrived by now

        var row = await ReadRowAsync(id);
        row.Endpoint.Should().Be("svc-a");
        row.Source.Should().Be("svc-a");
        row.Reason.Should().Contain("probe failure");
        row.ExceptionType.Should().Be(typeof(InvalidOperationException).FullName);
        row.State.Should().Be("dead_lettered");
        (await QueueCountAsync("dlq")).Should().Be(0u, "the store took it, so the broker's own dead-letter queue stays empty");
        (await QueueCountAsync("svc-a")).Should().Be(0u, "the broker was acknowledged");
        probe.Runs.Should().ContainSingle();
    }

    [Fact]
    public async Task A_failed_store_write_falls_back_to_the_dead_letter_queue()
    {
        await StartRabbitAsync();
        var probe = new BrokerProbe(int.MaxValue);
        await StartBrokerHostAsync("svc-a", probe, interceptor: new FailingCommandInterceptor(sql => sql.Contains("INSERT INTO", StringComparison.Ordinal) && sql.Contains("dead_letter_messages", StringComparison.Ordinal)));
        await WaitForConsumerAsync("svc-a");

        await _hosts[0].Services.GetRequiredService<IEventBus>().PublishAsync(new BrokerProbeEvent { Value = "fallback" }, new PublishOptions { MessageId = "fallback-" + Guid.NewGuid().ToString("N") });

        (await BrokerTestSupport.WaitUntilAsync(async () => await QueueCountAsync("dlq") >= 1, Timeout)).Should().BeTrue("a message the store could not take goes to the native dead-letter queue");
        (await BrokerTestSupport.DeadLetterRowCountAsync(fixture)).Should().Be(0);
        (await ReadDeadLetterReasonAsync()).Should().Contain("probe failure");
        _logs.Entries.Should().Contain(entry => entry.EventId == 6086 && entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Browse_filters_by_source_time_state_and_exception_type()
    {
        var host = BuildInMemoryHost();
        await host.StartAsync();
        await host.Services.GetRequiredService<IEventBus>().PublishAsync(new BoomEvent { Value = "boom" }, new PublishOptions { MessageId = "browse-boom" });
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.DeadLetterRowCountAsync(fixture) == 1, Timeout)).Should().BeTrue("the pipeline stores the failure");

        var repository = host.Services.GetRequiredService<IDeadLetterRepository>();
        await repository.DeadLetterAsync(Record("browse-a-old", "queue-a", new TimeoutException("slow upstream"), Hour.AddMinutes(-30)), CancellationToken.None);
        await repository.DeadLetterAsync(Record("browse-a-new", "queue-a", new TimeoutException("slow again"), Hour.AddMinutes(-10)), CancellationToken.None);
        await repository.DeadLetterAsync(Record("browse-b", "queue-b", new FormatException("bad input"), Hour.AddMinutes(-20)), CancellationToken.None);
        var admin = host.Services.GetRequiredService<IDeadLetterAdmin>();

        (await BrowseAsync(admin, new DeadLetterQuery())).Should().HaveCount(4);
        (await BrowseAsync(admin, DeadLetterQuery.ForSource("queue-a"))).Select(r => r.MessageId).Should().Equal("browse-a-new", "browse-a-old"); // newest first
        (await BrowseAsync(admin, new DeadLetterQuery { Sources = ["queue-a", "queue-b"] })).Should().HaveCount(3);
        (await BrowseAsync(admin, new DeadLetterQuery { DeadLetteredAfterUtc = Hour.AddMinutes(-25), DeadLetteredBeforeUtc = Hour.AddMinutes(-10) })).Select(r => r.MessageId).Should().Equal("browse-b");
        (await BrowseAsync(admin, new DeadLetterQuery { ExceptionType = "TimeoutException" })).Should().HaveCount(2);
        (await BrowseAsync(admin, new DeadLetterQuery { ExceptionType = typeof(InvalidOperationException).FullName })).Select(r => r.MessageId).Should().Equal("browse-boom");
        (await BrowseAsync(admin, new DeadLetterQuery { ReasonContains = "BAD INPUT" })).Should().ContainSingle();
        (await BrowseAsync(admin, new DeadLetterQuery { Limit = 2 })).Should().HaveCount(2);

        // The row the pipeline wrote reads back as the original envelope.
        var boom = (await admin.PeekAsync("browse-boom", CancellationToken.None))!;
        boom.Envelope.Body.Should().BeOfType<BoomEvent>().Which.Value.Should().Be("boom");
        boom.Destination.Should().Be(nameof(BoomEvent));

        (await admin.QuarantineAsync(DeadLetterQuery.ForSource("queue-b"), CancellationToken.None)).Should().Be(1);
        (await ReadRowAsync("browse-b")).State.Should().Be("quarantined");
        (await BrowseAsync(admin, new DeadLetterQuery())).Should().HaveCount(3);
        (await BrowseAsync(admin, new DeadLetterQuery { IncludeQuarantined = true })).Should().HaveCount(4);
        (await BrowseAsync(admin, new DeadLetterQuery { QuarantinedOnly = true })).Select(r => r.MessageId).Should().Equal("browse-b");

        (await admin.ReleaseAsync(new DeadLetterQuery { QuarantinedOnly = true }, CancellationToken.None)).Should().Be(1);
        (await ReadRowAsync("browse-b")).State.Should().Be("dead_lettered");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Redrive_by_id_reaches_only_the_failing_endpoint_and_removes_the_row(bool bindEndpointNameKeys)
    {
        await StartRabbitAsync();
        var a = new BrokerProbe(failures: 1);
        var b = new BrokerProbe();
        var bOutcomes = new BrokerOutcomes(); // a redrive svc-b dropped as a duplicate would never reach its handler, so b.Runs cannot see it
        await StartBrokerHostAsync("svc-a", a, bindEndpointNameKeys: bindEndpointNameKeys);
        var publisher = await StartBrokerHostAsync("svc-b", b, outcomes: bOutcomes, bindEndpointNameKeys: bindEndpointNameKeys);
        await WaitForConsumerAsync("svc-a");
        await WaitForConsumerAsync("svc-b");
        var id = "redrive-" + Guid.NewGuid().ToString("N");

        await publisher.Services.GetRequiredService<IEventBus>().PublishAsync(new BrokerProbeEvent { Value = "redrive" }, new PublishOptions { MessageId = id });
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.DeadLetterRowCountAsync(fixture) == 1, Timeout)).Should().BeTrue("svc-a's one failure is stored");
        (await BrokerTestSupport.WaitUntilAsync(() => b.Runs.Count == 1, Timeout)).Should().BeTrue();
        (await ReadRowAsync(id)).Endpoint.Should().Be("svc-a");

        var admin = _hosts[0].Services.GetRequiredService<IDeadLetterAdmin>();
        (await admin.RedriveAsync(id, CancellationToken.None)).Should().Be(RedriveOutcome.Redriven);

        (await BrokerTestSupport.WaitUntilAsync(() => a.Runs.Count >= 2, Timeout)).Should().BeTrue("the redrive comes back to svc-a");
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.DeadLetterRowCountAsync(fixture) == 0, Timeout)).Should().BeTrue("a sent redrive removes its row");
        if (!bindEndpointNameKeys)
            (await BrokerTestSupport.WaitUntilAsync(() => bOutcomes.Outcomes.Count >= 2, Timeout)).Should().BeTrue("the fan-out copy of the redrive reaches svc-b's queue and is settled there");

        await Task.Delay(TimeSpan.FromSeconds(1.5)); // anything wrongly sent on to svc-b would have arrived by now

        a.Runs.Should().HaveCount(2);
        a.Runs.Last().MessageId.Should().Be(id);
        a.Runs.Last().DeliveryCount.Should().Be(1); // a fresh budget: reset to 0 on the wire, the broker's first delivery
        DeadLetterHeaderConstants.ReadRedriveCount(new EventEnvelopeModel { MessageId = id, Body = new object(), BodyType = typeof(object), Headers = a.Runs.Last().Headers }).Should().Be(1);
        b.Runs.Should().ContainSingle("svc-b handled the original and never saw the redrive");

        // The redrive: absent from svc-b's queue when addressed by key, and skipped by the guard (never Duplicate, never a second Success) when it fans out to it.
        var redriveAtB = bindEndpointNameKeys ? Array.Empty<ConsumeOutcome>() : [ConsumeOutcome.Ignored];
        bOutcomes.Outcomes.Should().BeEquivalentTo([ConsumeOutcome.Success, .. redriveAtB], "one delivery handled at svc-b, the redrive not dropped as a Duplicate and not handled");
    }

    [Fact]
    public async Task Redrive_keeps_its_marker_and_quarantines_at_the_cap()
    {
        var host = BuildInMemoryHost();
        await host.StartAsync();
        var admin = host.Services.GetRequiredService<IDeadLetterAdmin>();
        const string id = "cap-1";
        await host.Services.GetRequiredService<IEventBus>().PublishAsync(new BoomEvent { Value = "stuck" }, new PublishOptions { MessageId = id });

        var previous = (await WaitForRowAsync(id, after: DateTimeOffset.MinValue)).DeadLetteredAt;
        for (var lap = 1; lap <= 3; lap++)
        {
            (await admin.RedriveAsync(id, CancellationToken.None)).Should().Be(RedriveOutcome.Redriven);
            var row = await WaitForRowAsync(id, after: previous); // it fails again, and the new death carries the marker
            row.RedriveCount.Should().Be(lap);
            row.EnvelopeJson.Should().Contain(DeadLetterHeaderConstants.RedriveCount);
            previous = row.DeadLetteredAt;
        }

        (await admin.RedriveAsync(id, CancellationToken.None)).Should().Be(RedriveOutcome.LimitReached);

        var final = await ReadRowAsync(id);
        final.State.Should().Be("quarantined");
        final.RedriveCount.Should().Be(3);
        (await BrowseAsync(admin, new DeadLetterQuery())).Should().BeEmpty("a quarantined record is hidden from the default browse");
    }

    [Fact]
    public async Task Purge_deletes_the_matching_rows()
    {
        await using var provider = BuildProvider();
        var repository = provider.GetRequiredService<IDeadLetterRepository>();
        await repository.DeadLetterAsync(Record("purge-a1", "queue-a", new TimeoutException("one"), Hour.AddMinutes(-50)), CancellationToken.None);
        await repository.DeadLetterAsync(Record("purge-a2", "queue-a", new TimeoutException("two"), Hour.AddMinutes(-5)), CancellationToken.None);
        await repository.DeadLetterAsync(Record("purge-b1", "queue-b", new TimeoutException("three"), Hour.AddMinutes(-40)), CancellationToken.None);
        var admin = provider.GetRequiredService<IDeadLetterAdmin>();

        (await admin.PurgeAsync(DeadLetterQuery.ForSource("queue-a"), CancellationToken.None)).Should().Be(2);
        (await BrokerTestSupport.DeadLetterRowCountAsync(fixture)).Should().Be(1);
        (await ReadRowAsync("purge-b1")).Source.Should().Be("queue-b");

        // Retention is a purge by age: the operator's decision, never the store's.
        (await admin.PurgeAsync(new DeadLetterQuery { DeadLetteredBeforeUtc = Hour }, CancellationToken.None)).Should().Be(1);
        (await BrokerTestSupport.DeadLetterRowCountAsync(fixture)).Should().Be(0);
    }

    [Fact]
    public async Task Dead_lettering_one_id_twice_keeps_one_row_with_the_latest_reason()
    {
        await using var provider = BuildProvider();
        var repository = provider.GetRequiredService<IDeadLetterRepository>();
        var first = Record("twice-1", "queue-a", new TimeoutException("first reason"), Hour);

        await repository.DeadLetterAsync(first, CancellationToken.None);
        await repository.DeadLetterAsync(first with { Reason = "second reason", ExceptionType = typeof(FormatException).FullName, DeadLetteredAtUtc = Hour.AddMinutes(1) }, CancellationToken.None);

        (await BrokerTestSupport.DeadLetterRowCountAsync(fixture)).Should().Be(1);
        var row = await ReadRowAsync("twice-1");
        row.Reason.Should().Be("second reason");
        row.ExceptionType.Should().Be(typeof(FormatException).FullName);
        row.DeadLetteredAt.Should().Be(Hour.AddMinutes(1));

        // Two replicas dead-lettering the same message at once: the loser of the insert writes over the winner's row.
        var racers = Enumerable.Range(0, 8).Select(n => repository.DeadLetterAsync(Record("twice-2", "queue-a", new TimeoutException($"reason {n}"), Hour.AddSeconds(n)), CancellationToken.None).AsTask());
        await Task.WhenAll(racers);

        (await BrokerTestSupport.DeadLetterRowCountAsync(fixture)).Should().Be(2);
        (await ReadRowAsync("twice-2")).Reason.Should().StartWith("reason ");
    }

    [Fact]
    public async Task A_row_that_no_longer_decodes_is_browsable_but_its_redrive_fails_and_keeps_it()
    {
        var send = new RecordingSendTransport();
        await using var provider = BuildProvider(send);
        var repository = provider.GetRequiredService<IDeadLetterRepository>();
        await repository.DeadLetterAsync(Record("bad-1", "queue-a", new TimeoutException("old"), Hour), CancellationToken.None);
        await fixture.ExecuteAsync("UPDATE dead_letter_messages SET type = 'no-such-event-type' WHERE message_id = 'bad-1';");
        var before = (await ReadRowAsync("bad-1")).EnvelopeJson;
        var admin = provider.GetRequiredService<IDeadLetterAdmin>();

        var browsed = (await BrowseAsync(admin, new DeadLetterQuery())).Should().ContainSingle().Subject;
        browsed.MessageId.Should().Be("bad-1");
        browsed.Envelope.BodyType.Should().Be<byte[]>();
        _logs.Entries.Should().Contain(entry => entry.EventId == 6088 && entry.Level == LogLevel.Warning);

        (await admin.RedriveAsync("bad-1", CancellationToken.None)).Should().Be(RedriveOutcome.Failed);
        send.Sent.Should().BeEmpty();
        (await BrokerTestSupport.DeadLetterRowCountAsync(fixture)).Should().Be(1, "a failed redrive keeps the record");

        // A state change on such a row must not overwrite the stored metadata with the placeholder's.
        (await admin.QuarantineAsync(DeadLetterQuery.ForSource("queue-a"), CancellationToken.None)).Should().Be(1);
        var after = await ReadRowAsync("bad-1");
        after.State.Should().Be("quarantined");
        after.EnvelopeJson.Should().Be(before);
        (await admin.PurgeAsync(new DeadLetterQuery { IncludeQuarantined = true }, CancellationToken.None)).Should().Be(1);
    }

    [Fact]
    public async Task A_replay_does_not_delete_a_newer_death_of_the_same_message()
    {
        var send = new RecordingSendTransport();
        await using var provider = BuildProvider(send);
        var repository = provider.GetRequiredService<IDeadLetterRepository>();
        await repository.DeadLetterAsync(Record("newer-1", "queue-a", new TimeoutException("first death"), Hour), CancellationToken.None);

        // The message dies again while the replay is on its way: the send hook moves the row's instant on, as a second death would.
        send.OnSend = () => fixture.ExecuteAsync("UPDATE dead_letter_messages SET dead_lettered_at = dead_lettered_at + interval '1 minute' WHERE message_id = 'newer-1';");
        await repository.ReplayAsync("newer-1", CancellationToken.None);

        var sent = send.Sent.Should().ContainSingle().Subject;
        sent.MessageId.Should().Be("newer-1");
        sent.DeliveryCount.Should().Be(0, "a redrive starts a fresh retry budget");
        (await ReadRowAsync("newer-1")).DeadLetteredAt.Should().Be(Hour.AddMinutes(1), "the newer death stays");

        send.OnSend = null;
        await repository.ReplayAsync("newer-1", CancellationToken.None);
        send.Sent.Should().HaveCount(2);
        (await BrokerTestSupport.DeadLetterRowCountAsync(fixture)).Should().Be(0, "a replay of the death it loaded removes it");
    }

    private static RetryConfig Budget(int maxAttempts) => new() { MaxAttempts = maxAttempts, Backoff = BackoffKind.None };

    private static async Task<List<DeadLetterRecord>> BrowseAsync(IDeadLetterAdmin admin, DeadLetterQuery query)
    {
        var records = new List<DeadLetterRecord>();
        await foreach (var record in admin.BrowseAsync(query, CancellationToken.None))
            records.Add(record);

        return records;
    }

    private static DeadLetterRecord Record(string id, string source, Exception exception, DateTimeOffset at)
        => DeadLetterRecord.From(
            new EventEnvelopeModel
            {
                MessageId = id,
                Body = new PingEvent { Value = "value-" + id },
                BodyType = typeof(PingEvent),
                Destination = source,
                DeliveryCount = 5,
                CorrelationId = "corr-" + id,
            },
            exception,
            at);

    private async Task<DeadLetterMessageEntity> ReadRowAsync(string id)
    {
        await using var context = fixture.NewContext();
        return await context.Set<DeadLetterMessageEntity>().AsNoTracking().SingleAsync(row => row.MessageId == id);
    }

    private async Task<DeadLetterMessageEntity> WaitForRowAsync(string id, DateTimeOffset after)
    {
        DeadLetterMessageEntity? found = null;
        (await BrokerTestSupport.WaitUntilAsync(
            async () =>
            {
                await using var context = fixture.NewContext();
                found = await context.Set<DeadLetterMessageEntity>().AsNoTracking().FirstOrDefaultAsync(row => row.MessageId == id && row.DeadLetteredAt > after);
                return found is not null;
            },
            Timeout)).Should().BeTrue($"a row for {id} newer than {after:O} appears");
        return found!;
    }

    private ServiceProvider BuildProvider(RecordingSendTransport? send = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(_logs));
        services.AddScannedHandlerDependencies();
        services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        if (send is not null)
            services.Replace(ServiceDescriptor.Singleton<ISendTransport>(send));

        AddStore(services);
        return services.BuildServiceProvider();
    }

    private IHost BuildInMemoryHost()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(_logs);
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(BoomHandler).Assembly);
        builder.Services.Configure<InMemoryEventBusOptions>(o => o.Retry = Budget(1)); // one attempt, so a failure dead-letters at once
        AddStore(builder.Services);
        var host = builder.Build();
        _hosts.Add(host);
        return host;
    }

    private void AddStore(IServiceCollection services, DbCommandInterceptor? interceptor = null)
    {
        services.AddDbContext<OutboxInboxTestDbContext>(options => options.UseNpgsql(fixture.ConnectionString).UseSnakeCaseNamingConvention().AddInterceptors(interceptor is null ? [] : [interceptor]));
        services.AddEfDeadLetterStore<OutboxInboxTestDbContext>();
        services.AddDeadLetterAdmin();
    }

    private async Task StartRabbitAsync()
    {
        _rabbit = new RabbitMqBuilder().Build();
        await _rabbit.StartAsync();
    }

    private async Task<IHost> StartBrokerHostAsync(string endpoint, BrokerProbe probe, DbCommandInterceptor? interceptor = null, BrokerOutcomes? outcomes = null, bool bindEndpointNameKeys = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(_logs);
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddSingleton(probe);
        if (outcomes is not null)
            builder.Services.AddSingleton<IMessagingMetricsService>(outcomes); // before the bus, which registers the meter only where none is set
        builder.Services.AddRabbitMqEventBus(
            o =>
            {
                o.ConnectionString = _rabbit!.GetConnectionString();
                o.DeadLetterQueue = "dlq";
            },
            typeof(BrokerProbeHandler).Assembly);
        builder.Services.AddMessageTopology(
            o =>
            {
                o.SharedEndpointName = endpoint;
                o.BindEndpointNameKeys = bindEndpointNameKeys;
            });
        builder.Services.Configure<InMemoryEventBusOptions>(o => o.Retry = Budget(1)); // one attempt, so a failure dead-letters at once
        AddStore(builder.Services, interceptor);

        var host = builder.Build();
        _hosts.Add(host);
        await host.StartAsync();
        return host;
    }

    /// <summary>Waits until the queue exists with a consumer on it: its bindings are made before the consumer attaches, so a publish after this is routed.</summary>
    private async Task WaitForConsumerAsync(string queue)
    {
        var factory = new ConnectionFactory { Uri = new Uri(_rabbit!.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        var attached = await BrokerTestSupport.WaitUntilAsync(
            async () =>
            {
                try
                {
                    await using var channel = await connection.CreateChannelAsync();
                    return (await channel.QueueDeclarePassiveAsync(queue)).ConsumerCount > 0;
                }
                catch (Exception)
                {
                    return false; // not declared yet: the passive declare closes its channel
                }
            },
            Timeout);
        attached.Should().BeTrue($"queue {queue} needs a consumer before the test publishes");
    }

    private async Task<uint> QueueCountAsync(string queue)
    {
        var factory = new ConnectionFactory { Uri = new Uri(_rabbit!.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        try
        {
            await using var channel = await connection.CreateChannelAsync();
            return (await channel.QueueDeclarePassiveAsync(queue)).MessageCount;
        }
        catch (Exception)
        {
            return 0; // the adapter declares the queue on start
        }
    }

    private async Task<string> ReadDeadLetterReasonAsync()
    {
        var factory = new ConnectionFactory { Uri = new Uri(_rabbit!.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        var message = await channel.BasicGetAsync("dlq", autoAck: true);
        message.Should().NotBeNull();
        var reason = message!.BasicProperties.Headers![MessageHeaderConstants.DeadLetterReason];
        return reason is byte[] bytes ? Encoding.UTF8.GetString(bytes) : reason?.ToString() ?? string.Empty;
    }

    /// <summary>Fails every command whose text matches, as a database that refuses the write does.</summary>
    /// <param name="matches">Whether a command text is one to refuse.</param>
    private sealed class FailingCommandInterceptor(Func<string, bool> matches) : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Check(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Check(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return ValueTask.FromResult(result);
        }

        private void Check(DbCommand command)
        {
            if (matches(command.CommandText))
                throw new InvalidOperationException("the store refused the write");
        }
    }
}
