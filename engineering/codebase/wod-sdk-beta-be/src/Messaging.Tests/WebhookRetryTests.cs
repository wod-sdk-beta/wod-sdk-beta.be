using System.Globalization;
using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging.Webhooks;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>Outbound webhook retry classification: 429 and 408 and 5xx retry, other 4xx drop, and <c>Retry-After</c> sets the wait up to the cap.</summary>
public sealed class WebhookRetryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(429)]
    [InlineData(408)]
    [InlineData(503)]
    public async Task Delivery_ShouldRetry_WhenTheStatusIsTransient(int status)
    {
        var handler = new ScriptedHandler(Response(status), Response(200));
        await using var provider = Build(handler, new RecordingTime(Now));

        await provider.GetRequiredService<IWebhookPublisher>().PublishAsync("order.created", "{}"u8.ToArray());

        handler.Calls.Should().Be(2);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(410)]
    public async Task Delivery_ShouldDrop_WhenTheStatusIsPermanent(int status)
    {
        var handler = new ScriptedHandler(Response(status), Response(200));
        await using var provider = Build(handler, new RecordingTime(Now));

        await provider.GetRequiredService<IWebhookPublisher>().PublishAsync("order.created", "{}"u8.ToArray());

        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Delivery_ShouldWaitRetryAfterSeconds_WhenTheServerRateLimits()
    {
        var time = new RecordingTime(Now);
        var handler = new ScriptedHandler(Response(429, retryAfter: "7"), Response(200));
        await using var provider = Build(handler, time);

        await provider.GetRequiredService<IWebhookPublisher>().PublishAsync("order.created", "{}"u8.ToArray());

        time.Waits.Should().Equal(TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task Delivery_ShouldWaitUntilTheRetryAfterDate_WhenTheServerRateLimits()
    {
        var time = new RecordingTime(Now);
        var handler = new ScriptedHandler(Response(429, retryAfter: Now.AddSeconds(5).ToString("R", CultureInfo.InvariantCulture)), Response(200));
        await using var provider = Build(handler, time);

        await provider.GetRequiredService<IWebhookPublisher>().PublishAsync("order.created", "{}"u8.ToArray());

        time.Waits.Should().Equal(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Delivery_ShouldCapTheRetryAfterWait_AtTheMaxRetryDelay()
    {
        var time = new RecordingTime(Now);
        var handler = new ScriptedHandler(Response(429, retryAfter: "3600"), Response(200));
        await using var provider = Build(handler, time);

        await provider.GetRequiredService<IWebhookPublisher>().PublishAsync("order.created", "{}"u8.ToArray());

        time.Waits.Should().Equal(TimeSpan.FromSeconds(10)); // WebhookOptions.MaxRetryDelay caps a server's wait
    }

    [Fact]
    public async Task Delivery_ShouldBackOffNormally_WhenRetryAfterIsPastOrUnreadable()
    {
        var time = new RecordingTime(Now);
        var handler = new ScriptedHandler(
            Response(429, retryAfter: Now.AddSeconds(-30).ToString("R", CultureInfo.InvariantCulture)),
            Response(429, retryAfter: "soon"),
            Response(200));
        await using var provider = Build(handler, time, maxAttempts: 3);

        await provider.GetRequiredService<IWebhookPublisher>().PublishAsync("order.created", "{}"u8.ToArray());

        handler.Calls.Should().Be(3);
        time.Waits.Should().HaveCount(2).And.OnlyContain(wait => wait <= TimeSpan.FromSeconds(1), "the backoff base is 2 ms, so each jittered wait stays over the 1 ms Task.Delay truncates to zero");
    }

    [Fact]
    public async Task Delivery_ShouldStop_WhenRateLimitedUntilTheAttemptsRunOut()
    {
        var handler = new ScriptedHandler(Response(429, retryAfter: "1"), Response(429, retryAfter: "1"), Response(429, retryAfter: "1"), Response(200));
        await using var provider = Build(handler, new RecordingTime(Now), maxAttempts: 3);

        await provider.GetRequiredService<IWebhookPublisher>().PublishAsync("order.created", "{}"u8.ToArray());

        handler.Calls.Should().Be(3);
    }

    private static HttpResponseMessage Response(int status, string? retryAfter = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        if (retryAfter is not null)
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);

        return response;
    }

    private static ServiceProvider Build(ScriptedHandler handler, TimeProvider time, int maxAttempts = 2)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(time);
        services.AddWebhooks(options =>
        {
            options.MaxAttempts = maxAttempts;
            options.BaseRetryDelay = TimeSpan.FromMilliseconds(2);
            options.MaxRetryDelay = TimeSpan.FromSeconds(10);
            options.Subscriptions.Add(new WebhookSubscription { Url = new Uri("https://example.test/hooks"), Secret = "shh-secret" });
        });
        services.AddHttpClient(WebhookDefaultConstants.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    /// <summary>Answers each request with the next scripted response.</summary>
    private sealed class ScriptedHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responses[Interlocked.Increment(ref _calls) - 1]);
    }

    /// <summary>A fixed clock whose timers fire at once and record the wait they were asked for.</summary>
    private sealed class RecordingTime(DateTimeOffset now) : TimeProvider
    {
        public List<TimeSpan> Waits { get; } = [];

        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (Waits)
                Waits.Add(dueTime);

            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
