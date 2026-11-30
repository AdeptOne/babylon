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

    /// <summary>Identifier of the chat/dialog the message belongs to (the <c>chat_id</c> parameter for sends).</summary>
    /// <remarks>
    /// For dialogs this is the <em>dialog</em> identifier, which is valid as <c>chat_id</c> on
    /// <c>POST /messages</c>. It is <b>not</b> a user id — do not pass it as <c>user_id</c> (that
    /// fails with <c>404 error.not.found</c>). Prefer <see cref="DialogUserId"/> for replying to people.
    /// </remarks>
    [JsonIgnore]
    public long? ChatOrUserId => Recipient.ChatId ?? Recipient.UserId;

    /// <summary>
    /// The counterpart <c>user_id</c> to reply to in a dialog, or <c>null</c> outside dialogs.
    /// </summary>
    /// <remarks>
    /// In MAX dialogs <c>recipient.user_id</c> is the <em>recipient</em> of the message — i.e. the
    /// bot itself for incoming updates. The human to reply to is therefore <c>sender.user_id</c>.
    /// Sending to <c>recipient.user_id</c> addresses the bot's own dialog and fails with
    /// <c>403 chat.denied</c> ("Invalid chatId: 0").
    /// </remarks>
    [JsonIgnore]
    public long? DialogUserId => Recipient.ChatType == ChatType.Dialog
        ? Sender?.UserId ?? Recipient.UserId
        : null;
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
