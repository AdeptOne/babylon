using MaxBotKit;
using MaxBotKit.Protocol;
using MaxBotKit.Scenarios;
using Microsoft.Extensions.Logging;

namespace MaxBotKit.Examples.BookingBot.Bot;

/// <summary>
/// The whole bot program in one class: messages, <c>/start</c> and scenario buttons go to
/// <see cref="ScenarioEngine"/> (the dialog is data, not code); the administrator buttons
/// (<c>adm:</c>) go to <see cref="AdminFlow"/>; anything else gets the "stale button" notice.
/// Business errors thrown by the record sink (slot taken, duplicate) are answered with texts
/// from scenario.json — the dialog never dies silently.
/// </summary>
public sealed class BotDispatcher
{
    private readonly ScenarioEngine _engine;
    private readonly AdminFlow _admin;
    private readonly IMaxBotApi _api;
    private readonly ScenarioStrings _strings;
    private readonly ILogger<BotDispatcher>? _logger;

    public BotDispatcher(
        ScenarioEngine engine,
        AdminFlow admin,
        IMaxBotApi api,
        ScenarioStrings strings,
        ILogger<BotDispatcher>? logger = null)
    {
        _engine = engine;
        _admin = admin;
        _api = api;
        _strings = strings;
        _logger = logger;
    }

    /// <summary>Attaches the dispatcher to the kit router (polling does the rest).</summary>
    public void RegisterOn(UpdateRouter router)
    {
        router.OnBotStarted(HandleBotStartedAsync);
        router.OnMessage(HandleMessageAsync);
        router.OnCallback(HandleCallbackAsync);
    }

    private Task HandleMessageAsync(MessageCreatedUpdate update, CancellationToken cancellationToken) =>
        GuardedAsync(() => _engine.ProcessMessageAsync(update, cancellationToken), update.Message.Sender?.UserId ?? 0, cancellationToken);

    private Task HandleBotStartedAsync(BotStartedUpdate update, CancellationToken cancellationToken) =>
        GuardedAsync(() => _engine.ProcessBotStartedAsync(update, cancellationToken), update.User?.UserId ?? 0, cancellationToken);

    /// <summary>
    /// The record sink may refuse a save (slot taken, duplicate) deep inside a message update
    /// (e.g. the contact arrives after the rival grabbed the slot). The user then gets the
    /// scenario's own apology as a plain message; the session state is untouched (the engine
    /// never saved the failed snapshot), so the flow can continue or restart with /start.
    /// </summary>
    private async Task GuardedAsync(Func<Task> inner, long userId, CancellationToken cancellationToken)
    {
        try
        {
            await inner();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var key = ex switch
            {
                SlotTakenException => "text.slotTaken",
                DuplicateBookingException => "text.duplicate",
                _ => "text.oops",
            };
            _logger?.LogError(ex, "scenario update failed ({Key})", key);
            if (userId > 0)
            {
                await _api.SendMessageAsync(
                    MaxBotKit.SendMessageRequest.ToUser(userId),
                    MaxBotKit.Protocol.NewMessageBody.FromText(_strings.Get(key)),
                    cancellationToken);
            }
        }
    }

    private async Task HandleCallbackAsync(MessageCallbackUpdate update, CancellationToken cancellationToken)
    {
        var payload = update.Callback.Payload ?? string.Empty;

        if (payload.StartsWith("sb1:", StringComparison.Ordinal))
        {
            try
            {
                await _engine.ProcessCallbackAsync(update, cancellationToken);
            }
            catch (SlotTakenException)
            {
                await NotifyAsync(update, "text.slotTaken", cancellationToken);
            }
            catch (DuplicateBookingException)
            {
                await NotifyAsync(update, "text.duplicate", cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "scenario callback failed (payload {Payload})", payload);
                await NotifyAsync(update, "text.oops", cancellationToken);
            }

            return;
        }

        if (payload.StartsWith("adm:", StringComparison.Ordinal))
        {
            await _admin.HandleAsync(update, cancellationToken);
            return;
        }

        // A payload from an outdated product version — politely point the user back to /start.
        await _api.AnswerCallbackAsync(
            update.Callback.CallbackId,
            CallbackAnswer.Notify(_strings.Get("text.staleButton")),
            cancellationToken);
    }

    private async Task NotifyAsync(MessageCallbackUpdate update, string stringKey, CancellationToken cancellationToken)
    {
        _logger?.LogInformation("callback rejected ({Key}) for user {User}", stringKey, update.Callback.User.UserId);
        await _api.AnswerCallbackAsync(
            update.Callback.CallbackId,
            CallbackAnswer.Notify(_strings.Get(stringKey)),
            cancellationToken);
    }
}
