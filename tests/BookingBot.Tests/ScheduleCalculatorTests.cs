using MaxBotKit.Examples.BookingBot.Domain;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

public class ScheduleCalculatorTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    // 2026-03-05, 09:00 UTC opening.
    private static readonly DateOnly Date = new(2026, 3, 5);
    private static readonly DateTimeOffset Morning = new(2026, 3, 5, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Generates_grid_within_working_hours()
    {
        var slots = ScheduleCalculator.GenerateSlots(
            Date, openMinute: 9 * 60, closeMinute: 18 * 60, stepMinute: 60, durationMinutes: 45,
            Array.Empty<(long, long)>(), Morning, Utc, minLeadMinutes: 30);

        // 09,10,...,17 fit (17:00 + 45 <= 18:00); 18:00 doesn't start a slot.
        Assert.Equal(new[] { 9, 10, 11, 12, 13, 14, 15, 16, 17 }, slots.Select(s => ToLocalHour(s)));
    }

    [Fact]
    public void Excludes_slots_that_would_run_past_closing_time()
    {
        // A 120-minute service cannot start after 16:00 (16:00 + 120 = 18:00 exactly is the last).
        var slots = ScheduleCalculator.GenerateSlots(
            Date, 9 * 60, 18 * 60, 60, 120, Array.Empty<(long, long)>(), Morning, Utc, 0);

        Assert.DoesNotContain(slots, s => ToLocalHour(s) > 16);
        Assert.Contains(slots, s => ToLocalHour(s) == 16);
    }

    [Fact]
    public void Skips_slots_inside_the_lead_time()
    {
        // Now = 08:30 UTC, lead 30 min → first allowed start is 09:00; but a slot at 08:00 would be < now.
        var now = new DateTimeOffset(2026, 3, 5, 8, 40, 0, TimeSpan.Zero);
        var slots = ScheduleCalculator.GenerateSlots(
            Date, 9 * 60, 18 * 60, 60, 45, Array.Empty<(long, long)>(), now, Utc, minLeadMinutes: 30);

        // 09:00 is exactly 20 min after now, which is less than the 30 min lead → excluded. 10:00 is the first.
        Assert.Equal(10, ToLocalHour(slots[0]));
    }

    [Fact]
    public void Removes_slots_overlapping_busy_ranges()
    {
        // Book 11:00–11:45 → the 11:00 slot must be gone, 10:00 and 12:00 stay.
        long busyStart = ScheduleCalculator.ToUtc(Date, 11 * 60, Utc);
        long busyEnd = busyStart + 45 * 60;
        var slots = ScheduleCalculator.GenerateSlots(
            Date, 9 * 60, 18 * 60, 60, 45, new[] { (busyStart, busyEnd) }, Morning, Utc, 0);

        Assert.DoesNotContain(slots, s => s == busyStart);
        Assert.Contains(slots, s => s == ScheduleCalculator.ToUtc(Date, 10 * 60, Utc));
        Assert.Contains(slots, s => s == ScheduleCalculator.ToUtc(Date, 12 * 60, Utc));
    }

    [Fact]
    public void OverlapsAny_detects_partial_overlap()
    {
        var busy = new[] { (1_000L, 2_000L) };
        Assert.True(ScheduleCalculator.OverlapsAny(1_500, 2_500, busy)); // left overlap
        Assert.True(ScheduleCalculator.OverlapsAny(1_200, 1_500, busy)); // inside
        Assert.False(ScheduleCalculator.OverlapsAny(2_000, 3_000, busy)); // touches end → no overlap
    }

    [Fact]
    public void ToUtc_and_ToLocal_roundtrip_uses_the_time_zone()
    {
        var moscow = TimeZoneInfo.FindSystemTimeZoneById("UTC");
        long unix = ScheduleCalculator.ToUtc(Date, 9 * 60, moscow);
        var local = ScheduleCalculator.ToLocal(unix, moscow);
        Assert.Equal(9, local.Hour);
        Assert.Equal(Date, ScheduleCalculator.ToLocalDate(unix, moscow));
    }

    private static int ToLocalHour(long unix) => ScheduleCalculator.ToLocal(unix, Utc).Hour;
}
