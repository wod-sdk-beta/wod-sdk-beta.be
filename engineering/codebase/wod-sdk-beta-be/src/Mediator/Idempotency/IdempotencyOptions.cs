namespace WoD.Sdk.Beta.Be.Mediator.Idempotency;

/// <summary>Holds the replay lifetime and the in-progress lease the deduplicating interceptor and the in-memory store use.</summary>
public sealed record IdempotencyOptions
{
    /// <summary>Gets or sets how long a successful response replays for its key. Default one day.</summary>
    public TimeSpan Ttl { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Gets or sets how long an in-memory in-progress key blocks duplicates before it expires. Default 5 minutes.</summary>
    public TimeSpan PendingLease { get; set; } = TimeSpan.FromMinutes(5);
}
