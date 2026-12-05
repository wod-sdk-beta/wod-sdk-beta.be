using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WoW.Two.Sdk.Beta.Be.Web.Json;

/// <summary>Converts enums as the wrapped factory does, and refuses comma-combined input for an enum without <see cref="FlagsAttribute"/>.</summary>
/// <remarks>The built-in reader joins comma-separated names into one value whatever the enum declares, so an unsent member binds.</remarks>
/// <param name="inner">The factory that owns naming, numeric input and writing.</param>
internal sealed class StrictStringEnumJsonConverter(JsonStringEnumConverter inner) : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) => inner.CanConvert(typeToConvert);

    /// <inheritdoc />
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var converter = inner.CreateConverter(typeToConvert, options);

        return typeToConvert.IsDefined(typeof(FlagsAttribute), inherit: false)
            ? converter
            : (JsonConverter)Activator.CreateInstance(typeof(SingleValueConverter<>).MakeGenericType(typeToConvert), converter)!;
    }

    private sealed class SingleValueConverter<TEnum>(JsonConverter<TEnum> inner) : JsonConverter<TEnum>
        where TEnum : struct, Enum
    {
        // a declared wire name may hold a comma itself: that is one value, not a combination
        private static readonly HashSet<string> DeclaredNamesWithComma = typeof(TEnum)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name)
            .OfType<string>()
            .Where(name => name.Contains(',', StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                ThrowIfCombined(reader.GetString()!);
            }

            return inner.Read(ref reader, typeToConvert, options);
        }

        public override TEnum ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            ThrowIfCombined(reader.GetString()!);
            return inner.ReadAsPropertyName(ref reader, typeToConvert, options);
        }

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
            => inner.Write(writer, value, options);

        public override void WriteAsPropertyName(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
            => inner.WriteAsPropertyName(writer, value, options);

        // no message, so the serializer fills in its own with the failing path
        private static void ThrowIfCombined(string value)
        {
            if (value.Contains(',', StringComparison.Ordinal) && !DeclaredNamesWithComma.Contains(value))
            {
                throw new JsonException();
            }
        }
    }
}
