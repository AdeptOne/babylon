using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol;

/// <summary>
/// Body of a message to send or to use when editing a message / answering a callback.
/// </summary>
public sealed class NewMessageBody
{
    /// <summary>Message text (up to 4000 characters).</summary>
    [JsonPropertyName("text")]
    public string? Text { get; set; }

    /// <summary>Attachments to attach to the message.</summary>
    [JsonPropertyName("attachments")]
    public IReadOnlyList<AttachmentRequest>? Attachments { get; set; }

    /// <summary>When <c>false</c>, chat participants are not notified about the message.</summary>
    [JsonPropertyName("notify")]
    public bool? Notify { get; set; }

    /// <summary>Text markup: see <see cref="TextFormat"/>. Only <c>markdown</c> and <c>html</c> are valid.</summary>
    [JsonPropertyName("format")]
    public string? Format { get; set; }

    /// <summary>Creates a plain text body.</summary>
    public static NewMessageBody FromText(string text) => new() { Text = text };

    /// <summary>Creates a text body with an inline keyboard attachment.</summary>
    public static NewMessageBody WithKeyboard(string? text, Keyboard keyboard) => new()
    {
        Text = text,
        Attachments = new AttachmentRequest[] { new InlineKeyboardAttachmentRequest(keyboard) },
    };
}

/// <summary>Base class for outgoing attachments.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(InlineKeyboardAttachmentRequest), "inline_keyboard")]
[JsonDerivedType(typeof(PhotoAttachmentRequest), "image")]
[JsonDerivedType(typeof(FileAttachmentRequest), "file")]
[JsonDerivedType(typeof(StickerAttachmentRequest), "sticker")]
[JsonDerivedType(typeof(LocationAttachmentRequest), "location")]
[JsonDerivedType(typeof(ShareAttachmentRequest), "share")]
public abstract class AttachmentRequest
{
}

/// <summary>An inline keyboard attachment.</summary>
public sealed class InlineKeyboardAttachmentRequest : AttachmentRequest
{
    /// <summary>Keyboard payload wrapper.</summary>
    [JsonPropertyName("payload")]
    public KeyboardPayload Payload { get; set; }

    /// <summary>Creates the attachment for the given keyboard.</summary>
    public InlineKeyboardAttachmentRequest(Keyboard keyboard)
    {
        Payload = new KeyboardPayload(keyboard.Buttons);
    }

    /// <summary>Keyboard wire payload.</summary>
    public sealed class KeyboardPayload
    {
        /// <summary>Rows of buttons.</summary>
        [JsonPropertyName("buttons")]
        public IReadOnlyList<IReadOnlyList<Button>> Buttons { get; }

        /// <summary>Wraps the given rows.</summary>
        public KeyboardPayload(IReadOnlyList<IReadOnlyList<Button>> buttons)
        {
            Buttons = buttons;
        }
    }
}

/// <summary>An image attachment referenced by upload token(s) or external URL.</summary>
public sealed class PhotoAttachmentRequest : AttachmentRequest
{
    /// <summary>Image payload.</summary>
    [JsonPropertyName("payload")]
    public PhotoPayload Payload { get; set; } = new();

    /// <summary>Payload of an image attachment request.</summary>
    public sealed class PhotoPayload
    {
        /// <summary>An external image URL.</summary>
        [JsonPropertyName("url")]
        public string? Url { get; set; }

        /// <summary>A previously uploaded image token.</summary>
        [JsonPropertyName("token")]
        public string? Token { get; set; }

        /// <summary>Multiple upload tokens from one upload response.</summary>
        [JsonPropertyName("tokens")]
        public IReadOnlyList<string>? Tokens { get; set; }

        /// <summary>Multiple external URLs.</summary>
        [JsonPropertyName("urls")]
        public IReadOnlyList<string>? Urls { get; set; }
    }
}

/// <summary>A file attachment referenced by an upload token.</summary>
public sealed class FileAttachmentRequest : AttachmentRequest
{
    /// <summary>File payload.</summary>
    [JsonPropertyName("payload")]
    public FilePayload Payload { get; set; } = new();

    /// <summary>Payload of a file attachment request.</summary>
    public sealed class FilePayload
    {
        /// <summary>Upload token returned by <c>POST /uploads</c>.</summary>
        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;
    }
}

/// <summary>A sticker attachment referenced by sticker code.</summary>
public sealed class StickerAttachmentRequest : AttachmentRequest
{
    /// <summary>Sticker payload.</summary>
    [JsonPropertyName("payload")]
    public StickerPayload Payload { get; set; } = new();

    /// <summary>Payload of a sticker attachment request.</summary>
    public sealed class StickerPayload
    {
        /// <summary>Sticker code.</summary>
        [JsonPropertyName("code")]
        public string Code { get; set; } = string.Empty;
    }
}

/// <summary>A geo-location attachment.</summary>
public sealed class LocationAttachmentRequest : AttachmentRequest
{
    /// <summary>Location payload.</summary>
    [JsonPropertyName("payload")]
    public LocationPayload Payload { get; set; } = new();

    /// <summary>Payload of a location attachment request.</summary>
    public sealed class LocationPayload
    {
        /// <summary>Latitude (up to 15 characters).</summary>
        [JsonPropertyName("latitude")]
        public string Latitude { get; set; } = string.Empty;

        /// <summary>Longitude (up to 15 characters).</summary>
        [JsonPropertyName("longitude")]
        public string Longitude { get; set; } = string.Empty;
    }
}

/// <summary>A share attachment: preview of external content by URL.</summary>
public sealed class ShareAttachmentRequest : AttachmentRequest
{
    /// <summary>Share payload.</summary>
    [JsonPropertyName("payload")]
    public SharePayload Payload { get; set; } = new();

    /// <summary>Payload of a share attachment request.</summary>
    public sealed class SharePayload
    {
        /// <summary>External URL to preview.</summary>
        [JsonPropertyName("url")]
        public string Url { get; set; } = string.Empty;

        /// <summary>Upload token of a custom preview image.</summary>
        [JsonPropertyName("token")]
        public string? Token { get; set; }
    }
}

/// <summary>Result of sending a message.</summary>
public sealed class SendMessageResult
{
    /// <summary>Created message.</summary>
    [JsonPropertyName("message")]
    public Message Message { get; set; } = new();
}

/// <summary>
/// Generic result for endpoints that only report success (edit/delete message, answer callback).
/// Note that the API can report a business error with HTTP 200 and <c>success = false</c>.
/// </summary>
public sealed class OperationResult
{
    /// <summary><c>true</c> when the operation succeeded.</summary>
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    /// <summary>Explanatory message for failures.</summary>
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>Machine-readable error code, e.g. <c>not.found</c>.</summary>
    [JsonPropertyName("code")]
    public string? Code { get; set; }
}
