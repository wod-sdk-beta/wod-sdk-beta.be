namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>
/// Defines a dead-letter store that survives a restart. The consume pipeline settles every dead letter into it on every transport,
/// acknowledging the broker afterwards; the broker's own dead-letter queue keeps only what the store could not take.
/// </summary>
/// <remarks>
///   - a store without this marker (the in-memory ones) leaves the transport's own dead-letter queue as the terminus
///   - a custom durable store (Redis, SQL Server) opts in by implementing it
/// </remarks>
public interface IDurableDeadLetterRepository : IDeadLetterQueryRepository;
