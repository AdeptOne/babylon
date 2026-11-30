using MaxBotKit.Protocol;

namespace MaxBotKit;

/// <summary>
/// Ergonomic helpers over the core <see cref="IMaxBotApi"/> surface: dialogs, chats,
/// keyboards and replies. Implemented as extension methods so any custom fake of
/// <see cref="IMaxBotApi"/> can be used with them in tests.
/// </summary>
public static class MaxBotApiExtensions
{
    /// <summary>Sends a plain text message to a dialog with the given user.</summary>
    public static Task<SendMessageResult> SendTextToUserAsync(
        this IMaxBotApi api, long userId, string text, CancellationToken cancellationToken = default)
    {
        return api.SendMessageAsync(SendMessageRequest.ToUser(userId), NewMessageBody.FromText(text), cancellationToken);
    }

    /// <summary>Sends a plain text message to a chat or channel.</summary>
    public static Task<SendMessageResult> SendTextToChatAsync(
        this IMaxBotApi api, long chatId, string text, CancellationToken cancellationToken = default)
    {
        return api.SendMessageAsync(SendMessageRequest.ToChat(chatId), NewMessageBody.FromText(text), cancellationToken);
    }

    /// <summary>Sends a text message with an inline keyboard to a dialog.</summary>
    public static Task<SendMessageResult> SendKeyboardToUserAsync(
        this IMaxBotApi api, long userId, string? text, Keyboard keyboard, CancellationToken cancellationToken = default)
    {
        return api.SendMessageAsync(SendMessageRequest.ToUser(userId), NewMessageBody.WithKeyboard(text, keyboard), cancellationToken);
    }

    /// <summary>Sends a text message with an inline keyboard to a chat or channel.</summary>
    public static Task<SendMessageResult> SendKeyboardToChatAsync(
        this IMaxBotApi api, long chatId, string? text, Keyboard keyboard, CancellationToken cancellationToken = default)
    {
        return api.SendMessageAsync(SendMessageRequest.ToChat(chatId), NewMessageBody.WithKeyboard(text, keyboard), cancellationToken);
    }

    /// <summary>Replies to the dialog or chat the given message came from.</summary>
    public static Task<SendMessageResult> ReplyAsync(
        this IMaxBotApi api, Message message, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        // In dialogs the counterpart is the message *sender*: recipient.user_id is the bot itself,
        // and addressing it fails with 403 chat.denied ("Invalid chatId: 0").
        var request = message.Recipient.ChatType == ChatType.Dialog
            ? SendMessageRequest.ToUser(message.DialogUserId
                ?? throw new ArgumentException("Dialog message has neither sender.user_id nor recipient.user_id.", nameof(message)))
            : SendMessageRequest.ToChat(message.ChatOrUserId
                ?? throw new ArgumentException("Message has neither chat_id nor user_id.", nameof(message)));

        return api.SendMessageAsync(request, NewMessageBody.FromText(text), cancellationToken);
    }

    /// <summary>Acknowledges a button press with a one-time toast notification.</summary>
    public static Task<OperationResult> AnswerWithNotificationAsync(
        this IMaxBotApi api, MessageCallbackUpdate callbackUpdate, string notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callbackUpdate);
        return api.AnswerCallbackAsync(callbackUpdate.Callback.CallbackId, CallbackAnswer.Notify(notification), cancellationToken);
    }
}
