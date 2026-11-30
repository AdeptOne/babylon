using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol.Json;

/// <summary>
/// Handles the polymorphic inline keyboard <see cref="Button"/> hierarchy.
/// Serialization dispatches on the runtime type; deserialization switches on the
/// <c>type</c> discriminator and falls back to <see cref="UnknownButton"/>.
/// </summary>
public sealed class ButtonJsonConverter : JsonConverter<Button>
{
    /// <inheritdoc />
    public override Button? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var type = root.TryGetProperty("type", out var typeProp) ? typeProp.GetString() ?? string.Empty : string.Empty;

        return type switch
        {
            "callback" => root.Deserialize<CallbackButton>(options),
            "link" => root.Deserialize<LinkButton>(options),
            "request_geo_location" => root.Deserialize<RequestGeoLocationButton>(options),
            "request_contact" => root.Deserialize<RequestContactButton>(options),
            "clipboard" => root.Deserialize<ClipboardButton>(options),
            "open_app" => root.Deserialize<OpenAppButton>(options),
            "message" => new UnknownButton(type) { Text = ReadText(root) },
            _ => new UnknownButton(type) { Text = ReadText(root) },
        };
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, Button value, JsonSerializerOptions options)
    {
        // The converter is registered for the exact base type only, so serializing the
        // runtime type re-enters the default reflection-based path (no recursion).
        JsonSerializer.Serialize(writer, (object?)value, value.GetType(), options);
    }

    private static string ReadText(JsonElement root) =>
        root.TryGetProperty("text", out var text) ? text.GetString() ?? string.Empty : string.Empty;
}
