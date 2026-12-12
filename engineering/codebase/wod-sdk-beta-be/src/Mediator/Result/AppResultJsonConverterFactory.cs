using System.Text.Json;
using System.Text.Json.Serialization;
using WoD.Sdk.Beta.Be.Foundation.Errors;

namespace WoD.Sdk.Beta.Be.Mediator.Result;

/// <summary>Writes <see cref="AppResult{TSuccess}"/> as <c>{kind, data|error}</c> and reads it back; the optional context is not stored.</summary>
internal sealed class AppResultJsonConverterFactory : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) => Root(typeToConvert) is not null;

    /// <inheritdoc />
    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var root = Root(typeToConvert) ?? throw new NotSupportedException($"{typeToConvert} is not an AppResult.");
        return (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(root.GetGenericArguments()[0]))!;
    }

    private static Type? Root(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AppResult<>))
            {
                return current;
            }
        }

        return null;
    }

    private sealed class Converter<T> : JsonConverter<AppResult<T>>
        where T : notnull
    {
        public override bool CanConvert(Type typeToConvert) => Root(typeToConvert) == typeof(AppResult<T>);

        public override AppResult<T>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var node = JsonElement.ParseValue(ref reader);
            var success = node.ValueKind == JsonValueKind.Object && node.TryGetProperty("kind", out var kind) && kind.GetString() == "success";
            return success
                ? AppResult<T>.Ok(Required<T>(node, "data", options))
                : AppResult<T>.Fail(Required<AppError>(node, "error", options));
        }

        public override void Write(Utf8JsonWriter writer, AppResult<T> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            if (value is AppResult<T>.Failure failure)
            {
                writer.WriteString("kind", "failure");
                writer.WritePropertyName("error");
                JsonSerializer.Serialize(writer, failure.Error, options);
            }
            else
            {
                writer.WriteString("kind", "success");
                writer.WritePropertyName("data");
                JsonSerializer.Serialize(writer, ((AppResult<T>.Success)value).Data, options);
            }

            writer.WriteEndObject();
        }
    }

    private static TValue Required<TValue>(JsonElement node, string name, JsonSerializerOptions options)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(name, out var member))
        {
            throw new JsonException($"The stored result has no '{name}' member.");
        }

        return member.Deserialize<TValue>(options) ?? throw new JsonException($"The stored result '{name}' member is null.");
    }
}
