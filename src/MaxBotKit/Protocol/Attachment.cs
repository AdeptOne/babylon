using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol;

/// <summary>
/// Base class for message attachments. Attachment payloads are polymorphic; known types are
/// projected onto dedicated classes and everything else stays in <see cref="RawPayload"/>.
/// </summary>
public class Attachment
{
    /// <summary>Attachment discriminator, e.g. <c>image</c>, <c>file</c>, <c>inline_keyboard</c>.</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>Raw attachment payload as received from the API.</summary>
    [JsonIgnore]
    public JsonElement RawPayload { get; set; }
}

/// <summary>An inline keyboard attachment received inside a message.</summary>
public sealed class InlineKeyboardAttachment : Attachment
{
    /// <summary>Parsed keyboard, when the payload could be understood.</summary>
    [JsonIgnore]
    public Keyboard? Keyboard { get; set; }
}
