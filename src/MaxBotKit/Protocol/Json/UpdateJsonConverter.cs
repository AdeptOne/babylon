using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol.Json;

/// <summary>
/// Reads the polymorphic <c>update_type</c> discriminator and projects updates onto the
/// strongly-typed classes. Unknown discriminators become <see cref="UnknownUpdate"/> so a newer
/// server-side event type never breaks the polling loop.
/// </summary>
public sealed class UpdateJsonConverter : JsonConverter<Update>
{
    /// <inheritdoc />
    public override Update? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;

        var typeName = root.TryGetProperty("update_type", out var typeProp) ? typeProp.GetString() ?? string.Empty : string.Empty;
        var timestamp = root.TryGetProperty("timestamp", out var tsProp) && tsProp.TryGetInt64(out var ts) ? ts : 0L;
        TryParseType(typeName, out var updateType);

        Update update = updateType switch
        {
            UpdateType.MessageCreated => root.Deserialize<MessageCreatedUpdate>(options)!,
            UpdateType.MessageEdited => root.Deserialize<MessageEditedUpdate>(options)!,
            UpdateType.MessageRemoved => root.Deserialize<MessageRemovedUpdate>(options)!,
            UpdateType.MessageCallback => root.Deserialize<MessageCallbackUpdate>(options)!,
            UpdateType.BotStarted => root.Deserialize<BotStartedUpdate>(options)!,
            UpdateType.BotStopped => root.Deserialize<BotStoppedUpdate>(options)!,
            UpdateType.ChatTitleChanged => root.Deserialize<ChatTitleChangedUpdate>(options)!,
            _ => new UnknownUpdate(),
        };

        update.UpdateTypeName = typeName;
        update.UpdateType = updateType;
        update.Timestamp = timestamp;
        return update;
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, Update value, JsonSerializerOptions options)
    {
        // Updates are inbound-only; serialize defensively via the raw shape.
        writer.WriteStartObject();
        writer.WriteString("update_type", value.UpdateTypeName);
        writer.WriteNumber("timestamp", value.Timestamp);
        writer.WriteEndObject();
    }

    private static void TryParseType(string typeName, out UpdateType updateType)
    {
        updateType = typeName switch
        {
            "message_created" => UpdateType.MessageCreated,
            "message_callback" => UpdateType.MessageCallback,
            "message_edited" => UpdateType.MessageEdited,
            "message_removed" => UpdateType.MessageRemoved,
            "comment_created" => UpdateType.CommentCreated,
            "comment_edited" => UpdateType.CommentEdited,
            "comment_removed" => UpdateType.CommentRemoved,
            "bot_added" => UpdateType.BotAdded,
            "bot_removed" => UpdateType.BotRemoved,
            "user_added" => UpdateType.UserAdded,
            "user_removed" => UpdateType.UserRemoved,
            "bot_started" => UpdateType.BotStarted,
            "bot_stopped" => UpdateType.BotStopped,
            "dialog_cleared" => UpdateType.DialogCleared,
            "dialog_removed" => UpdateType.DialogRemoved,
            "dialog_muted" => UpdateType.DialogMuted,
            "dialog_unmuted" => UpdateType.DialogUnmuted,
            "chat_title_changed" => UpdateType.ChatTitleChanged,
            "bot_admin_permissions_changed" => UpdateType.BotAdminPermissionsChanged,
            _ => UpdateType.Unknown,
        };
    }
}
