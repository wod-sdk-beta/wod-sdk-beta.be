using Microsoft.ML.Tokenizers;

namespace WoD.Sdk.Beta.Be.Ai.Tokenizers;

/// <summary>Builds the tiktoken tokenizer for a model name, and says what is wrong when it cannot.</summary>
internal static class TiktokenTokenizerFactory
{
    /// <summary>Builds the tokenizer for <paramref name="model"/> from the encoding data the SDK references (o200k_base, cl100k_base).</summary>
    /// <param name="model">The model name, such as <c>gpt-4o</c> or <c>gpt-4</c>.</param>
    /// <exception cref="InvalidOperationException">The model has no encoding here; the message names the model and the supported families.</exception>
    public static Tokenizer Create(string model)
    {
        try
        {
            return TiktokenTokenizer.CreateForModel(model);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or IOException)
        {
            throw new InvalidOperationException(
                $"Cannot build a tiktoken tokenizer for model '{model}': {ex.Message} "
                + "Name a model of the o200k_base family (gpt-4o, ...) or the cl100k_base family (gpt-4, gpt-3.5-turbo, ...); "
                + "any other encoding needs its Microsoft.ML.Tokenizers.Data.* package referenced.",
                ex);
        }
    }
}
