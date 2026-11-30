using System.Runtime.Serialization;

namespace MaxBotKit.Protocol;

/// <summary>Type of a conversation the bot works with.</summary>
public enum ChatType
{
    /// <summary>One-to-one dialog between the bot and a user.</summary>
    [EnumMember(Value = "dialog")]
    Dialog,

    /// <summary>Group chat.</summary>
    [EnumMember(Value = "chat")]
    Chat,

    /// <summary>Channel (or a comment under a channel post).</summary>
    [EnumMember(Value = "channel")]
    Channel,
}

/// <summary>Type of a linked (forwarded or replied) message.</summary>
public enum MessageLinkType
{
    /// <summary>Reply to a message in the chat.</summary>
    [System.Runtime.Serialization.EnumMember(Value = "reply")]
    Reply,

    /// <summary>Forwarded message.</summary>
    [EnumMember(Value = "forward")]
    Forward,
}

/// <summary>
/// Update types known to this version of the kit. Values match the <c>update_type</c>
/// discriminator used on the wire. Unknown values map to <see cref="Unknown"/>.
/// </summary>
public enum UpdateType
{
    /// <summary>Value returned for update types newer than this library version.</summary>
    Unknown = 0,

    /// <summary>A new message was created.</summary>
    MessageCreated,

    /// <summary>A user pressed an inline keyboard button.</summary>
    MessageCallback,

    /// <summary>A message was edited.</summary>
    MessageEdited,

    /// <summary>A message was removed.</summary>
    MessageRemoved,

    /// <summary>A comment was created under a channel post.</summary>
    CommentCreated,

    /// <summary>A comment was edited.</summary>
    CommentEdited,

    /// <summary>A comment was removed.</summary>
    CommentRemoved,

    /// <summary>The bot was added to a chat or channel.</summary>
    BotAdded,

    /// <summary>The bot was removed from a chat or channel.</summary>
    BotRemoved,

    /// <summary>A user was added to a chat.</summary>
    UserAdded,

    /// <summary>A user was removed from a chat.</summary>
    UserRemoved,

    /// <summary>A user pressed the <c>Start</c> button.</summary>
    BotStarted,

    /// <summary>The bot was stopped in a dialog.</summary>
    BotStopped,

    /// <summary>A dialog history was cleared.</summary>
    DialogCleared,

    /// <summary>A dialog was removed.</summary>
    DialogRemoved,

    /// <summary>A dialog was muted.</summary>
    DialogMuted,

    /// <summary>A dialog was unmuted.</summary>
    DialogUnmuted,

    /// <summary>A chat title changed.</summary>
    ChatTitleChanged,

    /// <summary>Bot admin permissions changed.</summary>
    BotAdminPermissionsChanged,
}

/// <summary>Text markup formats supported by the <c>format</c> parameter.</summary>
public static class TextFormat
{
    /// <summary>Markdown markup.</summary>
    public const string Markdown = "markdown";

    /// <summary>HTML markup.</summary>
    public const string Html = "html";
}
