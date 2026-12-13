using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace WoD.Sdk.Beta.Be.Ai.Tokenizers;

/// <summary>Registers a model-aware <see cref="ITokenCounter"/> for prompt-budget and cost estimation.</summary>
public static class TokenizerServiceCollectionExtensions
{
    /// <summary>
    /// Registers an <see cref="ITokenCounter"/> using the tiktoken tokenizer for the given model
    /// (e.g. <c>gpt-4o</c> on <c>o200k_base</c>, <c>gpt-4</c> on <c>cl100k_base</c>), as a singleton. The tokenizer is built
    /// when the counter is first resolved, so a model name with no encoding fails there with a message that names it,
    /// not while the services are being registered. Registering the same model again changes nothing; registering a
    /// different model is refused, because one container holds one <see cref="ITokenCounter"/>.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="model">The model name whose tiktoken encoding to use.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    /// <exception cref="InvalidOperationException">A counter for another model is already registered.</exception>
    public static IServiceCollection AddTiktokenTokenCounter(this IServiceCollection services, string model)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        var registered = services.Select(descriptor => descriptor.ImplementationInstance).OfType<TiktokenModelRegistration>().FirstOrDefault();
        if (registered is not null)
        {
            if (string.Equals(registered.Model, model, StringComparison.Ordinal))
                return services;

            throw new InvalidOperationException(
                $"AddTiktokenTokenCounter(\"{model}\") follows AddTiktokenTokenCounter(\"{registered.Model}\"): one container holds one ITokenCounter. "
                + "Keep one model per container, or build a TiktokenTokenCounter over TiktokenTokenizer.CreateForModel for the second.");
        }

        services.AddSingleton(new TiktokenModelRegistration(model));
        services.TryAddSingleton<ITokenCounter>(_ => new TiktokenTokenCounter(TiktokenTokenizerFactory.Create(model)));
        return services;
    }

    private sealed record TiktokenModelRegistration(string Model);
}
