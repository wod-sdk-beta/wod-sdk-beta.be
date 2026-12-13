using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OllamaSharp;
using WoD.Sdk.Beta.Be.Ai.Core;
using WoD.Sdk.Beta.Be.Foundation.Options;

namespace WoD.Sdk.Beta.Be.Ai.Ollama;

/// <summary>
/// Registers an Ollama-backed <c>IChatClient</c>/<c>IEmbeddingGenerator</c> — local models via the Ollama server. Every client is
/// built from the named <see cref="HttpClient"/> <c>ollama</c> through <see cref="IHttpClientFactory"/>, so a host can chain
/// handlers on <c>AddHttpClient("ollama")</c> (resilience, outbound safety); the timeout comes from <c>Ai:Ollama:Timeout</c>
/// (default 5 minutes). The endpoint-and-model overloads and the options overloads can be mixed.
/// </summary>
public static class OllamaChatClientServiceCollectionExtensions
{
    /// <summary>Registers an <see cref="IChatClient"/> backed by a local Ollama model, wrapped in the SDK pipeline.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="endpoint">The Ollama server endpoint (e.g. <c>http://localhost:11434</c>).</param>
    /// <param name="model">The default model tag (e.g. <c>llama3.2</c>).</param>
    /// <param name="configure">Optional pipeline overrides (function invocation, telemetry).</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddOllamaChatClient(this IServiceCollection services, Uri endpoint, string model, Action<AiPipelineOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        var pipeline = new AiPipelineOptions();
        configure?.Invoke(pipeline);

        AddOllamaClient(services, configureOptions: null);
        services.AddChatClient(provider => new ChatClientBuilder(CreateApiClient(provider, endpoint, model)).Apply(pipeline));
        return services;
    }

    /// <summary>Registers an Ollama <see cref="IChatClient"/> from a string endpoint.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="endpoint">The Ollama server endpoint URL.</param>
    /// <param name="model">The default model tag.</param>
    /// <param name="configure">Optional pipeline overrides.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddOllamaChatClient(this IServiceCollection services, string endpoint, string model, Action<AiPipelineOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        return services.AddOllamaChatClient(new Uri(endpoint), model, configure);
    }

    /// <summary>
    /// Registers an <see cref="IChatClient"/> backed by the Ollama server named in the <c>Ai:Ollama</c> section
    /// (<see cref="OllamaOptions.Endpoint"/> and <see cref="OllamaOptions.ChatModel"/>), wrapped in the SDK pipeline.
    /// A missing or malformed endpoint, a missing chat model or a bad timeout fails the host at start.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configureOptions">Code configuration of the options; the configuration section is applied after it.</param>
    /// <param name="configurePipeline">Optional pipeline overrides (function invocation, telemetry).</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddOllamaChatClient(this IServiceCollection services, Action<OllamaOptions>? configureOptions = null, Action<AiPipelineOptions>? configurePipeline = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var pipeline = new AiPipelineOptions();
        configurePipeline?.Invoke(pipeline);

        AddOllamaClient(services, configureOptions);
        services.AddOptions<OllamaOptions>()
            .Validate(options => IsHttpEndpoint(options.Endpoint), $"{OllamaOptions.SectionPath}:{nameof(OllamaOptions.Endpoint)} must be an absolute http or https URI.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ChatModel), $"{OllamaOptions.SectionPath}:{nameof(OllamaOptions.ChatModel)} must name the chat model.")
            .ValidateOnStart();
        services.AddChatClient(provider =>
        {
            var options = provider.GetRequiredService<IOptions<OllamaOptions>>().Value;
            return new ChatClientBuilder(CreateApiClient(provider, options.Endpoint!, options.ChatModel!)).Apply(pipeline);
        });
        return services;
    }

    /// <summary>Registers an <see cref="IEmbeddingGenerator{TInput,TEmbedding}"/> backed by a local Ollama embedding model.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="endpoint">The Ollama server endpoint.</param>
    /// <param name="model">The embedding model tag (e.g. <c>nomic-embed-text</c>).</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddOllamaEmbeddingGenerator(this IServiceCollection services, Uri endpoint, string model)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        AddOllamaClient(services, configureOptions: null);
        services.AddEmbeddingGenerator<string, Embedding<float>>(provider => CreateApiClient(provider, endpoint, model));
        return services;
    }

    /// <summary>
    /// Registers an <see cref="IEmbeddingGenerator{TInput,TEmbedding}"/> backed by the Ollama server named in the <c>Ai:Ollama</c>
    /// section (<see cref="OllamaOptions.Endpoint"/> and <see cref="OllamaOptions.EmbeddingModel"/>). A missing or malformed
    /// endpoint, a missing embedding model or a bad timeout fails the host at start.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configureOptions">Code configuration of the options; the configuration section is applied after it.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddOllamaEmbeddingGenerator(this IServiceCollection services, Action<OllamaOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddOllamaClient(services, configureOptions);
        services.AddOptions<OllamaOptions>()
            .Validate(options => IsHttpEndpoint(options.Endpoint), $"{OllamaOptions.SectionPath}:{nameof(OllamaOptions.Endpoint)} must be an absolute http or https URI.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.EmbeddingModel), $"{OllamaOptions.SectionPath}:{nameof(OllamaOptions.EmbeddingModel)} must name the embedding model.")
            .ValidateOnStart();
        services.AddEmbeddingGenerator<string, Embedding<float>>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<OllamaOptions>>().Value;
            return CreateApiClient(provider, options.Endpoint!, options.EmbeddingModel!);
        });
        return services;
    }

    private static void AddOllamaClient(IServiceCollection services, Action<OllamaOptions>? configureOptions)
    {
        services.AddModuleOptions<OllamaOptions>(
            OllamaOptions.SectionPath,
            configureOptions,
            builder => builder.Validate(
                options => options.Timeout > TimeSpan.Zero && options.Timeout <= TimeSpan.FromMilliseconds(int.MaxValue),
                $"{OllamaOptions.SectionPath}:{nameof(OllamaOptions.Timeout)} must be above zero and at most {TimeSpan.FromMilliseconds(int.MaxValue)} (the HttpClient limit)."));

        if (services.Any(descriptor => descriptor.ServiceType == typeof(OllamaHttpClientMarker)))
            return;

        services.AddSingleton<OllamaHttpClientMarker>();
        services.AddHttpClient(OllamaOptions.HttpClientName).ConfigureHttpClient((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<OllamaOptions>>().Value;
            client.Timeout = options.Timeout;
            if (options.Endpoint is not null)
                client.BaseAddress = options.Endpoint;
        });
    }

    private static OllamaApiClient CreateApiClient(IServiceProvider provider, Uri endpoint, string model)
    {
        var http = provider.GetRequiredService<IHttpClientFactory>().CreateClient(OllamaOptions.HttpClientName);
        http.BaseAddress = endpoint;
        return new OllamaApiClient(http, model);
    }

    private static bool IsHttpEndpoint(Uri? endpoint)
        => endpoint is { IsAbsoluteUri: true } && (endpoint.Scheme == Uri.UriSchemeHttp || endpoint.Scheme == Uri.UriSchemeHttps);

    private sealed class OllamaHttpClientMarker;
}
