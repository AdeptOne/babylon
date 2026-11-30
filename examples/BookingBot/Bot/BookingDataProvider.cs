using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Domain;
using MaxBotKit.Scenarios;

namespace MaxBotKit.Examples.BookingBot.Bot;

/// <summary>
/// Pure-data adapter from the booking vertical (SQLite + schedule) to the kit's built-in
/// <c>booking</c> menu provider. Returns ids, ISO dates and "HH:mm" strings only — every label
/// the user sees is produced by the kit provider and the scenario file, never by this class.
/// </summary>
public sealed class BookingDataProvider : IBookingDataProvider
{
    /// <summary>How many date buttons the picker shows at most.</summary>
    public const int DateButtons = 3;

    private readonly IBookingStore _store;
    private readonly CatalogOptions _catalog;
    private readonly TimeProvider _clock;
    private readonly ScheduleCalculator.BookingConfigurationSnapshot _schedule;

    public BookingDataProvider(IBookingStore store, CatalogOptions catalog, BookingOptions booking, TimeProvider clock)
    {
        _store = store;
        _catalog = catalog;
        _clock = clock;
        _schedule = new ScheduleCalculator.BookingConfigurationSnapshot(
            booking.GetTimeZone(), booking.GetOpenMinutes(), booking.GetCloseMinutes(),
            booking.SlotStepMinutes, booking.MinLeadMinutes, booking.MaxDaysAhead);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<BookingMaster>> GetMastersAsync(string serviceId, CancellationToken cancellationToken = default)
    {
        var service = _catalog.FindService(serviceId);
        IReadOnlyList<BookingMaster> masters = service is null
            ? Array.Empty<BookingMaster>()
            : _catalog.MastersFor(service).Select(m => new BookingMaster(m.Id, m.Name)).ToList();
        return Task.FromResult(masters);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetFreeDatesAsync(string serviceId, string masterId, int count, CancellationToken cancellationToken = default)
    {
        var duration = LongestDuration(masterId);
        var days = await ScheduleCalculator.GetOpenDaysAsync(
            masterId, duration, _schedule, _store, _clock, Math.Min(count, DateButtons), cancellationToken);
        return days.Select(d => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BookingSlot>> GetFreeSlotsAsync(string masterId, string date, CancellationToken cancellationToken = default)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, default, out var day))
        {
            return Array.Empty<BookingSlot>();
        }

        var duration = LongestDuration(masterId);
        var zone = _schedule.TimeZone;
        var dayStart = ScheduleCalculator.ToUtc(day, 0, zone);
        var busy = await _store.GetBusyRangesAsync(masterId, dayStart, dayStart + (24 * 3600), cancellationToken: cancellationToken);
        var starts = ScheduleCalculator.GenerateSlots(
            day, _schedule.OpenMinute, _schedule.CloseMinute, _schedule.SlotStepMinutes, duration,
            busy, _clock.GetUtcNow(), zone, _schedule.MinLeadMinutes);

        return starts
            .Select(start => new BookingSlot(
                date,
                ScheduleCalculator.ToLocal(start, zone).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                start))
            .ToList();
    }

    // Conservative availability: a slot must fit the master's longest service, so every service
    // button in the scenario sees a slot grid that is genuinely free for it.
    private int LongestDuration(string masterId) =>
        _catalog.Services
            .Where(s => s.MasterIds.Contains(masterId, StringComparer.Ordinal))
            .Select(s => (int?)s.DurationMinutes)
            .DefaultIfEmpty(60)
            .Max()!.Value;
}
