using System.Net;
using System.Net.WebSockets;
using System.Text;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WoD.Sdk.Beta.Be.Realtime.WebSockets;

namespace WoD.Sdk.Beta.Be.Web.Tests.Realtime;

/// <summary>The accept helper over a real pipeline (TestServer): the upgrade gate, the handler contract and the closing handshake.</summary>
public sealed class WebSocketAcceptTests
{
    [Fact]
    public async Task Accept_ShouldAnswer400AndNotCallTheHandler_ForAPlainHttpRequest()
    {
        var handler = new RecordingHandler();
        await using var app = await StartAsync(handler);

        using var response = await app.GetTestClient().GetAsync("/ws");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Accept_ShouldHandOverAnOpenSocketAndTheHttpContext_AndEchoTextBothWays()
    {
        var handler = new RecordingHandler { Echo = true };
        await using var app = await StartAsync(handler);
        using var client = await ConnectAsync(app);

        await client.SendAsync(Encoding.UTF8.GetBytes("ping"), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
        var reply = await ReceiveTextAsync(client);
        await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        await handler.Finished.Task.WaitAsync(TimeSpan.FromSeconds(10));

        reply.Should().Be("echo:ping");
        handler.Calls.Should().Be(1);
        handler.SawPath.Should().Be("/ws");
    }

    [Fact]
    public async Task Accept_ShouldCloseNormallyWhenTheHandlerReturnsWithTheSocketStillOpen()
    {
        var handler = new RecordingHandler();
        await using var app = await StartAsync(handler);
        using var client = await ConnectAsync(app);

        var buffer = new byte[16];
        var closing = await client.ReceiveAsync(buffer, CancellationToken.None);

        closing.MessageType.Should().Be(WebSocketMessageType.Close);
        closing.CloseStatus.Should().Be(WebSocketCloseStatus.NormalClosure);
        closing.CloseStatusDescription.Should().Be("closing");
    }

    [Fact]
    public async Task Accept_ShouldRefuseANullContextOrHandler()
    {
        var context = new DefaultHttpContext();

        await context.Invoking(c => c.AcceptWebSocketAsync(null!)).Should().ThrowAsync<ArgumentNullException>();
        Func<Task> noContext = () => WebSocketAcceptExtensions.AcceptWebSocketAsync(null!, new RecordingHandler());
        await noContext.Should().ThrowAsync<ArgumentNullException>();
    }

    private static async Task<WebApplication> StartAsync(IWebSocketConnectionHandler handler)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.UseWebSockets();
        app.Map("/ws", branch => branch.Run(async context => await context.AcceptWebSocketAsync(handler)));
        await app.StartAsync();
        return app;
    }

    private static async Task<WebSocket> ConnectAsync(WebApplication app)
        => await app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/ws"), CancellationToken.None);

    private static async Task<string> ReceiveTextAsync(WebSocket client)
    {
        var buffer = new byte[256];
        var result = await client.ReceiveAsync(buffer, CancellationToken.None);
        return Encoding.UTF8.GetString(buffer, 0, result.Count);
    }

    private sealed class RecordingHandler : IWebSocketConnectionHandler
    {
        public int Calls { get; private set; }

        public bool Echo { get; init; }

        public string? SawPath { get; private set; }

        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task HandleAsync(WebSocket socket, HttpContext httpContext, CancellationToken cancellationToken)
        {
            Calls++;
            SawPath = httpContext.Request.PathBase.Add(httpContext.Request.Path).Value;
            try
            {
                if (Echo)
                {
                    await foreach (var text in socket.ReceiveTextMessagesAsync(cancellationToken: cancellationToken))
                        await socket.SendAsync(Encoding.UTF8.GetBytes("echo:" + text), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
                }
            }
            finally
            {
                Finished.TrySetResult();
            }
        }
    }
}
