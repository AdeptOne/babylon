using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Domain;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// End-to-end dialog tests of the no-code showcase: the bot is driven exclusively through the
/// scenario engine, buttons are pressed by their scenario.json labels, and every asserted text
/// is a scenario.json string — proving the dialog itself is data, not code.
/// </summary>
public class ScenarioFlowTests
{
    // ─── happy path ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Full_flow_books_and_confirms_in_demo_mode()
    {
        await using var app = await TestApp.CreateAsync();
        await app.SendTextAsync(TestApp.CustomerId, "/start");

        // The main menu and its buttons come verbatim from scenario.json.
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Label == "🗓 Записаться");
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Label == "ℹ️ О нас");

        await app.PressLabelAsync("🗓 Записаться");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "✂️ Стрижка — 1 500 ₽");

        await app.PressLabelAsync("✂️ Стрижка —");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "👤 Анна");

        await app.PressLabelAsync("👤 Анна");
        await app.PressLabelAsync("05.03");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "🕒 10:00");

        await app.PressLabelAsync("🕒 10:00");
        var confirm = Assert.Single(app.Api.CurrentKeyboard, b => b.Label == "✅ Подтвердить запись");
        Assert.NotNull(confirm);

        await app.PressLabelAsync("✅ Подтвердить запись");
        ScenarioAssert.SentContains(app.Api, "Как вас зовут?");
        await app.SendTextAsync(TestApp.CustomerId, "Иван Петров");
        ScenarioAssert.SentContains(app.Api, "Поделиться телефоном");
        await app.SendContactAsync(TestApp.CustomerId, "+79991234567");

        // Booking persisted as pending; demo admin card and the closing note are scenario texts.
        var appointment = Assert.Single(await app.Store.ListActiveForCustomerAsync(TestApp.CustomerId, app.Clock.GetUtcNow().ToUnixTimeSeconds()));
        Assert.Equal(AppointmentStatus.PendingReview, appointment.Status);
        Assert.Equal("Иван Петров", appointment.CustomerName);
        Assert.Equal(45, appointment.DurationMinutes);
        ScenarioAssert.SentContains(app.Api, "Новая заявка");
        ScenarioAssert.SentContains(app.Api, "Демо-режим");
        ScenarioAssert.SentContains(app.Api, "Заявка отправлена");

        // Admin confirms (payload built from the stored id, buttons live on the admin card).
        await app.PressAsync($"adm:ok:{appointment.Id}");
        var reloaded = await app.Store.FindAsync(appointment.Id);
        Assert.Equal(AppointmentStatus.Confirmed, reloaded!.Status);
        ScenarioAssert.SentContains(app.Api, "Запись подтверждена");
    }

    [Fact]
    public async Task Booked_slot_is_not_offered_to_other_users()
    {
        await using var app = await TestApp.CreateAsync();

        // User 202 books tomorrow 10:00 first.
        await app.BookThroughFlowAsync(TestApp.OtherUserId);

        // Our customer drives to the same date: the slot is gone from the engine-rendered menu.
        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        await app.PressLabelAsync("👤 Анна");
        await app.PressLabelAsync("05.03");
        Assert.DoesNotContain(app.Api.CurrentKeyboard, b => b.Label == "🕒 10:00");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "🕒 11:00");
    }

    [Fact]
    public async Task Slot_taken_between_menu_and_confirm_gets_a_friendly_answer()
    {
        await using var app = await TestApp.CreateAsync();

        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        await app.PressLabelAsync("👤 Анна");
        await app.PressLabelAsync("05.03");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "🕒 10:00");

        // Someone seizes the slot while our user is mid-dialog (stale menu).
        var taken = await app.SeedAsync(
            startUnix: ScheduleCalculator.ToUtc(new DateOnly(2026, 3, 5), 10 * 60, TimeZoneInfo.Utc),
            customerUserId: TestApp.OtherUserId);

        await app.PressLabelAsync("🕒 10:00");
        await app.PressLabelAsync("✅ Подтвердить запись");
        await app.SendTextAsync(TestApp.CustomerId, "Иван Петров");
        await app.SendContactAsync(TestApp.CustomerId, "+79991234567");

        // The record sink refuses with the scenario text (plain message: the refusal happens on
        // the contact-message path, where there is no callback to toast); nothing is booked.
        ScenarioAssert.SentContains(app.Api, "Слот только что заняли");
        Assert.Equal(AppointmentStatus.Confirmed, (await app.Store.FindAsync(taken.Id))!.Status);
        Assert.Empty(await app.Store.ListActiveForCustomerAsync(TestApp.CustomerId, app.Clock.GetUtcNow().ToUnixTimeSeconds()));
    }

    // ─── admin ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Non_admin_pressing_approve_is_rejected()
    {
        await using var app = await TestApp.CreateAsync(o =>
        {
            o.DemoMode = false;
            o.AdminUserIds = new List<long> { 999 };
        });

        var appointment = await app.BookThroughFlowAsync();
        Assert.Equal(AppointmentStatus.PendingReview, appointment.Status);

        // The request card went to the configured admin, not the customer.
        Assert.Contains(app.Api.Sent, m => m.TargetUserId == 999 && m.Text!.Contains("Новая заявка", StringComparison.Ordinal));

        await app.PressAsync($"adm:ok:{appointment.Id}", TestApp.OtherUserId);
        ScenarioAssert.NotifiedContains(app.Api, "только для администратора");
        Assert.Equal(AppointmentStatus.PendingReview, (await app.Store.FindAsync(appointment.Id))!.Status);

        await app.PressAsync($"adm:ok:{appointment.Id}", 999);
        Assert.Equal(AppointmentStatus.Confirmed, (await app.Store.FindAsync(appointment.Id))!.Status);
        ScenarioAssert.SentContains(app.Api, "Запись подтверждена");
    }

    [Fact]
    public async Task Decline_notifies_the_customer_and_frees_the_slot()
    {
        await using var app = await TestApp.CreateAsync();
        var appointment = await app.BookThroughFlowAsync();

        await app.PressAsync($"adm:no:{appointment.Id}");
        Assert.Equal(AppointmentStatus.Declined, (await app.Store.FindAsync(appointment.Id))!.Status);
        ScenarioAssert.SentContains(app.Api, "Не удалось подтвердить");

        // The same slot is offered again.
        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        await app.PressLabelAsync("👤 Анна");
        await app.PressLabelAsync("05.03");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "🕒 10:00");
    }

    [Fact]
    public async Task Second_admin_press_reports_the_booking_as_already_handled()
    {
        await using var app = await TestApp.CreateAsync();
        var appointment = await app.BookAndConfirmAsync();

        await app.PressAsync($"adm:ok:{appointment.Id}");
        ScenarioAssert.NotifiedContains(app.Api, "уже обработана");
    }

    [Fact]
    public async Task Admin_press_for_unknown_booking_is_answered_politely()
    {
        await using var app = await TestApp.CreateAsync();

        await app.PressAsync("adm:ok:ghost-id");
        ScenarioAssert.NotifiedContains(app.Api, "Заявка не найдена");
    }

    // ─── scenario semantics ──────────────────────────────────────────────────────

    [Fact]
    public async Task Services_with_restricted_masters_offer_only_their_own_people()
    {
        await using var app = await TestApp.CreateAsync();

        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("🪒 Борода —");

        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "👤 Павел");
        Assert.DoesNotContain(app.Api.CurrentKeyboard, b => b.Label == "👤 Анна");
    }

    [Fact]
    public async Task Question_node_retries_invalid_names_and_survives()
    {
        await using var app = await TestApp.CreateAsync();

        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        await app.PressLabelAsync("👤 Анна");
        await app.PressLabelAsync("05.03");
        await app.PressLabelAsync("🕒 10:00");
        await app.PressLabelAsync("✅ Подтвердить запись");

        // Digits in the name fail the scenario's validation pattern → the scenario's retry text.
        await app.SendTextAsync(TestApp.CustomerId, "123");
        ScenarioAssert.SentContains(app.Api, "имя без цифр");

        await app.SendTextAsync(TestApp.CustomerId, "Иван Петров");
        await app.SendContactAsync(TestApp.CustomerId, "+79991234567");
        var active = await app.Store.ListActiveForCustomerAsync(TestApp.CustomerId, app.Clock.GetUtcNow().ToUnixTimeSeconds());
        Assert.Equal("Иван Петров", Assert.Single(active).CustomerName);
    }

    [Fact]
    public async Task Capture_timeout_gives_up_gracefully_on_the_next_scan()
    {
        await using var app = await TestApp.CreateAsync();

        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        await app.PressLabelAsync("👤 Анна");
        await app.PressLabelAsync("05.03");
        await app.PressLabelAsync("🕒 10:00");
        await app.PressLabelAsync("✅ Подтвердить запись");
        await app.SendTextAsync(TestApp.CustomerId, "Иван Петров");
        // …the contact button is never pressed; the scenario's 10-minute capture timeout elapses.
        app.Clock.Advance(TimeSpan.FromMinutes(11));

        await app.ScanDueAsync();
        ScenarioAssert.SentContains(app.Api, "Не получилось записать");
        Assert.Empty(await app.Store.ListActiveForCustomerAsync(TestApp.CustomerId, app.Clock.GetUtcNow().ToUnixTimeSeconds()));

        // The dialog is fully closed — a fresh /start works.
        await app.SendTextAsync(TestApp.CustomerId, "/start");
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Label == "🗓 Записаться");
    }

    // ─── UX resilience ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Free_text_mid_flow_nudges_to_buttons()
    {
        await using var app = await TestApp.CreateAsync();
        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");

        await app.SendTextAsync(TestApp.CustomerId, "а можно завтра в семь?");
        ScenarioAssert.SentContains(app.Api, "кнопкой");

        // The session survives the nudge — the flow continues where it left off.
        await app.PressLabelAsync("✂️ Стрижка —");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "👤 Анна");
    }

    [Fact]
    public async Task Unknown_button_payload_gets_stale_hint_and_flow_survives()
    {
        await using var app = await TestApp.CreateAsync();
        await app.PressAsync("legacy:whatever:42");
        ScenarioAssert.NotifiedContains(app.Api, "устарела");

        // The bot still works afterwards.
        await app.SendTextAsync(TestApp.CustomerId, "/start");
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Label == "🗓 Записаться");
    }

    [Fact]
    public async Task Start_command_restarts_the_flow_midway()
    {
        await using var app = await TestApp.CreateAsync();
        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "👤 Анна");

        await app.SendTextAsync(TestApp.CustomerId, "/start");
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "ℹ️ О нас");
        Assert.DoesNotContain(app.Api.CurrentKeyboard, b => b.Label == "👤 Анна");
    }

    [Fact]
    public async Task Full_day_booked_skips_the_day_in_the_date_picker()
    {
        await using var app = await TestApp.CreateAsync();

        // Occupy every slot of 2026-03-05 for anna (grid 09:00–17:00, step 60).
        var utc = TimeZoneInfo.Utc;
        for (var hour = 9; hour <= 17; hour++)
        {
            await app.SeedAsync(startUnix: ScheduleCalculator.ToUtc(new DateOnly(2026, 3, 5), hour * 60, utc), masterId: "anna");
        }

        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        await app.PressLabelAsync("👤 Анна");

        // The provider (data side) filters the day out; the menu (text side) renders the rest.
        var dateLabels = app.Api.CurrentKeyboard.Select(b => b.Label).ToList();
        Assert.DoesNotContain(dateLabels, l => l.Contains("05.03", StringComparison.Ordinal));
        Assert.Contains(dateLabels, l => l.Contains("06.03", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Empty_service_list_lands_on_the_scenario_fallback_node()
    {
        await using var app = await TestApp.CreateAsync();

        // Full-book anna for the whole visible horizon (14 days × every slot) → date menu empty.
        var utc = TimeZoneInfo.Utc;
        for (var dayOffset = 0; dayOffset <= 14; dayOffset++)
        {
            for (var hour = 9; hour <= 17; hour++)
            {
                await app.SeedAsync(
                    startUnix: ScheduleCalculator.ToUtc(DateOnly.FromDateTime(TestApp.BaseNow.UtcDateTime).AddDays(dayOffset), hour * 60, utc),
                    masterId: "anna");
            }
        }

        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        await app.PressLabelAsync("👤 Анна");

        // The empty dynamic menu falls through to the scenario's noslots message…
        ScenarioAssert.SentContains(app.Api, "свободных окон нет");
        // …which returns the user to the service menu.
        Assert.Contains(app.Api.CurrentKeyboard, b => b.Label == "🪒 Борода — 900 ₽");
    }

    // ─── regression: real MAX addressing semantics (live incident t10) ─────────

    [Fact]
    public async Task BotStarted_greets_the_user_id_not_the_dialog_id()
    {
        await using var app = await TestApp.CreateAsync();

        await app.StartBotAsync(TestApp.CustomerId);

        // bot_started.chat_id is the DIALOG id; POST /messages?user_id=<dialog id> answers
        // 404 error.not.found — the greeting must go to user.user_id instead.
        Assert.Equal(TestApp.CustomerId, app.Api.LastSent.TargetUserId);
        Assert.DoesNotContain(app.Api.Sent, s => s.TargetUserId == TestApp.DialogId);
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Label == "🗓 Записаться");
    }

    [Fact]
    public async Task Dialog_messages_are_answered_to_the_sender_not_the_bot_recipient()
    {
        await using var app = await TestApp.CreateAsync();

        // TextUpdate mirrors a real DM update: recipient.user_id is the BOT itself
        // (the recipient of an incoming message); addressing it yields 403 chat.denied.
        await app.SendTextAsync(TestApp.CustomerId, "/start");

        Assert.Equal(TestApp.CustomerId, app.Api.LastSent.TargetUserId);
        Assert.DoesNotContain(app.Api.Sent, s => s.TargetUserId == TestApp.BotId);
    }
}
