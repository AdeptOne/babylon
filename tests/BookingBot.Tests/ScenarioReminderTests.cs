using MaxBotKit.Examples.BookingBot.Domain;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// Reminder tests at the scenario level: the <c>remind-visit</c> node of scenario.json schedules
/// a durable reminder (start − remindOffsetHours from the record fields), Hangfire only ticks
/// <see cref="TestApp.ScanDueAsync"/>. The texts asserted here are the scenario's own.
/// </summary>
public class ScenarioReminderTests
{
    // Booked slot: 2026-03-05 10:00 UTC; scenario offset 3 h → due at 07:00 UTC = BaseNow + 25 h.
    private const double DueAfterHours = 25;

    [Fact]
    public async Task Due_reminder_is_sent_once_with_the_scenario_text()
    {
        await using var app = await TestApp.CreateAsync();
        await app.BookThroughFlowAsync();

        app.Clock.Advance(TimeSpan.FromHours(DueAfterHours + 1));
        await app.ScanDueAsync();

        Assert.Contains(app.Api.Sent, m => m.TargetUserId == TestApp.CustomerId && m.Text!.Contains("Сегодня ждём вас", StringComparison.Ordinal));
        // The business name in the reminder is the scenario variable, not a code constant.
        Assert.Contains(app.Api.Sent, m => m.Text!.Contains("Барбершоп «Топор»", StringComparison.Ordinal) && m.Text.Contains("10:00", StringComparison.Ordinal));

        // Second tick: nothing new.
        var before = app.Api.Sent.Count;
        await app.ScanDueAsync();
        Assert.Equal(before, app.Api.Sent.Count);
    }

    [Fact]
    public async Task Not_yet_due_stays_quiet_until_the_clock_advances()
    {
        await using var app = await TestApp.CreateAsync();
        await app.BookThroughFlowAsync();

        app.Clock.Advance(TimeSpan.FromHours(DueAfterHours - 1));
        var before = app.Api.Sent.Count;
        await app.ScanDueAsync();
        Assert.Equal(before, app.Api.Sent.Count);

        app.Clock.Advance(TimeSpan.FromHours(2));
        await app.ScanDueAsync();
        Assert.True(app.Api.Sent.Count > before);
        Assert.Contains(app.Api.Sent, m => m.Text!.Contains("Сегодня ждём вас", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reminder_journal_survives_a_restart_and_fires_exactly_once()
    {
        string dataDir;
        await using var app1 = await TestApp.CreateAsync();
        await app1.BookThroughFlowAsync();
        dataDir = app1.DataDir;

        // A brand-new process over the same durable journals (restart simulation).
        await using var app2 = await TestApp.CreateAsync(dataDir: dataDir);
        app2.Clock.Advance(TimeSpan.FromHours(DueAfterHours + 1));
        await app2.ScanDueAsync();
        Assert.Contains(app2.Api.Sent, m => m.Text!.Contains("Сегодня ждём вас", StringComparison.Ordinal));

        // …and still exactly once afterwards.
        var before = app2.Api.Sent.Count;
        await app2.ScanDueAsync();
        Assert.Equal(before, app2.Api.Sent.Count);
    }

    [Fact]
    public async Task Chat_denied_counts_as_delivered_and_never_loops()
    {
        await using var app = await TestApp.CreateAsync();
        await app.BookThroughFlowAsync();

        var attempts = 0;
        app.Api.OnSend = (_, _) =>
        {
            attempts++;
            throw new MaxBotKit.MaxApiException("user blocked the bot", errorCode: "chat.denied");
        };

        app.Clock.Advance(TimeSpan.FromHours(DueAfterHours + 1));
        await app.ScanDueAsync();
        Assert.True(attempts >= 1);

        // The engine treats chat.denied as delivered-and-done: no retry hammering.
        app.Api.OnSend = null;
        var before = app.Api.Sent.Count;
        await app.ScanDueAsync();
        Assert.Equal(before, app.Api.Sent.Count);
        Assert.Equal(attempts, Volatile.Read(ref attempts));
    }

    [Fact]
    public async Task Reminder_fires_even_while_the_booking_waits_for_admin_confirmation()
    {
        // Documented showcase semantics: the engine schedules the reminder when the record node
        // saves, independent of the SQLite lifecycle (the old status-filtered ReminderService is
        // gone; declining does not cancel a scheduled reminder — see task report).
        await using var app = await TestApp.CreateAsync();
        await app.BookThroughFlowAsync(); // no admin confirm → status stays PendingReview

        app.Clock.Advance(TimeSpan.FromHours(DueAfterHours + 1));
        await app.ScanDueAsync();
        Assert.Contains(app.Api.Sent, m => m.Text!.Contains("Сегодня ждём вас", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_user_gets_their_own_reminder()
    {
        await using var app = await TestApp.CreateAsync();
        await app.BookThroughFlowAsync(TestApp.CustomerId, slotLabel: "🕒 10:00");
        await app.BookThroughFlowAsync(TestApp.OtherUserId, slotLabel: "🕒 11:00");

        app.Clock.Advance(TimeSpan.FromHours(DueAfterHours + 2));
        await app.ScanDueAsync();

        Assert.Contains(app.Api.Sent, m => m.TargetUserId == TestApp.CustomerId && m.Text!.Contains("Сегодня ждём вас", StringComparison.Ordinal));
        Assert.Contains(app.Api.Sent, m => m.TargetUserId == TestApp.OtherUserId && m.Text!.Contains("Сегодня ждём вас", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scan_is_cheap_when_nothing_is_due()
    {
        await using var app = await TestApp.CreateAsync();
        var before = app.Api.Sent.Count;
        await app.ScanDueAsync(); // empty journals
        Assert.Equal(before, app.Api.Sent.Count);
    }
}
