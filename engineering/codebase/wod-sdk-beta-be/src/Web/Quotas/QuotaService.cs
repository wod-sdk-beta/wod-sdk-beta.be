using Microsoft.Extensions.Options;

namespace WoD.Sdk.Beta.Be.Web.Quotas;

/// <summary>Provides quota counting over <see cref="IQuotaRepository"/>, one counter per quota, window and subject.</summary>
/// <param name="repository">The counters.</param>
/// <param name="options">The quotas; <c>Quotas</c> reloads live.</param>
/// <param name="time">The clock windows are cut from.</param>
public sealed class QuotaService(IQuotaRepository repository, IOptionsMonitor<QuotaOptions> options, TimeProvider time) : IQuotaService
{
    /// <inheritdoc />
    public async Task<QuotaResult> TryConsumeAsync(string quota, string subject, string? plan = null, long amount = 1, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        var (_, limit, key, startsAt, endsAt) = Resolve(quota, subject, plan);
        var used = await repository.TryIncrementAsync(key, amount, limit, endsAt?.AddMinutes(5), cancellationToken);
        if (used is { } count)
            return new QuotaResult { Quota = quota, Subject = subject, WindowStart = startsAt, Allowed = true, Limit = limit, Used = count, ResetsAt = endsAt };

        return new QuotaResult { Quota = quota, Subject = subject, WindowStart = startsAt, Allowed = false, Limit = limit, Used = await repository.GetAsync(key, cancellationToken), ResetsAt = endsAt };
    }

    /// <inheritdoc />
    public Task RefundAsync(string quota, string subject, long amount = 1, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        return repository.DecrementAsync(Resolve(quota, subject, null).Key, amount, cancellationToken);
    }

    /// <inheritdoc />
    public Task RefundAsync(QuotaResult consumed, long amount = 1, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(consumed);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        if (!consumed.Allowed)
            return Task.CompletedTask;

        var subject = consumed.Subject ?? throw new ArgumentException("The result carries no subject; pass the result of TryConsumeAsync.", nameof(consumed));
        return repository.DecrementAsync(Resolve(consumed.Quota, subject, null, consumed.WindowStart).Key, amount, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<QuotaResult> GetUsageAsync(string quota, string subject, string? plan = null, CancellationToken cancellationToken = default)
    {
        var (_, limit, key, startsAt, endsAt) = Resolve(quota, subject, plan);
        return new QuotaResult { Quota = quota, Subject = subject, WindowStart = startsAt, Allowed = true, Limit = limit, Used = await repository.GetAsync(key, cancellationToken), ResetsAt = endsAt };
    }

    /// <summary>Resolves the quota's counter for the window containing <paramref name="at"/>, else the current one.</summary>
    private (QuotaDefinitionOptions Definition, long? Limit, string Key, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt) Resolve(string quota, string subject, string? plan, DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(quota);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var current = options.CurrentValue;
        var definition = current.Definitions.TryGetValue(quota, out var found)
            ? found
            : throw new InvalidOperationException($"No quota '{quota}' is defined under {QuotaOptions.SectionName}:Definitions.");
        var (window, startsAt, endsAt) = QuotaPeriodMapper.Window(definition.Period, at ?? time.GetUtcNow());
        return (definition, definition.LimitFor(plan ?? current.DefaultPlan), $"{quota.ToLowerInvariant()}:{window}:{subject}", startsAt, endsAt);
    }
}
