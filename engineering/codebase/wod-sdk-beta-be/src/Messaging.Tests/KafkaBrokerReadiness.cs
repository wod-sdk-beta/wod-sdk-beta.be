using System.Diagnostics;
using Confluent.Kafka;
using Confluent.Kafka.Admin;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// Waits for a freshly started Kafka container to register its broker and then creates the topics a test class uses. A topic
/// that the first produce creates on the fly can be refused with "Invalid replication factor" while the broker is still
/// registering; creating it here, with replication factor 1, after the broker answers, removes that race.
/// </summary>
internal static class KafkaBrokerReadiness
{
    /// <summary>How long a Kafka test class waits for its broker and its topics before the class fails.</summary>
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Polls the broker's metadata until it lists a broker, then creates each topic with one partition and replication factor 1.
    /// </summary>
    /// <param name="bootstrap">The container's bootstrap address.</param>
    /// <param name="topics">The topics to create; one that already exists counts as created.</param>
    /// <param name="timeout">How long the broker wait and the creation share.</param>
    /// <param name="ct">Cancels the wait.</param>
    /// <exception cref="TimeoutException">The broker did not answer, or a topic was still refused, when the timeout passed; carries the last error.</exception>
    public static async Task EnsureTopicsAsync(string bootstrap, IReadOnlyCollection<string> topics, TimeSpan timeout, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrap }).Build();

        await WaitForBrokerAsync(admin, timeout, clock, ct);
        await EnsureTopicsAsync(
            pending => admin.CreateTopicsAsync(pending.Select(name => new TopicSpecification { Name = name, NumPartitions = 1, ReplicationFactor = 1 })),
            topics,
            timeout - clock.Elapsed,
            ct);
    }

    /// <summary>
    /// Calls <paramref name="create"/> until every topic is created or already exists, retrying only the topics the broker refused
    /// for a reason that passes once it is ready (<c>InvalidReplicationFactor</c>, <c>BrokerNotAvailable</c>, <c>LeaderNotAvailable</c>).
    /// </summary>
    /// <param name="create">Creates the given topics; throws <see cref="CreateTopicsException"/> with a report per topic when any is refused.</param>
    /// <param name="topics">The topics to create.</param>
    /// <param name="timeout">How long to keep retrying.</param>
    /// <param name="ct">Cancels the wait.</param>
    /// <exception cref="TimeoutException">A topic was still refused when the timeout passed; carries the last error.</exception>
    public static async Task EnsureTopicsAsync(Func<IReadOnlyCollection<string>, Task> create, IReadOnlyCollection<string> topics, TimeSpan timeout, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var pending = topics.ToList();
        Exception? last = null;
        var lastError = "none";

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await create(pending);
                return;
            }
            catch (CreateTopicsException ex)
            {
                var refused = ex.Results.Where(report => report.Error.Code is not (ErrorCode.NoError or ErrorCode.TopicAlreadyExists)).ToList();
                if (refused.Count == 0)
                    return;

                if (refused.Any(report => !IsRetryable(report.Error.Code)))
                    throw;

                pending = refused.Select(report => report.Topic).ToList();
                last = ex;
                lastError = string.Join(", ", refused.Select(report => $"{report.Topic}: {report.Error.Code}"));
            }

            var remaining = timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
                throw new TimeoutException($"Kafka topics [{string.Join(", ", pending)}] were not created within {timeout}; last error: {lastError}.", last);

            await Task.Delay(remaining < RetryInterval ? remaining : RetryInterval, ct);
        }
    }

    private static async Task WaitForBrokerAsync(IAdminClient admin, TimeSpan timeout, Stopwatch clock, CancellationToken ct)
    {
        var lastError = "none";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (admin.GetMetadata(MetadataTimeout).Brokers.Count >= 1)
                    return;

                lastError = "the metadata lists no broker";
            }
            catch (KafkaException ex)
            {
                lastError = ex.Error.Reason;
            }

            var remaining = timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
                throw new TimeoutException($"No Kafka broker registered within {timeout}; last error: {lastError}.");

            await Task.Delay(remaining < RetryInterval ? remaining : RetryInterval, ct);
        }
    }

    private static bool IsRetryable(ErrorCode code) => code is ErrorCode.InvalidReplicationFactor or ErrorCode.BrokerNotAvailable or ErrorCode.LeaderNotAvailable;
}
