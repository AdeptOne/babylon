using MaxBotKit.Examples.BookingBot.Data;

namespace MaxBotKit.Examples.BookingBot.Domain;

/// <summary>
/// Pure slot arithmetic: turns business working hours + busy ranges into free slot starts.
/// No I/O, no clocks — everything a dialog needs to show a schedule is testable here.
/// </summary>
public static class ScheduleCalculator
{
    /// <summary>
    /// Generates free slot starts (Unix seconds UTC) for one calendar day of a master.
    /// </summary>
    /// <param name="date">Local business date.</param>
    /// <param name="openMinute">Opening time, minutes since local midnight.</param>
    /// <param name="closeMinute">Closing time, minutes since local midnight.</param>
    /// <param name="stepMinute">Grid step between slot starts.</param>
    /// <param name="durationMinutes">Service duration; a slot must end before closing time.</param>
    /// <param name="busyRanges">Busy (start, end) Unix-second ranges of the master for that day.</param>
    /// <param name="nowUtc">Current moment.</param>
    /// <param name="timeZone">Business time zone.</param>
    /// <param name="minLeadMinutes">A slot must start at least this many minutes after now.</param>
    public static IReadOnlyList<long> GenerateSlots(
        DateOnly date,
        int openMinute,
        int closeMinute,
        int stepMinute,
        int durationMinutes,
        IReadOnlyList<(long StartUnix, long EndUnix)> busyRanges,
        DateTimeOffset nowUtc,
        TimeZoneInfo timeZone,
        int minLeadMinutes)
    {
        if (stepMinute <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stepMinute));
        }

        if (durationMinutes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(durationMinutes));
        }

        var result = new List<long>();
        var leadUtcUnix = nowUtc.ToUnixTimeSeconds() + (minLeadMinutes * 60L);

        for (var minute = openMinute; minute + durationMinutes <= closeMinute; minute += stepMinute)
        {
            var startUtc = ToUtc(date, minute, timeZone);
            if (startUtc < leadUtcUnix)
            {
                continue;
            }

            var endUtc = startUtc + (durationMinutes * 60L);
            var overlaps = false;
            foreach (var (busyStart, busyEnd) in busyRanges)
            {
                if (startUtc < busyEnd && busyStart < endUtc)
                {
                    overlaps = true;
                    break;
                }
            }

            if (!overlaps)
            {
                result.Add(startUtc);
            }
        }

        return result;
    }

    /// <summary>Whether a [start,end) interval overlaps any of the busy ranges.</summary>
    public static bool OverlapsAny(long startUnix, long endUnix, IReadOnlyList<(long StartUnix, long EndUnix)> busyRanges)
    {
        foreach (var (busyStart, busyEnd) in busyRanges)
        {
            if (startUnix < busyEnd && busyStart < endUnix)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Converts a local business date + minutes-midnight to Unix seconds UTC.</summary>
    public static long ToUtc(DateOnly date, int minuteOfDay, TimeZoneInfo timeZone)
    {
        var local = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Unspecified).AddMinutes(minuteOfDay);
        return new DateTimeOffset(local, timeZone.GetUtcOffset(local)).ToUnixTimeSeconds();
    }

    /// <summary>Converts Unix seconds UTC to local business time.</summary>
    public static DateTimeOffset ToLocal(long unixSeconds, TimeZoneInfo timeZone)
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        return utc.ToOffset(timeZone.GetUtcOffset(utc));
    }

    /// <summary>Converts Unix seconds UTC to the local business calendar date.</summary>
    public static DateOnly ToLocalDate(long unixSeconds, TimeZoneInfo timeZone) =>
        DateOnly.FromDateTime(ToLocal(unixSeconds, timeZone).DateTime);

    /// <summary>"today, tomorrow, …" local dates that still have at least one free slot for the given master/service.</summary>
    public static async Task<IReadOnlyList<DateOnly>> GetOpenDaysAsync(
        string masterId,
        int durationMinutes,
        BookingConfigurationSnapshot config,
        IBookingStore store,
        TimeProvider clock,
        int count,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = clock.GetUtcNow();
        var today = ToLocalDate(nowUtc.ToUnixTimeSeconds(), config.TimeZone);
        var days = new List<DateOnly>(count);

        for (var i = 0; i < config.MaxDaysAhead && days.Count < count; i++)
        {
            var date = today.AddDays(i);
            var (dayStart, dayEnd) = LocalDayUnixRange(date, config.TimeZone);
            var busy = await store.GetBusyRangesAsync(masterId, dayStart, dayEnd, cancellationToken: cancellationToken);
            var slots = GenerateSlots(date, config.OpenMinute, config.CloseMinute, config.SlotStepMinutes, durationMinutes, busy, nowUtc, config.TimeZone, config.MinLeadMinutes);
            if (slots.Count > 0)
            {
                days.Add(date);
            }
        }

        return days;

        static (long Start, long End) LocalDayUnixRange(DateOnly date, TimeZoneInfo tz)
        {
            var start = ToUtc(date, 0, tz);
            return (start, start + 24 * 3600);
        }
    }

    /// <summary>Flat configuration snapshot consumed by pure helpers (decouples them from DI/options lifetimes).</summary>
    public sealed record BookingConfigurationSnapshot(
        TimeZoneInfo TimeZone,
        int OpenMinute,
        int CloseMinute,
        int SlotStepMinutes,
        int MinLeadMinutes,
        int MaxDaysAhead);
}
