namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Holds options for the scheduled-message relay.</summary>
public sealed record ScheduledDeliveryOptions
{
    /// <summary>How often the relay polls for due rows; also the bound on how late a message is sent. Default 1s.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Maximum rows claimed per batch. Default 100.</summary>
    public int BatchSize { get; set; } = 100;

    /// <summary>Relay attempts before a failing row may be parked; it is parked only once it is also older than <see cref="MinAgeBeforePark"/>. Default 10.</summary>
    public int MaxRelayAttempts { get; set; } = 10;

    /// <summary>How long after <c>due_at</c> a failing row at <see cref="MaxRelayAttempts"/> must be before it is parked; until then it keeps retrying. Default 24 hours.</summary>
    public TimeSpan MinAgeBeforePark { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Delay before the second attempt of a failed row; each further attempt doubles it (with jitter) up to <see cref="RetryMaxDelay"/>. Default 5s.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Longest wait between two attempts of one row. Default 15 minutes.</summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Longest the relay spends saving a batch's outcome and committing its claim when the host is stopping. Default 10s.</summary>
    public TimeSpan SettleTimeout { get; set; } = TimeSpan.FromSeconds(10);
}
