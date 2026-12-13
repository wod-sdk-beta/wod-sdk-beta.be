using System.Collections.Concurrent;
using System.Globalization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;
using WoD.Sdk.Beta.Be.Observability.Logging;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Logging;

/// <summary>The conventional Serilog host wiring: a request reaches the registered sinks once.</summary>
[Collection(StartupFailureReporterCollection.Name)]
public sealed class UseSerilogConventionalTests
{
    [Fact]
    public async Task UseSerilogConventional_ShouldWriteOneRequestLog()
    {
        var sink = new CollectingSink();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Host.UseSerilogConventional();
        builder.Services.AddSingleton<ILogEventSink>(sink);
        await using var app = builder.Build();
        app.MapGet("/ping", () => Results.Ok());
        await app.StartAsync();
        using var client = app.GetTestClient();

        (await client.GetAsync("/ping")).EnsureSuccessStatusCode();
        await app.StopAsync();

        var finished = sink.Events
            .Where(logEvent => logEvent.RenderMessage(CultureInfo.InvariantCulture).StartsWith("Request finished", StringComparison.Ordinal))
            .ToList();
        finished.Should().ContainSingle("one request is one completion line, not one per provider");
        finished[0].TraceId.Should().NotBeNull("the line joins the request's trace");
    }

    private sealed class CollectingSink : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();

        public IReadOnlyCollection<LogEvent> Events => _events;

        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
    }
}
