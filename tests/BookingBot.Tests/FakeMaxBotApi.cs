using MaxBotKit;
using MaxBotKit.Protocol;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// In-memory fake of the kit API surface: records every sent message and callback answer,
/// and tracks the keyboard the user "currently sees" (the last sent or edited message).
/// </summary>
public sealed class FakeMaxBotApi : IMaxBotApi
{
    public sealed record ButtonInfo(string Label, string Payload);

    public sealed record SentMessage(long TargetUserId, string? Text, IReadOnlyList<ButtonInfo> Buttons);

    public sealed record CallbackAnswered(string CallbackId, string? Notification, string? EditedText, IReadOnlyList<ButtonInfo> EditedButtons);

    public List<SentMessage> Sent { get; } = new();

    public List<CallbackAnswered> Answers { get; } = new();

    /// <summary>Optional interception to simulate send failures.</summary>
    public Func<SendMessageRequest, NewMessageBody, Task>? OnSend { get; set; }

    private int _mid;

    /// <summary>Buttons of the last message the user can interact with (sent or edit-answer).</summary>
    public IReadOnlyList<ButtonInfo> CurrentKeyboard { get; private set; } = Array.Empty<ButtonInfo>();

    public SentMessage LastSent => Sent.Count > 0 ? Sent[^1] : throw new InvalidOperationException("No messages sent yet.");

    public CallbackAnswered LastAnswer => Answers.Count > 0 ? Answers[^1] : throw new InvalidOperationException("No callbacks answered yet.");

    public IReadOnlyList<ButtonInfo> ButtonsOfLastSent => Sent.Count > 0 ? Sent[^1].Buttons : Array.Empty<ButtonInfo>();

    public string PayloadStartingWith(string prefix) =>
        CurrentKeyboard.First(b => b.Payload.StartsWith(prefix, StringComparison.Ordinal)).Payload;

    public IReadOnlyList<ButtonInfo> ButtonsStartingWith(string prefix) =>
        CurrentKeyboard.Where(b => b.Payload.StartsWith(prefix, StringComparison.Ordinal)).ToList();

    public IReadOnlyList<ButtonInfo> AllCurrentPayloads => CurrentKeyboard;

    public bool AnySentContaining(string fragment) => Sent.Any(s => s.Text is not null && s.Text.Contains(fragment, StringComparison.Ordinal));

    public bool AnyAnswerNotificationContaining(string fragment) =>
        Answers.Any(a => a.Notification is not null && a.Notification.Contains(fragment, StringComparison.Ordinal));

    public bool AnyAnswerEditContaining(string fragment) =>
        Answers.Any(a => a.EditedText is not null && a.EditedText.Contains(fragment, StringComparison.Ordinal));

    public Task<BotInfo> GetMeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new BotInfo { UserId = 777, FirstName = "Booking", IsBot = true, Username = "booking_demo_bot" });

    public Task<UpdateList> GetUpdatesAsync(GetUpdatesRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new UpdateList { Updates = Array.Empty<Update>(), Marker = null });

    public async Task<SendMessageResult> SendMessageAsync(SendMessageRequest request, NewMessageBody body, CancellationToken cancellationToken = default)
    {
        if (OnSend is not null)
        {
            await OnSend(request, body);
        }

        var buttons = Extract(body);
        Sent.Add(new SentMessage(request.TargetId, body.Text, buttons));
        // MAX semantics: a plain-text message does not wipe the keyboard of the earlier chat
        // message — its buttons stay pressable (stale ones degrade to a toast).
        if (buttons.Count > 0)
        {
            CurrentKeyboard = buttons;
        }

        return new SendMessageResult { Message = new Message { Body = new MessageBody { Mid = (++_mid).ToString() } } };
    }

    public Task<OperationResult> EditMessageAsync(string messageId, NewMessageBody body, CancellationToken cancellationToken = default)
    {
        CurrentKeyboard = Extract(body);
        return Task.FromResult(new OperationResult { Success = true });
    }

    public Task<OperationResult> DeleteMessageAsync(string messageId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationResult { Success = true });

    public Task<OperationResult> AnswerCallbackAsync(string callbackId, CallbackAnswer answer, CancellationToken cancellationToken = default)
    {
        var edited = answer.Message is null ? Array.Empty<ButtonInfo>() : Extract(answer.Message);
        Answers.Add(new CallbackAnswered(callbackId, answer.Notification, answer.Message?.Text, edited));
        if (edited.Count > 0)
        {
            CurrentKeyboard = edited;
        }

        return Task.FromResult(new OperationResult { Success = true });
    }

    private static IReadOnlyList<ButtonInfo> Extract(NewMessageBody body)
    {
        var keyboard = body.Attachments?.OfType<InlineKeyboardAttachmentRequest>().FirstOrDefault();
        if (keyboard is null)
        {
            return Array.Empty<ButtonInfo>();
        }

        return keyboard.Payload.Buttons
            .SelectMany(row => row)
            .Select(b => b is CallbackButton cb
                ? new ButtonInfo(b.Text, cb.Payload)
                : new ButtonInfo(b.Text, $"<{b.Type}>"))
            .ToList();
    }
}

/// <summary>Time provider with a settable clock.</summary>
public sealed class MutableTimeProvider : TimeProvider
{
    public MutableTimeProvider(DateTimeOffset now) => Now = now;

    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}
