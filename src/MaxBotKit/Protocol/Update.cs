using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol;

/// <summary>
/// Base class for events delivered to the bot via long polling or webhooks.
/// Concrete shapes are projected onto the derived classes below; unrecognized
/// <c>update_type</c> values produce <see cref="UnknownUpdate"/>.
/// </summary>
public abstract class Update
{
    /// <summary>Raw <c>update_type</c> discriminator as received from the API.</summary>
    [JsonIgnore]
    public string UpdateTypeName { get; set; } = string.Empty;

    /// <summary>Well-known update type (or <see cref="UpdateType.Unknown"/>).</summary>
    [JsonIgnore]
    public UpdateType UpdateType { get; set; } = UpdateType.Unknown;

    /// <summary>Event time in Unix milliseconds.</summary>
    [JsonIgnore]
    public long Timestamp { get; set; }
}

/// <summary>Update type not known to this version of the library.</summary>
public sealed class UnknownUpdate : Update
{
}

/// <summary>A new message was created.</summary>
public sealed class MessageCreatedUpdate : Update
{
    /// <summary>The new message.</summary>
    [JsonPropertyName("message")]
    public Message Message { get; set; } = new();

    /// <summary>Current user locale in IETF BCP 47 format (dialogs only).</summary>
    [JsonPropertyName("user_locale")]
    public string? UserLocale { get; set; }
}

/// <summary>A message was edited.</summary>
public sealed class MessageEditedUpdate : Update
{
    /// <summary>The edited message.</summary>
    [JsonPropertyName("message")]
    public Message Message { get; set; } = new();
}

/// <summary>A message was removed.</summary>
public sealed class MessageRemovedUpdate : Update
{
    /// <summary>Identifier of the removed message.</summary>
    [JsonPropertyName("message_id")]
    public string MessageId { get; set; } = string.Empty;

    /// <summary>Chat where the message was deleted.</summary>
    [JsonPropertyName("chat_id")]
    public long ChatId { get; set; }

    /// <summary>User who deleted the message.</summary>
    [JsonPropertyName("user_id")]
    public long UserId { get; set; }
}

/// <summary>A user pressed an inline keyboard button.</summary>
public sealed class MessageCallbackUpdate : Update
{
    /// <summary>Callback metadata (identifier, button payload, pressing user).</summary>
    [JsonPropertyName("callback")]
    public Callback Callback { get; set; } = new();

    /// <summary>Original message containing the keyboard; <c>null</c> when it was deleted.</summary>
    [JsonPropertyName("message")]
    public Message? Message { get; set; }

    /// <summary>Current user locale in IETF BCP 47 format.</summary>
    [JsonPropertyName("user_locale")]
    public string? UserLocale { get; set; }
}

/// <summary>A user pressed the <c>Start</c> button.</summary>
public sealed class BotStartedUpdate : Update
{
    /// <summary>Dialog identifier where the event happened.</summary>
    [JsonPropertyName("chat_id")]
    public long ChatId { get; set; }

    /// <summary>User who started the bot.</summary>
    [JsonPropertyName("user")]
    public User User { get; set; } = new();

    /// <summary>Deep-link payload passed on bot start, if any.</summary>
    [JsonPropertyName("payload")]
    public string? Payload { get; set; }

    /// <summary>Current user locale in IETF BCP 47 format.</summary>
    [JsonPropertyName("user_locale")]
    public string? UserLocale { get; set; }
}

/// <summary>The bot was stopped in a dialog.</summary>
public sealed class BotStoppedUpdate : Update
{
    /// <summary>Dialog identifier where the event happened.</summary>
    [JsonPropertyName("chat_id")]
    public long ChatId { get; set; }

    /// <summary>User who stopped the bot.</summary>
    [JsonPropertyName("user")]
    public User User { get; set; } = new();

    /// <summary>Current user locale in IETF BCP 47 format.</summary>
    [JsonPropertyName("user_locale")]
    public string? UserLocale { get; set; }
}

/// <summary>A chat title changed.</summary>
public sealed class ChatTitleChangedUpdate : Update
{
    /// <summary>Chat identifier.</summary>
    [JsonPropertyName("chat_id")]
    public long ChatId { get; set; }

    /// <summary>New title.</summary>
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    /// <summary>User who renamed the chat.</summary>
    [JsonPropertyName("user")]
    public User? User { get; set; }
}

/// <summary>
/// Page of updates returned by <c>GET /updates</c>.
/// </summary>
public sealed class UpdateList
{
    /// <summary>Updates in this page.</summary>
    [JsonPropertyName("updates")]
    public IReadOnlyList<Update> Updates { get; set; } = Array.Empty<Update>();

    /// <summary>
    /// Pointer to the next page. Passing it back as the <c>marker</c> parameter commits all
    /// previous updates and resumes reading after them.
    /// </summary>
    [JsonPropertyName("marker")]
    public long? Marker { get; set; }
}
