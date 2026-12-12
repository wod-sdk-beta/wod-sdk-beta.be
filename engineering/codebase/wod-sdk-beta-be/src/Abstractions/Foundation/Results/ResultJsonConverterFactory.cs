using System.Text.Json;
using System.Text.Json.Serialization;

namespace WoD.Sdk.Beta.Be.Foundation.Results;

/// <summary>Writes <see cref="Result"/> and <see cref="Result{T}"/> as <c>{kind, value|error}</c> and reads them back, so a stored result replays as its declared type.</summary>
internal sealed class ResultJsonConverterFactory : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) => Root(typeToConvert) is not null;

    /// <inheritdoc />
    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var root = Root(typeToConvert) ?? throw new NotSupportedException($"{typeToConvert} is not a Result carrier.");
        return root == typeof(Result)
            ? new PlainConverter()
            : (JsonConverter)Activator.CreateInstance(typeof(ValueConverter<>).MakeGenericType(root.GetGenericArguments()[0]))!;
    }

    private static Type? Root(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current == typeof(Result) || (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(Result<>)))
            {
                return current;
            }
        }

        return null;
    }

    private sealed class PlainConverter : JsonConverter<Result>
    {
        public override bool CanConvert(Type typeToConvert) => Root(typeToConvert) == typeof(Result);

        public override Result? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var node = JsonElement.ParseValue(ref reader);
            return Kind(node) == "success" ? Result.Ok() : Result.Fail(Required<Errors.AppError>(node, "error", options));
        }

        public override void Write(Utf8JsonWriter writer, Result value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            if (value is Result.Failure failure)
            {
                writer.WriteString("kind", "failure");
                writer.WritePropertyName("error");
                JsonSerializer.Serialize(writer, failure.Error, options);
            }
            else
            {
                writer.WriteString("kind", "success");
            }

            writer.WriteEndObject();
        }
    }

    private sealed class ValueConverter<T> : JsonConverter<Result<T>>
        where T : notnull
    {
        public override bool CanConvert(Type typeToConvert) => Root(typeToConvert) == typeof(Result<T>);

        public override Result<T>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var node = JsonElement.ParseValue(ref reader);
            return Kind(node) == "success"
                ? Result<T>.Ok(Required<T>(node, "value", options))
                : Result<T>.Fail(Required<Errors.AppError>(node, "error", options));
        }

        public override void Write(Utf8JsonWriter writer, Result<T> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            if (value is Result<T>.Failure failure)
            {
                writer.WriteString("kind", "failure");
                writer.WritePropertyName("error");
                JsonSerializer.Serialize(writer, failure.Error, options);
            }
            else
            {
                writer.WriteString("kind", "success");
                writer.WritePropertyName("value");
                JsonSerializer.Serialize(writer, ((Result<T>.Success)value).Value, options);
            }

            writer.WriteEndObject();
        }
    }

    private static string? Kind(JsonElement node) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty("kind", out var kind) ? kind.GetString() : null;

    private static TValue Required<TValue>(JsonElement node, string name, JsonSerializerOptions options)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(name, out var member))
        {
            throw new JsonException($"The stored result has no '{name}' member.");
        }

        return member.Deserialize<TValue>(options) ?? throw new JsonException($"The stored result '{name}' member is null.");
    }
}
