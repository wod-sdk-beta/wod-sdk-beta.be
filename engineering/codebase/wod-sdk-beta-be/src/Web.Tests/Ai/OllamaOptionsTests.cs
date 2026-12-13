using System.Net;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Ai.Ollama;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Ai;

/// <summary>The <c>Ai:Ollama</c> options overloads: bound from configuration, validated when the host starts.</summary>
public sealed class OllamaOptionsTests
{
    private static IHost Build(Action<IServiceCollection> register, Dictionary<string, string?>? settings = null, HttpMessageHandler? handler = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddLogging();
        builder.Configuration.AddInMemoryCollection(settings ?? []);
        register(builder.Services);
        if (handler is not null)
            builder.Services.AddHttpClient("ollama").ConfigurePrimaryHttpMessageHandler(() => handler);
        return builder.Build();
    }

    private static Dictionary<string, string?> Section(params (string Key, string? Value)[] pairs)
        => pairs.ToDictionary(pair => $"Ai:Ollama:{pair.Key}", pair => pair.Value);

    [Fact]
    public async Task TheOptionsOverloadsReadEndpointModelsAndTimeoutFromTheSection()
    {
        using var handler = new StubHandler();
        using var host = Build(
            services => services.AddOllamaChatClient().AddOllamaEmbeddingGenerator(),
            Section(("Endpoint", "http://ollama.test:11434"), ("ChatModel", "llama3.2"), ("EmbeddingModel", "nomic-embed-text"), ("Timeout", "00:02:30")),
            handler);
        await host.StartAsync();
        using var failSafe = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await host.Services.GetRequiredService<IChatClient>().GetResponseAsync("hi", cancellationToken: failSafe.Token);
        await host.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>().GenerateAsync(["text"], cancellationToken: failSafe.Token);

        handler.Requests.Should().HaveCount(2);
        handler.Requests[0].Uri.Should().Be(new Uri("http://ollama.test:11434/api/chat"));
        handler.Requests[0].Body.Should().Contain("llama3.2");
        handler.Requests[1].Uri.Should().Be(new Uri("http://ollama.test:11434/api/embed"));
        handler.Requests[1].Body.Should().Contain("nomic-embed-text");
        var named = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("ollama");
        named.Timeout.Should().Be(TimeSpan.FromSeconds(150));
        named.BaseAddress.Should().Be(new Uri("http://ollama.test:11434"));
        await host.StopAsync();
    }

    [Fact]
    public async Task CodeConfigurationFillsTheOptionsAndTheSectionWinsOverIt()
    {
        using var handler = new StubHandler();
        using var host = Build(
            services => services.AddOllamaChatClient(options =>
            {
                options.Endpoint = new Uri("http://from-code.test:11434");
                options.ChatModel = "from-code";
            }),
            Section(("ChatModel", "from-section")),
            handler);
        await host.StartAsync();
        using var failSafe = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await host.Services.GetRequiredService<IChatClient>().GetResponseAsync("hi", cancellationToken: failSafe.Token);

        handler.Requests.Should().ContainSingle().Which.Uri.Should().Be(new Uri("http://from-code.test:11434/api/chat"));
        handler.Requests[0].Body.Should().Contain("from-section").And.NotContain("from-code");
        await host.StopAsync();
    }

    [Fact]
    public async Task AMissingEndpointFailsTheHostAtStart()
    {
        using var host = Build(services => services.AddOllamaChatClient(), Section(("ChatModel", "llama3.2")));

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("Ai:Ollama:Endpoint");
    }

    [Fact]
    public async Task AMissingEmbeddingModelFailsTheHostAtStart()
    {
        using var host = Build(services => services.AddOllamaEmbeddingGenerator(), Section(("Endpoint", "http://ollama.test:11434")));

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("Ai:Ollama:EmbeddingModel");
    }

    [Theory]
    [InlineData("Endpoint", "ftp://ollama.test", "Ai:Ollama:Endpoint")]
    [InlineData("Endpoint", "not a uri", "Ai:Ollama:Endpoint")]
    [InlineData("ChatModel", " ", "Ai:Ollama:ChatModel")]
    [InlineData("Timeout", "00:00:00", "Ai:Ollama:Timeout")]
    [InlineData("Timeout", "-00:00:01", "Ai:Ollama:Timeout")]
    public async Task ABadValueInTheSectionFailsTheHostAtStartAndNamesTheKey(string key, string value, string named)
    {
        var settings = Section(("Endpoint", "http://ollama.test:11434"), ("ChatModel", "llama3.2"));
        settings[$"Ai:Ollama:{key}"] = value;
        using var host = Build(services => services.AddOllamaChatClient(), settings);

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<Exception>()).Which.Message.Should().Contain(named);
    }

    [Fact]
    public async Task TheEndpointAndModelOverloadsStartWithoutASectionAndAnUnusableTimeoutStillFailsThem()
    {
        using var plain = Build(services => services.AddOllamaChatClient("http://ollama.test:11434", "llama3.2"));
        await plain.StartAsync();
        await plain.StopAsync();

        using var bad = Build(services => services.AddOllamaChatClient("http://ollama.test:11434", "llama3.2"), Section(("Timeout", "00:00:00")));
        var start = () => bad.StartAsync();
        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("Ai:Ollama:Timeout");
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly List<(Uri Uri, string Body)> _requests = [];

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

            var chat = request.RequestUri!.AbsolutePath.EndsWith("/chat", StringComparison.Ordinal);
            var reply = chat
                ? """{"model":"m","created_at":"2024-05-01T00:00:00Z","message":{"role":"assistant","content":"hello"},"done":true,"done_reason":"stop"}""" + "\n"
                : """{"model":"m","embeddings":[[0.1,0.2,0.3]]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, chat ? "application/x-ndjson" : "application/json") };
        }
    }
}
