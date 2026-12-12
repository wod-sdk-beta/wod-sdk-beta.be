using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>What the broker end-to-end tests share: the EF scheduled-message store over the Postgres fixture, a poll-until helper and a row count.</summary>
internal static class BrokerTestSupport
{
    /// <summary>How often the relay looks for due rows; real-clock tests wait on it, so it is short.</summary>
    public static readonly TimeSpan RelayPollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>Registers the test context over the fixture's database and the EF scheduled-message store with its relay on the short poll.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="fixture">The Postgres container holding <c>scheduled_messages</c>.</param>
    public static IServiceCollection AddScheduledStore(this IServiceCollection services, PostgresOutboxFixture fixture)
    {
        services.AddDbContext<OutboxInboxTestDbContext>(options => options.UseNpgsql(fixture.ConnectionString).UseSnakeCaseNamingConvention());
        return services.AddEfScheduledDelivery<OutboxInboxTestDbContext>(o => o.PollInterval = RelayPollInterval);
    }

    /// <summary>Counts the rows in <c>scheduled_messages</c>.</summary>
    /// <param name="fixture">The Postgres container.</param>
    public static async Task<int> ScheduledCountAsync(PostgresOutboxFixture fixture)
    {
        await using var context = fixture.NewContext();
        return await context.Set<ScheduledMessageEntity>().CountAsync();
    }

    /// <summary>Counts the rows in <c>dead_letter_messages</c>.</summary>
    /// <param name="fixture">The Postgres container.</param>
    public static async Task<int> DeadLetterRowCountAsync(PostgresOutboxFixture fixture)
    {
        await using var context = fixture.NewContext();
        return await context.Set<DeadLetterMessageEntity>().CountAsync();
    }

    /// <summary>Polls until the condition holds or the timeout passes.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>True when the condition held in time.</returns>
    public static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        => await WaitUntilAsync(() => Task.FromResult(condition()), timeout);

    /// <summary>Polls until the async condition holds or the timeout passes.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>True when the condition held in time.</returns>
    public static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!await condition())
        {
            if (cts.IsCancellationRequested)
                return false;

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        return true;
    }
}
