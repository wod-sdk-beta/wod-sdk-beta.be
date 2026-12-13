using System.Net;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Ai.Ollama;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Ai;

/// <summary>Every Ollama client is built from the factory's named client <c>ollama</c>, and that client carries the configured timeout.</summary>
public sealed class OllamaClientFactoryTests
{
    private const string ChatReply = """{"model":"llama3.2","created_at":"2024-05-01T00:00:00Z","message":{"role":"assistant","content":"hello"},"done":true,"done_reason":"stop"}""" + "\n";
    private const string EmbedReply = """{"model":"nomic-embed-text","embeddings":[[0.1,0.2,0.3]]}""";

    private static ServiceProvider Build(Action<IServiceCollection> register, HttpMessageHandler handler, Dictionary<string, string?>? settings = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build());
        register(services);
        services.AddHttpClient("ollama").ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task TheChatClientSendsItsRequestsThroughTheNamedOllamaClientOfTheFactory()
    {
        using var handler = new CapturingHandler(ChatReply, EmbedReply);
        await using var provider = Build(s => s.AddOllamaChatClient("http://ollama.test:11434", "llama3.2"), handler);
        using var failSafe = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var response = await provider.GetRequiredService<IChatClient>().GetResponseAsync("hi", cancellationToken: failSafe.Token);

        response.Text.Should().Be("hello");
        var request = handler.Requests.Should().ContainSingle().Which;
        request.Uri.Should().Be(new Uri("http://ollama.test:11434/api/chat"));
        request.Body.Should().Contain("llama3.2");
    }

    [Fact]
    public async Task TheEmbeddingGeneratorSendsItsRequestsThroughTheNamedOllamaClientOfTheFactory()
    {
        using var handler = new CapturingHandler(ChatReply, EmbedReply);
        await using var provider = Build(s => s.AddOllamaEmbeddingGenerator(new Uri("http://ollama.test:11434"), "nomic-embed-text"), handler);
        using var failSafe = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var embeddings = await provider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>().GenerateAsync(["text"], cancellationToken: failSafe.Token);

        embeddings.Should().ContainSingle().Which.Vector.Length.Should().Be(3);
        var request = handler.Requests.Should().ContainSingle().Which;
        request.Uri.Should().Be(new Uri("http://ollama.test:11434/api/embed"));
        request.Body.Should().Contain("nomic-embed-text");
    }

    [Fact]
    public async Task ChatAndEmbeddingsKeepTheEndpointEachWasRegisteredWith()
    {
        using var handler = new CapturingHandler(ChatReply, EmbedReply);
        await using var provider = Build(
            s => s.AddOllamaChatClient(new Uri("http://chat-host.test:11434"), "llama3.2").AddOllamaEmbeddingGenerator(new Uri("http://embed-host.test:11435"), "nomic-embed-text"),
            handler);
        using var failSafe = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await provider.GetRequiredService<IChatClient>().GetResponseAsync("hi", cancellationToken: failSafe.Token);
        await provider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>().GenerateAsync(["text"], cancellationToken: failSafe.Token);

        handler.Requests.Select(request => request.Uri.Authority).Should().Equal("chat-host.test:11434", "embed-host.test:11435");
    }

    [Fact]
    public async Task TheNamedClientTimesOutAfterFiveMinutesUnlessConfigured()
    {
        using var handler = new CapturingHandler(ChatReply, EmbedReply);
        await using var provider = Build(s => s.AddOllamaChatClient("http://ollama.test:11434", "llama3.2"), handler);

        provider.GetRequiredService<IHttpClientFactory>().CreateClient("ollama").Timeout.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData("chat")]
    [InlineData("embeddings")]
    public async Task TheConfiguredTimeoutEndsARequestThatNeverAnswers(string client)
    {
        using var handler = new CapturingHandler(ChatReply, EmbedReply) { Hang = true };
        await using var provider = Build(
            s => s.AddOllamaChatClient("http://ollama.test:11434", "llama3.2").AddOllamaEmbeddingGenerator(new Uri("http://ollama.test:11434"), "nomic-embed-text"),
            handler,
            new Dictionary<string, string?> { ["Ai:Ollama:Timeout"] = "00:00:00.300" });
        provider.GetRequiredService<IHttpClientFactory>().CreateClient("ollama").Timeout.Should().Be(TimeSpan.FromMilliseconds(300));
        using var failSafe = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var started = DateTime.UtcNow;

        var call = client == "chat"
            ? () => provider.GetRequiredService<IChatClient>().GetResponseAsync("hi", cancellationToken: failSafe.Token)
            : (Func<Task>)(() => provider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>().GenerateAsync(["text"], cancellationToken: failSafe.Token));

        await call.Should().ThrowAsync<OperationCanceledException>();
        failSafe.IsCancellationRequested.Should().BeFalse("the client timeout ended the call, not the test's own limit");
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(15));
        handler.Requests.Should().ContainSingle();
    }

    /// <summary>Answers canned Ollama replies (or hangs until cancelled) and records each request.</summary>
    private sealed class CapturingHandler(string chatReply, string embedReply) : HttpMessageHandler
    {
        private readonly List<(Uri Uri, string Body)> _requests = [];

        public bool Hang { get; init; }

        public IReadOnlyList<(Uri Uri, string Body)> Requests
        {
            get
            {
                lock (_requests)
                    return [.. _requests];
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_requests)
                _requests.Add((request.RequestUri!, body));

            if (Hang)
                await Task.Delay(Timeout.Infinite, cancellationToken);

            var chat = request.RequestUri!.AbsolutePath.EndsWith("/chat", StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(chat ? chatReply : embedReply, Encoding.UTF8, chat ? "application/x-ndjson" : "application/json"),
            };
        }
    }
}
