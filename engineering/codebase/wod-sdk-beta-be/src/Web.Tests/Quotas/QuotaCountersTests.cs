using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Web.Quotas;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Quotas;

/// <summary>The in-memory quota counters: expired counters of keys nobody touches again are swept, at most once a minute.</summary>
public sealed class QuotaCountersTests
{
    private static readonly DateTimeOffset Start = new(2026, 9, 28, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InMemoryQuota_ShouldDropExpiredCountersOfKeysNeverTouchedAgain()
    {
        var time = new FakeTimeProvider(Start);
        var repository = new InMemoryQuotaRepository(time);
        for (var key = 0; key < 10_000; key++)
            await repository.TryIncrementAsync($"quota:{key}", 1, null, Start.AddHours(1));

        repository.CounterCount.Should().Be(10_000);

        time.Advance(TimeSpan.FromHours(2));
        await repository.TryIncrementAsync("quota:fresh", 1, null, time.GetUtcNow().AddHours(1));

        repository.CounterCount.Should().Be(1, "the one write found the table past 1,024 counters and swept the expired ones");
    }

    [Fact]
    public async Task InMemoryQuota_ShouldSweepAtMostOncePerMinute()
    {
        var time = new FakeTimeProvider(Start);
        var repository = new InMemoryQuotaRepository(time);
        for (var key = 0; key < 2_000; key++)
            await repository.TryIncrementAsync($"quota:{key}", 1, null, Start.AddSeconds(10));

        time.Advance(TimeSpan.FromSeconds(30));
        await repository.TryIncrementAsync("quota:a", 1, null, time.GetUtcNow().AddHours(1));
        repository.CounterCount.Should().Be(2_001, "the last sweep ran 30 seconds ago, so this write leaves the expired counters");

        time.Advance(TimeSpan.FromSeconds(31));
        await repository.TryIncrementAsync("quota:b", 1, null, time.GetUtcNow().AddHours(1));
        repository.CounterCount.Should().Be(2, "a minute passed, so the next write sweeps");
    }

    [Fact]
    public async Task InMemoryQuota_ShouldNotSweep_WhileTheTableIsSmall()
    {
        var time = new FakeTimeProvider(Start);
        var repository = new InMemoryQuotaRepository(time);
        for (var key = 0; key < 100; key++)
            await repository.TryIncrementAsync($"quota:{key}", 1, null, Start.AddSeconds(10));

        time.Advance(TimeSpan.FromHours(1));
        await repository.TryIncrementAsync("quota:a", 1, null, time.GetUtcNow().AddHours(1));

        repository.CounterCount.Should().Be(101, "a table of 1,024 counters or fewer is never swept");
    }
}
