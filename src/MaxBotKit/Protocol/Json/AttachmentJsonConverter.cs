using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol.Json;

/// <summary>
/// Reads message <see cref="Attachment"/> objects. Inline keyboards are fully parsed;
/// every other (or unknown) attachment type keeps its raw payload for custom handling.
/// </summary>
public sealed class AttachmentJsonConverter : JsonConverter<Attachment>
{
    /// <inheritdoc />
    public override Attachment? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var type = root.TryGetProperty("type", out var typeProp) ? typeProp.GetString() ?? string.Empty : string.Empty;

        var payload = root.TryGetProperty("payload", out var payloadProp) ? payloadProp.Clone() : default;

        if (type == "inline_keyboard")
        {
            var keyboard = payload.ValueKind == JsonValueKind.Undefined
                ? null
                : payload.Deserialize<KeyboardPayloadShape>(options);

            return new InlineKeyboardAttachment
            {
                Type = type,
                RawPayload = payload,
                Keyboard = keyboard is null ? null : ToKeyboard(keyboard),
            };
        }

        return new Attachment { Type = type, RawPayload = payload };
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, Attachment value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("type", value.Type);
        if (value.RawPayload.ValueKind != JsonValueKind.Undefined)
        {
            writer.WritePropertyName("payload");
            value.RawPayload.WriteTo(writer);
        }

        writer.WriteEndObject();
    }

    private sealed class KeyboardPayloadShape
    {
        [System.Text.Json.Serialization.JsonPropertyName("buttons")]
        public IReadOnlyList<IReadOnlyList<Button>>? Buttons { get; set; }
    }

    private static Keyboard ToKeyboard(KeyboardPayloadShape shape) =>
        Keyboard.FromServerRows((shape.Buttons ?? Array.Empty<IReadOnlyList<Button>>()).ToArray());
}
