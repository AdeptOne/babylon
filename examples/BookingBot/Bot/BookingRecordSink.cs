using System.Globalization;
using MaxBotKit;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Domain;
using MaxBotKit.Protocol;
using MaxBotKit.Scenarios;
using Microsoft.Extensions.Logging;

namespace MaxBotKit.Examples.BookingBot.Bot;

/// <summary>Thrown when the chosen slot was taken between rendering and confirming.</summary>
public sealed class SlotTakenException : Exception
{
    public SlotTakenException()
        : base("slot already taken")
    {
    }
}

/// <summary>Thrown when the customer already holds a booking at the same moment.</summary>
public sealed class DuplicateBookingException : Exception
{
    public DuplicateBookingException()
        : base("duplicate booking")
    {
    }
}

/// <summary>
/// The <c>record</c> sink of the showcase: the engine's <c>save-booking</c> node calls it, and
/// the business side happens here — free-slot re-check, the SQLite row, the admin approval card.
/// Every user-visible string comes from <see cref="ScenarioStrings"/> (i.e. scenario.json);
/// this class contributes only ids, timestamps and button routing.
/// </summary>
public sealed class BookingRecordSink : IRecordSink
{
    private const int DefaultRemindOffsetHours = 24;

    private readonly IMaxBotApi _api;
    private readonly IBookingStore _store;
    private readonly CatalogOptions _catalog;
    private readonly BookingOptions _booking;
    private readonly ScenarioStrings _strings;
    private readonly TimeProvider _clock;
    private readonly ILogger<BookingRecordSink>? _logger;

    public BookingRecordSink(
        IMaxBotApi api,
        IBookingStore store,
        CatalogOptions catalog,
        BookingOptions booking,
        ScenarioStrings strings,
        TimeProvider clock,
        ILogger<BookingRecordSink>? logger = null)
    {
        _api = api;
        _store = store;
        _catalog = catalog;
        _booking = booking;
        _strings = strings;
        _clock = clock;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Target => "booking";

    /// <inheritdoc />
    public async Task<RecordResult> SaveAsync(
        IReadOnlyDictionary<string, string?> fields,
        ScenarioSession session,
        CancellationToken cancellationToken = default)
    {
        var startUnix = ParseLong(fields.GetValueOrDefault("startUnix"));
        var serviceId = fields.GetValueOrDefault("serviceId") ?? string.Empty;
        var masterId = fields.GetValueOrDefault("masterId") ?? string.Empty;
        var customerName = fields.GetValueOrDefault("customerName") ?? "—";
        var customerUserId = ParseLong(fields.GetValueOrDefault("customerUserId"));
        if (customerUserId <= 0 && long.TryParse(session.UserId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            customerUserId = parsed;
        }

        var service = _catalog.FindService(serviceId);
        var duration = service?.DurationMinutes ?? 60;

        // The menu was rendered minutes ago; re-check availability before we commit (§ race guard).
        var busy = await _store.GetBusyRangesAsync(masterId, startUnix - 24 * 3600, startUnix + (24 * 3600), cancellationToken: cancellationToken);
        if (ScheduleCalculator.OverlapsAny(startUnix, startUnix + (duration * 60L), busy))
        {
            throw new SlotTakenException();
        }

        var mine = await _store.ListActiveForCustomerAsync(customerUserId, _clock.GetUtcNow().ToUnixTimeSeconds(), cancellationToken);
        if (mine.Any(a => a.StartUnix == startUnix && Occupies(a.Status)))
        {
            throw new DuplicateBookingException();
        }

        var appointment = new Appointment
        {
            CustomerUserId = customerUserId,
            CustomerName = customerName,
            ServiceId = serviceId,
            MasterId = masterId,
            StartUnix = startUnix,
            DurationMinutes = duration,
            Status = AppointmentStatus.PendingReview,
            CreatedAtUnix = _clock.GetUtcNow().ToUnixTimeSeconds(),
        };
        await _store.AddAsync(appointment, cancellationToken);
        _logger?.LogInformation("Booking {Id} created: {Service} @ {Master} {Start}", appointment.Id, serviceId, masterId, startUnix);

        await SendAdminCardAsync(appointment, cancellationToken);

        // The custom sink replaces the built-in booking sink, so it computes the reminder moment too.
        var offsetHours = ParseLong(fields.GetValueOrDefault("remindOffsetHours"));
        if (offsetHours <= 0)
        {
            offsetHours = DefaultRemindOffsetHours;
        }

        return new RecordResult(
            appointment.Id,
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["remindAtUnix"] = (startUnix - (offsetHours * 3600L)).ToString(CultureInfo.InvariantCulture),
            });
    }

    private async Task SendAdminCardAsync(Appointment appointment, CancellationToken cancellationToken)
    {
        var targets = _booking.AdminUserIds.Count > 0
            ? _booking.AdminUserIds.ToList()
            : new List<long> { appointment.CustomerUserId };
        var demoCard = _booking.AdminUserIds.Count == 0;

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["businessName"] = _strings.Get("businessName"),
            ["serviceLine"] = ServiceLine(appointment),
            ["customerName"] = appointment.CustomerName,
        };

        var text = _strings.Format("text.adminCard", tokens);        if (demoCard)
        {
            text += _strings.Get("text.adminCardDemo");
        }

        var keyboard = Keyboard.Builder()
            .AddRow(
                Button.Callback(_strings.Get("text.adminApproveButton"), $"adm:ok:{appointment.Id}"),
                Button.Callback(_strings.Get("text.adminDeclineButton"), $"adm:no:{appointment.Id}"))
            .Build();

        foreach (var target in targets)
        {
            await _api.SendMessageAsync(SendMessageRequest.ToUser(target), NewMessageBody.WithKeyboard(text, keyboard), cancellationToken);
        }
    }

    /// <summary>Human-readable service · master · time line — template lives in scenario.json.</summary>
    internal string ServiceLine(Appointment appointment) => BookingFormat.ServiceLine(_catalog, _booking, _strings, appointment);

    private static bool Occupies(AppointmentStatus status) => Appointment.OccupiesSlot(status);

    private static long ParseLong(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
}

/// <summary>Locale-aware rendering of booking data: formats come from culture, words from scenario.json.</summary>
internal static class BookingFormat
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string ServiceLine(CatalogOptions catalog, BookingOptions booking, ScenarioStrings strings, Appointment appointment)
    {
        var service = catalog.FindService(appointment.ServiceId);
        var master = catalog.FindMaster(appointment.MasterId);
        var when = ScheduleCalculator.ToLocal(appointment.StartUnix, booking.GetTimeZone()).ToString("ddd, d MMM · HH:mm", Ru);
        return strings.Format("text.serviceLine", new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["emoji"] = service?.Emoji ?? string.Empty,
            ["title"] = service?.Title ?? appointment.ServiceId,
            ["master"] = master?.Name ?? appointment.MasterId,
            ["when"] = when,
        });
    }
}
