using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol.Json;

/// <summary>
/// Serializes enums as lower-case strings (the wire format used by the MAX Bot API)
/// and parses them case-insensitively.
/// </summary>
public sealed class LowercaseEnumJsonConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    /// <inheritdoc />
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return default;
        }

        var text = reader.GetString();
        if (string.IsNullOrEmpty(text))
        {
            return default;
        }

        return Enum.TryParse<TEnum>(text, ignoreCase: true, out var value) ? value : default;
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString().ToLowerInvariant());
    }
}
