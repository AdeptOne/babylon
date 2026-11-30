using MaxBotKit;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Protocol;
using Microsoft.Extensions.Logging;

namespace MaxBotKit.Examples.BookingBot.Bot;

/// <summary>
/// Administrator side of the showcase: the approval card buttons (<c>adm:ok:id</c> /
/// <c>adm:no:id</c>) live outside the customer scenario, so this small host handler answers them.
/// Payload parsing is the only navigation here — texts and button captions come from
/// scenario.json through <see cref="ScenarioStrings"/>.
/// </summary>
public sealed class AdminFlow
{
    private readonly IMaxBotApi _api;
    private readonly IBookingStore _store;
    private readonly BookingOptions _booking;
    private readonly CatalogOptions _catalog;
    private readonly ScenarioStrings _strings;
    private readonly ILogger<AdminFlow>? _logger;

    public AdminFlow(
        IMaxBotApi api,
        IBookingStore store,
        BookingOptions booking,
        CatalogOptions catalog,
        ScenarioStrings strings,
        ILogger<AdminFlow>? logger = null)
    {
        _api = api;
        _store = store;
        _booking = booking;
        _catalog = catalog;
        _strings = strings;
        _logger = logger;
    }

    /// <summary>Handles one <c>adm:</c> callback; unknown/foreign payloads are ignored (other handlers own them).</summary>
    public async Task HandleAsync(MessageCallbackUpdate update, CancellationToken cancellationToken = default)
    {
        var payload = update.Callback.Payload;
        if (payload is not { Length: > 4 } || !payload.StartsWith("adm:", StringComparison.Ordinal))
        {
            return;
        }

        var parts = payload.Split(':');
        if (parts is not [ "adm", var verb, var appointmentId ] || string.IsNullOrEmpty(appointmentId))
        {
            return;
        }

        var adminId = update.Callback.User.UserId;
        if (!IsAdmin(adminId))
        {
            await _api.AnswerCallbackAsync(update.Callback.CallbackId, CallbackAnswer.Notify(_strings.Get("text.onlyAdmin")), cancellationToken);
            return;
        }

        var appointment = await _store.FindAsync(appointmentId, cancellationToken);
        if (appointment is null)
        {
            await _api.AnswerCallbackAsync(update.Callback.CallbackId, CallbackAnswer.Notify(_strings.Get("text.notFound")), cancellationToken);
            return;
        }

        if (appointment.Status != AppointmentStatus.PendingReview)
        {
            await _api.AnswerCallbackAsync(update.Callback.CallbackId, CallbackAnswer.Notify(_strings.Get("text.handled")), cancellationToken);
            return;
        }

        var approve = verb == "ok";
        appointment.Status = approve ? AppointmentStatus.Confirmed : AppointmentStatus.Declined;
        appointment.ReminderSent = false;
        if (!approve)
        {
            appointment.Note = "declined-by-admin";
        }

        await _store.SaveAsync(appointment, cancellationToken);
        _logger?.LogInformation("Booking {Id} {Result} by admin {Admin}", appointment.Id, approve ? "confirmed" : "declined", adminId);

        var serviceLine = BookingFormat.ServiceLine(_catalog, _booking, _strings, appointment);
        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["businessName"] = _strings.Get("businessName"),
            ["serviceLine"] = serviceLine,
            ["customerName"] = appointment.CustomerName,
        };

        var cardKey = approve ? "text.approvedCard" : "text.declinedCard";
        await _api.AnswerCallbackAsync(
            update.Callback.CallbackId,
            CallbackAnswer.Edit(NewMessageBody.FromText(_strings.Format(cardKey, tokens))),
            cancellationToken);

        var customerKey = approve ? "text.confirmedCustomer" : "text.declinedCustomer";
        await _api.SendMessageAsync(
            SendMessageRequest.ToUser(appointment.CustomerUserId),
            NewMessageBody.FromText(_strings.Format(customerKey, tokens)),
            cancellationToken);
    }

    private bool IsAdmin(long userId) =>
        _booking.AdminUserIds.Contains(userId)
        || (_booking.DemoMode && _booking.AdminUserIds.Count == 0);
}
