using MaxBotKit;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Domain;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// Reminder-scan tests. This is the method Hangfire invokes every minute; the tests call it
/// directly with a fake clock, so no timer or Hangfire storage is involved.
/// </summary>
public class ReminderTests
{
    private static long UnixAt(int hoursFromBase, TestApp app) =>
        app.Clock.GetUtcNow().ToUnixTimeSeconds() + (hoursFromBase * 3600);

    [Fact]
    public async Task Due_reminder_is_sent_once_and_marked()
    {
        await using var app = new TestApp();
        // Starts in 2.5 h, reminder lead 3 h → due right now.
        var appointment = await app.SeedAsync(startUnix: UnixAt(2, app) + (30 * 60));

        var sent = await app.Reminders.ScanAndSendDueAsync();
        Assert.Equal(1, sent);
        Assert.Contains(app.Api.Sent, m => m.TargetUserId == TestApp.CustomerId && m.Text!.Contains("Напоминание"));
        Assert.True((await app.Store.FindAsync(appointment.Id))!.ReminderSent);

        // Second tick: nothing new.
        Assert.Equal(0, await app.Reminders.ScanAndSendDueAsync());
    }

    [Fact]
    public async Task Not_yet_due_stays_quiet_until_the_clock_advances()
    {
        await using var app = new TestApp();
        var appointment = await app.SeedAsync(startUnix: UnixAt(10, app)); // due in 7 h (lead 3 h)

        Assert.Equal(0, await app.Reminders.ScanAndSendDueAsync());
        Assert.False((await app.Store.FindAsync(appointment.Id))!.ReminderSent);

        app.Clock.Advance(TimeSpan.FromHours(8));
        Assert.Equal(1, await app.Reminders.ScanAndSendDueAsync());
        Assert.True((await app.Store.FindAsync(appointment.Id))!.ReminderSent);
    }

    [Fact]
    public async Task Pending_review_bookings_get_no_reminder()
    {
        await using var app = new TestApp();
        await app.SeedAsync(status: AppointmentStatus.PendingReview, startUnix: UnixAt(1, app));
        Assert.Equal(0, await app.Reminders.ScanAndSendDueAsync());
    }

    [Fact]
    public async Task Started_bookings_are_not_reminded_beyond_the_point()
    {
        await using var app = new TestApp();
        // Started 10 minutes ago (unsent reminder must not arrive late).
        await app.SeedAsync(startUnix: app.Clock.GetUtcNow().ToUnixTimeSeconds() - 600);
        Assert.Equal(0, await app.Reminders.ScanAndSendDueAsync());
    }

    [Fact]
    public async Task Delivery_failure_marks_sent_to_avoid_retry_hammering()
    {
        await using var app = new TestApp();
        var appointment = await app.SeedAsync(startUnix: UnixAt(2, app));

        app.Api.OnSend = (_, _) => Task.FromException(
            new MaxApiException("user blocked the bot", isTransient: false));

        Assert.Equal(0, await app.Reminders.ScanAndSendDueAsync());
        Assert.True((await app.Store.FindAsync(appointment.Id))!.ReminderSent);
    }

    [Fact]
    public async Task Finished_appointments_auto_complete()
    {
        await using var app = new TestApp();
        // Ended more than 30 minutes ago.
        var appointment = await app.SeedAsync(startUnix: app.Clock.GetUtcNow().ToUnixTimeSeconds() - (2 * 3600));

        await app.Reminders.ScanAndSendDueAsync();
        Assert.Equal(AppointmentStatus.Completed, (await app.Store.FindAsync(appointment.Id))!.Status);
    }

    [Fact]
    public async Task Reminder_disabled_by_config_is_silent_but_still_completes()
    {
        await using var app = new TestApp(o => o.ReminderHoursBefore = 0);
        var due = await app.SeedAsync(startUnix: UnixAt(1, app));
        var stale = await app.SeedAsync(startUnix: app.Clock.GetUtcNow().ToUnixTimeSeconds() - 7200);

        Assert.Equal(0, await app.Reminders.ScanAndSendDueAsync());
        Assert.Equal(AppointmentStatus.Completed, (await app.Store.FindAsync(stale.Id))!.Status);
        Assert.Equal(AppointmentStatus.Confirmed, (await app.Store.FindAsync(due.Id))!.Status);
    }

    [Fact]
    public async Task Reminder_card_carries_one_tap_cancel_and_reschedule()
    {
        await using var app = new TestApp();
        var appointment = await app.SeedAsync(startUnix: UnixAt(2, app));

        await app.Reminders.ScanAndSendDueAsync();
        var message = app.Api.Sent.Single(m => m.Text!.Contains("Напоминание"));
        Assert.Contains(message.Buttons, b => b.Payload == $"bk:no:{appointment.Id}");
        Assert.Contains(message.Buttons, b => b.Payload == $"bk:mv:{appointment.Id}");
    }
}
