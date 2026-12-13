# Ai

*LLM chat + embeddings on the `Microsoft.Extensions.AI` seam, one uniform pipeline across provider brokers, plus token counting for cost/budget.*

Namespace root: `WoD.Sdk.Beta.Be.Ai`. `IChatClient` / `IEmbeddingGenerator` are the M.E.AI abstractions; the SDK adds conventional middleware + per-provider registration.

## Surface (wave 1)

| Folder | Surface | Role |
|---|---|---|
| `Core/` | `ChatExtensions.Apply`, `AiPipelineOptions` | Uniform pipeline (function-invocation + OpenTelemetry) every broker terminates with |
| `Ollama/` | `AddOllamaChatClient(endpoint, model)`, `AddOllamaEmbeddingGenerator(endpoint, model)`, the same two bound from `Ai:Ollama` (`OllamaOptions`) | Local models via the Ollama server |
| `Tokenizers/` | `AddTiktokenTokenCounter(model)`, `ITokenCounter` | tiktoken token counting for prompt-budget / cost (`o200k_base`, `cl100k_base`) |
| `Mcp/` | `AddStatelessMcpServer`, `MapAuthenticatedMcp` | Explicit authenticated HTTP hosting for product tools |

## Quickstart

```csharp
builder.Services
    .AddOllamaChatClient("http://localhost:11434", "llama3.2")   // registers IChatClient (pipeline-wrapped)
    .AddOllamaEmbeddingGenerator(new Uri("http://localhost:11434"), "nomic-embed-text")
    .AddTiktokenTokenCounter("gpt-4o");

public sealed class Assistant(IChatClient chat, ITokenCounter tokens)
{
    public Task<ChatResponse> AskAsync(string prompt, CancellationToken ct)
    {
        _ = tokens.Count(prompt);                       // budget check
        return chat.GetResponseAsync(prompt, cancellationToken: ct);
    }
}
```

### Ollama from configuration

```csharp
builder.Services.AddOllamaChatClient().AddOllamaEmbeddingGenerator();   // read the Ai:Ollama section
```

```jsonc
"Ai": { "Ollama": { "Endpoint": "http://localhost:11434", "ChatModel": "llama3.2", "EmbeddingModel": "nomic-embed-text", "Timeout": "00:05:00" } }
```

| Key | Default | Rule |
|---|---|---|
| `Endpoint` | none | required by the options overloads; absolute `http`/`https` URI |
| `ChatModel` | none | required by `AddOllamaChatClient()` |
| `EmbeddingModel` | none | required by `AddOllamaEmbeddingGenerator()` |
| `Timeout` | 5 minutes | above zero, at most about 24 days; applies to every Ollama client, including the endpoint-and-model overloads |

The options are validated with `ValidateOnStart`: a missing endpoint, a missing model or a bad timeout fails the host at start with a
message that names the key. Code can fill the options (`AddOllamaChatClient(o => o.Endpoint = ...)`); the section is applied after it, as for
every SDK module.

**Every Ollama client comes from the named `HttpClient` `ollama`** (`IHttpClientFactory.CreateClient("ollama")`, `OllamaOptions.HttpClientName`),
so the host can chain handlers: `services.AddHttpClient("ollama").AddStandardResilienceHandler()`. The chat client and the embedding generator
each take their own `HttpClient` from the factory, sharing its pooled handler; the endpoint of `AddOllamaChatClient(endpoint, model)` /
`AddOllamaEmbeddingGenerator(endpoint, model)` is set on that client, so each keeps the endpoint it was registered with. The endpoint-and-model
overloads keep their signatures (Sift calls `AddOllamaChatClient(endpoint, model)`).

### Token counting

`AddTiktokenTokenCounter("gpt-4o")` (`o200k_base`) or `("gpt-4")` (`cl100k_base`); the vocabularies come from
`Microsoft.ML.Tokenizers.Data.O200kBase` and `.Cl100kBase` (`0.22.0`, matching `Microsoft.ML.Tokenizers`). The tokenizer is built when
`ITokenCounter` is first resolved, so a model name with no encoding fails there with a message that names the model, not while the services are
registered. Other encodings (`p50k_base`, `r50k_base`) need their own `Microsoft.ML.Tokenizers.Data.*` package. One container holds one
counter: registering the same model again changes nothing, a different model throws `InvalidOperationException` naming both.

Tests: `Web.Tests/Ai/` (`OllamaClientFactoryTests`, `OllamaOptionsTests`, `TiktokenTokenCounterTests`) and `Web.Tests/Mcp/AiRegistrationTests.cs`.

Every broker wraps its raw client with the SDK pipeline (`ChatExtensions.Apply`) so tool-calling and OTel are on by default (toggle via `AiPipelineOptions`).

## Provider status

| Provider | Status |
|---|---|
| **Ollama** (local) | shipped (wave 1) |
| Tokenizers (tiktoken) | shipped (wave 1) |
| **Anthropic · OpenAI · Azure OpenAI** | provider registrations pending; the shared stack uses the `GetResponseAsync` API |
| MCP | stateless authenticated HTTP host implemented; publication and broader vector completeness pending |
| Gemini · Bedrock · Llama · Semantic Kernel · vector stores | roadmap |

## Version note

`Microsoft.Extensions.AI 10.8.3`, OllamaSharp `5.5.0` and MCP `2.2.0` share the current AI abstractions.
`ChatExtensions.Apply` takes a builder that already owns its inner client and calls `Build()`;
the preview overload accepting a separate `innerClient` is removed.
