using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol;

/// <summary>Metadata about a pressed inline keyboard button.</summary>
public sealed class Callback
{
    /// <summary>Time when the user pressed the button, in Unix milliseconds.</summary>
    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; }

    /// <summary>Callback identifier — must be passed to <c>POST /answers</c> to acknowledge the press.</summary>
    [JsonPropertyName("callback_id")]
    public string CallbackId { get; set; } = string.Empty;

    /// <summary>Payload carried by the pressed button.</summary>
    [JsonPropertyName("payload")]
    public string? Payload { get; set; }

    /// <summary>User who pressed the button.</summary>
    [JsonPropertyName("user")]
    public User User { get; set; } = new();
}

/// <summary>
/// Body for <c>POST /answers</c>: acknowledge a button press with a one-time toast notification
/// and/or an updated message (new text and/or new keyboard).
/// </summary>
public sealed class CallbackAnswer
{
    /// <summary>Replaces the original message content when set.</summary>
    [JsonPropertyName("message")]
    public NewMessageBody? Message { get; set; }

    /// <summary>One-time notification shown to the pressing user only.</summary>
    [JsonPropertyName("notification")]
    public string? Notification { get; set; }

    /// <summary>Creates an answer with a toast notification.</summary>
    public static CallbackAnswer Notify(string notification) => new() { Notification = notification };

    /// <summary>Creates an answer that edits the original message.</summary>
    public static CallbackAnswer Edit(NewMessageBody message) => new() { Message = message };
}
