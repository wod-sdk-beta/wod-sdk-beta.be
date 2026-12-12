using System.Text.Json.Serialization;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Serializes <see cref="StoredEnvelopeMetadata"/> without reflection: camelCase names, nulls left out.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(StoredEnvelopeMetadata))]
internal sealed partial class StoredEnvelopeJsonContext : JsonSerializerContext;
