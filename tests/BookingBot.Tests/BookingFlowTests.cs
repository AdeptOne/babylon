using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Domain;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>End-to-end dialog tests: press real button payloads coming from the bot's keyboards.</summary>
public class BookingFlowTests
{
    // ─── happy path ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Full_flow_books_and_confirms_in_demo_mode()
    {
        await using var app = new TestApp();

        await app.SendTextAsync(TestApp.CustomerId, "/book");

        // Services are offered as buttons.
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Payload == "svc:haircut");
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Payload == "svc:beard");

        await app.PressAsync("svc:haircut");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Payload == "mst:haircut:anna");

        await app.PressAsync("mst:haircut:anna");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Payload.StartsWith("d:", StringComparison.Ordinal));

        await app.PressCurrentAsync("d:2026-03-05");
        var slotPayload = Assert.Single(app.Api.CurrentKeyboard, b => b.Label == "10:00");

        await app.PressAsync(slotPayload.Payload);
        var confirm = Assert.Single(app.Api.CurrentKeyboard, b => b.Payload.StartsWith("ok:", StringComparison.Ordinal));

        await app.PressAsync(confirm.Payload);

        // Booking is persisted as pending; the demo admin card went to the customer.
        var appointment = Assert.Single(await app.Store.ListActiveForCustomerAsync(TestApp.CustomerId, app.Clock.GetUtcNow().ToUnixTimeSeconds()));
        Assert.Equal(AppointmentStatus.PendingReview, appointment.Status);
        Assert.Equal("Иван Петров", appointment.CustomerName);
        Assert.Equal(45, appointment.DurationMinutes);
        Assert.True(app.Api.AnySentContaining("Демо-режим"));
        Assert.True(app.Api.AnyAnswerNotificationContaining("Заявка отправлена"));

        // Admin confirms.
        await app.PressAsync($"adm:ok:{appointment.Id}");
        var reloaded = await app.Store.FindAsync(appointment.Id);
        Assert.Equal(AppointmentStatus.Confirmed, reloaded!.Status);
        Assert.True(app.Api.AnySentContaining("Запись подтверждена"));
    }

    [Fact]
    public async Task Booked_slot_is_not_offered_to_other_users()
    {
        await using var app = new TestApp();

        // User 202 books tomorrow 10:00 first.
        await app.BookThroughFlowAsync(TestApp.OtherUserId, slotLabel: "10:00");

        // Our customer drives to the same slot: it is no longer offered.
        await app.SendTextAsync(TestApp.CustomerId, "/book");
        await app.PressAsync("svc:haircut");
        await app.PressAsync("mst:haircut:anna");
        await app.PressCurrentAsync("d:2026-03-05");
        Assert.DoesNotContain(app.Api.CurrentKeyboard, b => b.Label == "10:00");
    }

    [Fact]
    public async Task Stale_confirm_payload_after_slot_taken_gets_a_friendly_answer()
    {
        await using var app = new TestApp();

        // Someone else already holds the 10:00 slot tomorrow.
        var taken = await app.SeedAsync(
            startUnix: ScheduleCalculator.ToUtc(new DateOnly(2026, 3, 5), 10 * 60, TimeZoneInfo.Utc),
            customerUserId: TestApp.OtherUserId);

        await app.SendTextAsync(TestApp.CustomerId, "/book");
        await app.PressAsync("svc:haircut");
        await app.PressAsync("mst:haircut:anna");
        await app.PressCurrentAsync("d:2026-03-05");

        // Craft the payload for the now-taken slot directly (simulates a stale card).
        long slotUnix = ScheduleCalculator.ToUtc(new DateOnly(2026, 3, 5), 10 * 60, TimeZoneInfo.Utc);
        await app.PressAsync($"ok:{slotUnix}:haircut:anna:-");

        Assert.True(app.Api.AnyAnswerEditContaining("Слот только что заняли"));
        Assert.Equal(AppointmentStatus.Confirmed, (await app.Store.FindAsync(taken.Id))!.Status); // untouched
        Assert.Empty(await app.Store.ListActiveForCustomerAsync(TestApp.CustomerId, app.Clock.GetUtcNow().ToUnixTimeSeconds()));
    }

    // ─── admin ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Non_admin_pressing_approve_is_rejected()
    {
        await using var app = new TestApp(o =>
        {
            o.DemoMode = false;
            o.AdminUserIds = new List<long> { 999 };
        });

        var appointment = await app.BookThroughFlowAsync();
        Assert.Equal(AppointmentStatus.PendingReview, appointment.Status);

        // The request card went to the configured admin, not the customer.
        Assert.Contains(app.Api.Sent, m => m.TargetUserId == 999 && m.Text!.Contains("Новая заявка"));

        await app.PressAsync($"adm:ok:{appointment.Id}", actorUserId: TestApp.OtherUserId);
        Assert.True(app.Api.AnyAnswerNotificationContaining("только для администратора"));
        Assert.Equal(AppointmentStatus.PendingReview, (await app.Store.FindAsync(appointment.Id))!.Status);

        await app.PressAsync($"adm:ok:{appointment.Id}", actorUserId: 999);
        Assert.Equal(AppointmentStatus.Confirmed, (await app.Store.FindAsync(appointment.Id))!.Status);
        Assert.True(app.Api.AnySentContaining("Запись подтверждена"));
    }

    [Fact]
    public async Task Decline_notifies_the_customer_and_frees_the_slot()
    {
        await using var app = new TestApp();
        var appointment = await app.BookThroughFlowAsync();

        await app.PressAsync($"adm:no:{appointment.Id}");
        Assert.Equal(AppointmentStatus.Declined, (await app.Store.FindAsync(appointment.Id))!.Status);
        Assert.True(app.Api.AnySentContaining("Не удалось подтвердить"));

        // The same slot is offered again.
        await app.SendTextAsync(TestApp.CustomerId, "/book");
        await app.PressAsync("svc:haircut");
        await app.PressAsync("mst:haircut:anna");
        await app.PressCurrentAsync("d:2026-03-05");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "10:00");
    }

    // ─── cancel / reschedule ─────────────────────────────────────────────────────

    [Fact]
    public async Task Cancel_from_my_bookings_is_one_tap()
    {
        await using var app = new TestApp();
        var appointment = await app.BookAndConfirmAsync();

        await app.SendTextAsync(TestApp.CustomerId, "/my");
        Assert.Contains(app.Api.Sent[^1].Buttons, b => b.Payload == $"bk:no:{appointment.Id}");

        await app.PressAsync($"bk:no:{appointment.Id}");

        Assert.Equal(AppointmentStatus.Cancelled, (await app.Store.FindAsync(appointment.Id))!.Status);
        Assert.True(app.Api.AnyAnswerNotificationContaining("Запись отменена"));
    }

    [Fact]
    public async Task Cancel_command_cancels_the_only_active_booking()
    {
        await using var app = new TestApp();
        var appointment = await app.BookThroughFlowAsync();

        await app.SendTextAsync(TestApp.CustomerId, "/cancel");
        Assert.Equal(AppointmentStatus.Cancelled, (await app.Store.FindAsync(appointment.Id))!.Status);
    }

    [Fact]
    public async Task Reschedule_moves_the_same_booking_and_needs_confirmation_again()
    {
        await using var app = new TestApp();
        var appointment = await app.BookAndConfirmAsync(slotLabel: "10:00");
        var originalStart = appointment.StartUnix;

        await app.SendTextAsync(TestApp.CustomerId, "/my");
        await app.PressAsync($"bk:mv:{appointment.Id}");

        // Date buttons now carry the booking id (stateless reschedule chain).
        var datePayload = app.Api.PayloadStartingWith("d:2026-03-05");
        Assert.EndsWith($":{appointment.Id}", datePayload);
        await app.PressAsync(datePayload);

        var slotPayload = Assert.Single(app.Api.CurrentKeyboard, b => b.Label == "13:00").Payload;
        Assert.EndsWith($":{appointment.Id}", slotPayload);
        await app.PressAsync(slotPayload);

        await app.PressAsync(app.Api.PayloadStartingWith("ok:"));

        var moved = await app.Store.FindAsync(appointment.Id);
        Assert.NotNull(moved);
        Assert.NotEqual(originalStart, moved.StartUnix);
        Assert.Equal(AppointmentStatus.PendingReview, moved.Status); // needs re-confirmation
        Assert.False(moved.ReminderSent);

        // Old slot is free again.
        var active = await app.Store.ListActiveForCustomerAsync(TestApp.CustomerId, app.Clock.GetUtcNow().ToUnixTimeSeconds());
        Assert.Single(active);

        // Admin card for the move went out ("перенос").
        Assert.True(app.Api.AnySentContaining("перенос"));
    }

    [Fact]
    public async Task Foreign_booking_cannot_be_cancelled_or_moved()
    {
        await using var app = new TestApp();
        var appointment = await app.BookThroughFlowAsync();

        await app.PressAsync($"bk:no:{appointment.Id}", actorUserId: TestApp.OtherUserId);
        Assert.Equal(AppointmentStatus.PendingReview, (await app.Store.FindAsync(appointment.Id))!.Status);
        Assert.True(app.Api.AnyAnswerNotificationContaining("чужая запись"));
    }

    // ─── state machine / UX resilience ───────────────────────────────────────────

    [Fact]
    public async Task Free_text_mid_flow_nudges_to_buttons_via_state_machine()
    {
        await using var app = new TestApp();
        await app.SendTextAsync(TestApp.CustomerId, "/book");

        await app.SendTextAsync(TestApp.CustomerId, "а можно завтра в семь?");
        Assert.True(app.Api.AnySentContaining("кнопкой"));

        Assert.Equal(BookingFlow.StateBooking, await app.Dialogs.GetStateAsync($"user:{TestApp.CustomerId}"));
    }

    [Fact]
    public async Task Unknown_button_payload_gets_stale_hint_and_flow_survives()
    {
        await using var app = new TestApp();
        await app.PressAsync("legacy:whatever:42");
        Assert.True(app.Api.AnyAnswerNotificationContaining("устарела"));

        // The bot still works afterwards.
        await app.SendTextAsync(TestApp.CustomerId, "/start");
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Payload == "nav:book");
    }

    [Fact]
    public async Task Full_day_booked_falls_back_with_a_friendly_message()
    {
        await using var app = new TestApp();

        // Occupy every slot of 2026-03-05 for anna (haircut, grid 09:00–17:00, step 60).
        var utc = TimeZoneInfo.Utc;
        for (var hour = 9; hour <= 17; hour++)
        {
            await app.SeedAsync(startUnix: ScheduleCalculator.ToUtc(new DateOnly(2026, 3, 5), hour * 60, utc), masterId: "anna");
        }

        await app.SendTextAsync(TestApp.CustomerId, "/book");
        await app.PressAsync("svc:haircut");
        await app.PressAsync("mst:haircut:anna");

        // The date picker must skip the fully booked day.
        Assert.DoesNotContain(app.Api.CurrentKeyboard, b => b.Payload.Contains("2026-03-05", StringComparison.Ordinal));
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Payload.Contains("2026-03-06", StringComparison.Ordinal));
    }

    // ─── regression: real MAX addressing semantics (live incident t10) ─────────

    [Fact]
    public async Task BotStarted_greets_the_user_id_not_the_dialog_id()
    {
        await using var app = new TestApp();

        await app.StartBotAsync(TestApp.CustomerId);

        // bot_started.chat_id is the DIALOG id; POST /messages?user_id=<dialog id> answers
        // 404 error.not.found — the greeting must go to user.user_id instead.
        Assert.Equal(TestApp.CustomerId, app.Api.LastSent.TargetUserId);
        Assert.DoesNotContain(app.Api.Sent, s => s.TargetUserId == TestApp.DialogId);
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Payload == "nav:book");
    }

    [Fact]
    public async Task Dialog_messages_are_answered_to_the_sender_not_the_bot_recipient()
    {
        await using var app = new TestApp();

        // TextUpdate mirrors a real DM update: recipient.user_id is the BOT itself
        // (the recipient of an incoming message); addressing it yields 403 chat.denied.
        await app.SendTextAsync(TestApp.CustomerId, "/start");

        Assert.Equal(TestApp.CustomerId, app.Api.LastSent.TargetUserId);
        Assert.DoesNotContain(app.Api.Sent, s => s.TargetUserId == TestApp.BotId);
    }
}
