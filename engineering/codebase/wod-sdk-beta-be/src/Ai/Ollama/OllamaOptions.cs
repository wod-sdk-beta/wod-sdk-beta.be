namespace WoD.Sdk.Beta.Be.Ai.Ollama;

/// <summary>
/// Ollama settings, bound from the <c>Ai:Ollama</c> configuration section. The section also sets the timeout of every
/// Ollama client, including the ones registered with an explicit endpoint and model.
/// </summary>
public sealed record OllamaOptions
{
    /// <summary>The configuration section the record binds to.</summary>
    public const string SectionPath = "Ai:Ollama";

    /// <summary>The name of the <see cref="HttpClient"/> every Ollama client is built from (<c>IHttpClientFactory.CreateClient("ollama")</c>).</summary>
    public const string HttpClientName = "ollama";

    /// <summary>Gets or sets the Ollama server endpoint (for example <c>http://localhost:11434</c>). Required by the options overloads.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>Gets or sets the chat model tag (for example <c>llama3.2</c>). Required by the options overload of <c>AddOllamaChatClient</c>.</summary>
    public string? ChatModel { get; set; }

    /// <summary>Gets or sets the embedding model tag (for example <c>nomic-embed-text</c>). Required by the options overload of <c>AddOllamaEmbeddingGenerator</c>.</summary>
    public string? EmbeddingModel { get; set; }

    /// <summary>Gets or sets how long one request may take. Default 5 minutes; above zero and at most about 24 days.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(5);
}
