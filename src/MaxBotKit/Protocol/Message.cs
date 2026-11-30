using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol;

/// <summary>Message recipient: a dialog participant, a chat or a channel.</summary>
public sealed class Recipient
{
    /// <summary>Chat or channel identifier.</summary>
    [JsonPropertyName("chat_id")]
    public long? ChatId { get; set; }

    /// <summary>Chat type.</summary>
    [JsonPropertyName("chat_type")]
    public ChatType ChatType { get; set; }

    /// <summary>Identifier of the dialog counterpart (present for dialogs only).</summary>
    [JsonPropertyName("user_id")]
    public long? UserId { get; set; }

    /// <summary>Post identifier for comments.</summary>
    [JsonPropertyName("post_id")]
    public string? PostId { get; set; }
}

/// <summary>A message in a dialog, chat or channel.</summary>
public sealed class Message
{
    /// <summary>Sender; <c>null</c> for channel posts and channel comments.</summary>
    [JsonPropertyName("sender")]
    public User? Sender { get; set; }

    /// <summary>Recipient.</summary>
    [JsonPropertyName("recipient")]
    public Recipient Recipient { get; set; } = new();

    /// <summary>Creation time in Unix milliseconds.</summary>
    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; }

    /// <summary>Forwarded or replied message context.</summary>
    [JsonPropertyName("link")]
    public LinkedMessage? Link { get; set; }

    /// <summary>Message body (text + attachments). Can be <c>null</c> for pure forwards.</summary>
    [JsonPropertyName("body")]
    public MessageBody? Body { get; set; }

    /// <summary>Public URL of the message (channels only).</summary>
    [JsonPropertyName("url")]
    public string? Url { get; set; }

    /// <summary>Unique message identifier (shortcut for <c>Body.Mid</c>).</summary>
    [JsonIgnore]
    public string? MessageId => Body?.Mid;

    /// <summary>Plain text of the message (shortcut for <c>Body.Text</c>).</summary>
    [JsonIgnore]
    public string? Text => Body?.Text;

    /// <summary>Identifier of the chat/dialog the message belongs to.</summary>
    /// <remarks>For dialogs the API fills either <c>chat_id</c> or <c>user_id</c>; use this helper to address replies.</remarks>
    [JsonIgnore]
    public long? ChatOrUserId => Recipient.ChatId ?? Recipient.UserId;
}

/// <summary>Body of a message: identifiers, text and attachments.</summary>
public sealed class MessageBody
{
    /// <summary>Unique message identifier.</summary>
    [JsonPropertyName("mid")]
    public string Mid { get; set; } = string.Empty;

    /// <summary>Sequential identifier of the message inside the chat.</summary>
    [JsonPropertyName("seq")]
    public long Seq { get; set; }

    /// <summary>Message text.</summary>
    [JsonPropertyName("text")]
    public string? Text { get; set; }

    /// <summary>Message attachments.</summary>
    [JsonPropertyName("attachments")]
    public IReadOnlyList<Attachment>? Attachments { get; set; }
}

/// <summary>A forwarded or replied message referenced from another message.</summary>
public sealed class LinkedMessage
{
    /// <summary>Link type.</summary>
    [JsonPropertyName("type")]
    public MessageLinkType Type { get; set; }

    /// <summary>Original sender (may be <c>null</c> for channel posts).</summary>
    [JsonPropertyName("sender")]
    public User? Sender { get; set; }

    /// <summary>Chat where the original message was posted.</summary>
    [JsonPropertyName("chat_id")]
    public long ChatId { get; set; }

    /// <summary>Original message body.</summary>
    [JsonPropertyName("message")]
    public MessageBody Message { get; set; } = new();
}
