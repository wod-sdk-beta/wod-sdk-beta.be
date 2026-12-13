using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Web.Quotas;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Quotas;

/// <summary>A refund returns units to the window they were consumed in, whatever the clock says by then.</summary>
public sealed class QuotaRefundTests
{
    [Fact]
    public async Task Refund_ShouldHitTheConsumedWindow_AfterARollover()
    {
        var (time, repository, provider) = Start();
        await using var _ = provider;
        var quotas = provider.GetRequiredService<IQuotaService>();

        var consumed = await quotas.TryConsumeAsync("conversions", "user:1");
        time.Advance(TimeSpan.FromMinutes(2));
        await quotas.TryConsumeAsync("conversions", "user:1");

        await quotas.RefundAsync(consumed);

        consumed.WindowStart.Should().Be(new DateTimeOffset(2026, 9, 28, 0, 0, 0, TimeSpan.Zero));
        repository.Incremented.Should().HaveCount(2).And.OnlyHaveUniqueItems("the two consumptions fell in two windows");
        repository.Decremented.Should().Equal(repository.Incremented[0]);
        (await repository.GetAsync(repository.Incremented[0])).Should().Be(0, "the unit went back to the day it was used");
        (await quotas.GetUsageAsync("conversions", "user:1")).Used.Should().Be(1, "the new day keeps its own unit");
    }

    [Fact]
    public async Task Refund_ShouldHitTheCurrentWindow_ForTheSubjectOverload()
    {
        var (time, repository, provider) = Start();
        await using var _ = provider;
        var quotas = provider.GetRequiredService<IQuotaService>();

        await quotas.TryConsumeAsync("conversions", "user:1");
        time.Advance(TimeSpan.FromMinutes(2));
        await quotas.TryConsumeAsync("conversions", "user:1");

        await quotas.RefundAsync("conversions", "user:1");

        repository.Incremented.Should().HaveCount(2).And.OnlyHaveUniqueItems("the two consumptions fell in two windows");
        repository.Decremented.Should().Equal([repository.Incremented[1]], "the overload without a result refunds the window that is current now");
        (await repository.GetAsync(repository.Incremented[0])).Should().Be(1, "the day before keeps its unit");
        (await repository.GetAsync(repository.Incremented[1])).Should().Be(0);
    }

    /// <summary>A daily quota of five, read from the clock one minute before midnight.</summary>
    private static (FakeTimeProvider Time, RecordingRepository Repository, ServiceProvider Provider) Start()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 9, 28, 23, 59, 0, TimeSpan.Zero));
        var repository = new RecordingRepository(new InMemoryQuotaRepository(time));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Quotas:Enabled"] = "true",
            ["Quotas:Definitions:conversions:Period"] = "Day",
            ["Quotas:Definitions:conversions:Limit"] = "5",
        }).Build());
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<IQuotaRepository>(repository);
        services.AddQuotas();
        return (time, repository, services.BuildServiceProvider());
    }

    /// <summary>Delegates to a real store and keeps the counter keys it was asked to change.</summary>
    private sealed class RecordingRepository(IQuotaRepository inner) : IQuotaRepository
    {
        public List<string> Incremented { get; } = [];

        public List<string> Decremented { get; } = [];

        public Task<long?> TryIncrementAsync(string key, long amount, long? limit, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default)
        {
            Incremented.Add(key);
            return inner.TryIncrementAsync(key, amount, limit, expiresAt, cancellationToken);
        }

        public Task DecrementAsync(string key, long amount, CancellationToken cancellationToken = default)
        {
            Decremented.Add(key);
            return inner.DecrementAsync(key, amount, cancellationToken);
        }

        public Task<long> GetAsync(string key, CancellationToken cancellationToken = default) => inner.GetAsync(key, cancellationToken);
    }
}
