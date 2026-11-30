using System.Globalization;
using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Domain;
using MaxBotKit.Protocol;
using Microsoft.Extensions.Logging;

namespace MaxBotKit.Examples.BookingBot.Scheduling;

/// <summary>
/// Timer callback executed by Hangfire every minute (and safe to call directly in tests):
/// completes finished appointments and sends due reminders. The database is the source of
/// truth — the timer only ticks, so nothing is lost on restart (job lost ⇒ the next tick
/// catches up; reminders are idempotent thanks to <see cref="Appointment.ReminderSent"/>).
/// </summary>
public sealed class ReminderService
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private readonly IMaxBotApi _api;
    private readonly IBookingStore _store;
    private readonly BookingOptions _booking;
    private readonly CatalogOptions _catalog;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReminderService> _logger;

    public ReminderService(
        IMaxBotApi api,
        IBookingStore store,
        BookingOptions booking,
        CatalogOptions catalog,
        TimeProvider clock,
        ILogger<ReminderService> logger)
    {
        _api = api;
        _store = store;
        _booking = booking;
        _catalog = catalog;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>One scheduler tick. Returns the number of reminders sent.</summary>
    public async Task<int> ScanAndSendDueAsync(CancellationToken cancellationToken = default)
    {
        var nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();

        foreach (var stale in await _store.GetStaleConfirmedAsync(nowUnix, cancellationToken: cancellationToken))
        {
            stale.Status = AppointmentStatus.Completed;
            await _store.SaveAsync(stale, cancellationToken);
            _logger.LogInformation("Appointment {Id} auto-completed (time has passed).", stale.Id);
        }

        if (_booking.ReminderHoursBefore <= 0)
        {
            return 0;
        }

        var leadSeconds = _booking.ReminderHoursBefore * 3600L;
        var due = await _store.GetDueRemindersAsync(nowUnix, leadSeconds, cancellationToken: cancellationToken);
        var sent = 0;

        foreach (var appointment in due)
        {
            try
            {
                await _api.SendMessageAsync(
                    SendMessageRequest.ToUser(appointment.CustomerUserId),
                    NewMessageBody.WithKeyboard(ReminderText(appointment, nowUnix), ReminderKeyboard(appointment.Id)),
                    cancellationToken);
                sent++;
            }
            catch (MaxApiException ex)
            {
                // The customer probably blocked the bot. Mark as sent anyway: retrying every
                // minute would hammer the API, and the appointment will auto-complete later.
                _logger.LogWarning(ex, "Could not deliver reminder for appointment {Id}; marking as sent to stop retries.", appointment.Id);
            }

            appointment.ReminderSent = true;
            await _store.SaveAsync(appointment, cancellationToken);
        }

        if (sent > 0)
        {
            _logger.LogInformation("Reminders sent: {Count}.", sent);
        }

        return sent;
    }

    private string ReminderText(Appointment appointment, long nowUnix)
    {
        var service = _catalog.FindService(appointment.ServiceId);
        var master = _catalog.FindMaster(appointment.MasterId);
        var local = ScheduleCalculator.ToLocal(appointment.StartUnix, _booking.GetTimeZone());
        var hoursLeft = Math.Max(1, (int)Math.Round((appointment.StartUnix - nowUnix) / 3600.0, MidpointRounding.AwayFromZero));

        var what = service is null ? appointment.ServiceId : $"{service.Emoji} {service.Title}";
        var who = master is null ? appointment.MasterId : master.Name;

        return
            $"⏰ Напоминание: через ~{hoursLeft} ч — запись в {_booking.BusinessName}\n\n" +
            $"{what} · 👤 {who}\n" +
            $"📅 {local.ToString("ddd, d MMM · HH:mm", Ru)}\n\n" +
            "Не получается? Отмените или перенесите кнопкой 👇";
    }

    private static Keyboard ReminderKeyboard(string appointmentId) =>
        Keyboard.Builder()
            .AddRow(Button.Callback("📅 Перенести", Payloads.MoveOwn(appointmentId)), Button.Callback("❌ Отменить", Payloads.CancelOwn(appointmentId)))
            .Build();
}
