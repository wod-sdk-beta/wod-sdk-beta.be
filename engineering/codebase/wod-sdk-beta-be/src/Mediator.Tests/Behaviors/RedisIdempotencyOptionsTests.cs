using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Idempotency.Redis;
using Xunit;

namespace WoD.Sdk.Beta.Be.Mediator.Tests.Behaviors;

/// <summary>
/// <see cref="RedisIdempotencyOptions"/> binding from host configuration; no Redis container, the connection is never opened.
/// </summary>
public sealed class RedisIdempotencyOptionsTests
{
    [Fact]
    public void RedisIdempotencyOptions_ShouldBindFromTheIdempotencyRedisSection()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Idempotency:Redis:ConnectionString"] = "redis.internal:6380",
                ["Idempotency:Redis:KeyPrefix"] = "orders:",
                ["Idempotency:Redis:PendingLease"] = "00:00:42",
            })
            .Build();
        using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddRedisIdempotencyRepository()
            .BuildServiceProvider();

        var options = provider.GetRequiredService<RedisIdempotencyOptions>();

        options.ConnectionString.Should().Be("redis.internal:6380");
        options.KeyPrefix.Should().Be("orders:");
        options.PendingLease.Should().Be(TimeSpan.FromSeconds(42));
    }
}
