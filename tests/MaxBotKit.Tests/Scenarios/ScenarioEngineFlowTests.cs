using MaxBotKit.Protocol;
using MaxBotKit.Scenarios;
using Xunit;

namespace MaxBotKit.Tests;

/// <summary>Full dialogues through the engine on the fake transport (§5/§6, acceptance D2/D5–D10).</summary>
public class ScenarioEngineFlowTests
{
    // ---- D1: the untouched §11 file loads without errors (the capture gap was closed by t23:
    // the spec's ask-phone now carries the success edge `next`, so no W121 remains — D13).

    [Fact]
    public void D1_booking_example_loads_clean()
    {
        using var h = new ScenarioHarness();

        var outcome = h.Load(ScenarioFixtures.BookingOriginal);

        Assert.True(outcome.Success, outcome.DiagnosticsText);
        // t23 closed the capture gap: §11 ask-phone has "next": "remind-day-before",
        // every node is reachable, W121 = 0.
        Assert.DoesNotContain(outcome.Diagnostics, d => d.Code == "W121");
    }

    // ---- D2: end-to-end happy path → record row + reminder due = start − 24 h + ≤7-wide keyboards.

    [Fact]
    public void Booking_example_with_capture_next_has_no_unreachable_nodes()
    {
        using var h = new ScenarioHarness();

        var outcome = h.Load(ScenarioFixtures.BookingExample);

        Assert.True(outcome.Success, outcome.DiagnosticsText);
        // With ask-phone → next: remind-day-before the W121 gap disappears entirely.
        Assert.DoesNotContain(outcome.Diagnostics, d => d.Code == "W121");
    }

    [Fact]
    public async Task Capture_success_alias_is_accepted()
    {
        using var h = new ScenarioHarness();
        const string Json = """
            { "schemaVersion": 1, "id": "cap2", "entry": "start",
              "nodes": [
                { "id": "start", "type": "start", "next": "ask" },
                { "id": "ask", "type": "capture", "kind": "contact", "text": "?", "buttonText": "📱",
                  "saveTo": { "phone": "phone" }, "success": "ok" },
                { "id": "ok", "type": "end", "text": "phone {{phone}}" } ] }
            """;
        Assert.True(h.Load(Json).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        await h.Engine.ProcessMessageAsync(ScenarioHarness.ContactUpdate(
            """{ "payload": { "max_info": { "phone": "+79001234567" } } }"""));

        Assert.Equal("phone +79001234567", h.Api.Last.Text);
    }

    [Fact]
    public async Task D2_booking_happy_path_produces_record_and_reminder_rows()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.BookingExample).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        Assert.Contains("Барбершоп «Топор»", h.Api.Sent[0].Text); // greet arrives before the menu
        Assert.Equal(2, h.Api.Last.RowCount); // main-menu

        await h.PressAsync(0, 0);            // Записаться → choose-service (4 rows)
        Assert.Equal(4, h.Api.Last.RowCount);
        await h.PressAsync(0, 0);            // Стрижка (save serviceId) → choose-master (3 rows)
        await h.PressAsync(0, 0);            // Анна (save masterId) → choose-date (2 dates, batched ≤7/row → 1 row)
        Assert.Equal(1, h.Api.Last.RowCount);
        Assert.Equal(2, h.Api.Last.Keyboard[0].Count);
        await h.PressAsync(0, 0);            // 2026-03-05 → choose-slot (2 slots in one row + rowsTail row)
        Assert.Equal(2, h.Api.Last.RowCount);
        Assert.All(h.Api.Last.Keyboard, row => Assert.True(row.Count <= 7));
        await h.PressAsync(0, 0);            // 10:00 → confirm-booking

        Assert.Contains("10:00", h.Api.Last.Text);
        Assert.Contains("2026-03-05", h.Api.Last.Text);
        await h.PressAsync(0, 0);            // Подтвердить → save-booking → is-returning → ask-name

        Assert.Contains("Как вас зовут?", h.Api.Last.Text);

        await h.Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate("Иван Петров")); // valid name
        Assert.Equal(RequestContactButtonType, h.Api.Last.Keyboard[0][0].Type);          // ask-phone capture

        await h.Engine.ProcessMessageAsync(ScenarioHarness.ContactUpdate(
            """{ "type": "contact", "payload": { "max_info": { "name": "Иван", "phone": "+79991234567" } } }"""));
        Assert.Contains("Заявка отправлена", h.Api.Last.Text); // done (reminder scheduled before end)

        var reminders = await ReadRemindersAsync(h);
        var reminder = Assert.Single(reminders);
        Assert.Equal(DemoBookingData.Slot1 - 24 * 3600, reminder.DueUnix);
        Assert.Contains("Барбершоп", reminder.Text);
        Assert.False(reminder.Sent);

        // The demo clock sits after the due moment → a scan delivers exactly once.
        h.Api.Clear();
        await h.Engine.ScanDueAsync();
        await h.Engine.ScanDueAsync();
        Assert.Single(h.Api.Sent, m => m.Text!.Contains("Завтра запись"));
        Assert.True((await ReadRemindersAsync(h))[0].Sent);

        var recordRows = await ReadRecordsAsync(h);
        var record = Assert.Single(recordRows);
        Assert.Equal("booking", record.Target);
        Assert.Contains("haircut", record.FieldsJson);
        Assert.Contains("anna", record.FieldsJson);
    }

    private const string RequestContactButtonType = "request_contact";

    // ---- D5: deterministic first-match; E132 blocks load when else is absent (validator test covers load).

    [Fact]
    public async Task D5_condition_picks_the_first_matching_branch()
    {
        using var h = new ScenarioHarness();
        const string Json = """
            { "schemaVersion": 1, "id": "c5", "entry": "start", "vars": { "plan": "pro" },
              "nodes": [
                { "id": "start", "type": "start", "next": "c" },
                { "id": "c", "type": "condition",
                  "branches": [ { "when": { "var": "plan", "op": "eq", "value": "pro" }, "goto": "first" },
                                { "when": { "var": "plan", "op": "contains", "value": "o" }, "goto": "second" } ],
                  "else": "fallback" },
                { "id": "first", "type": "end", "text": "FIRST" },
                { "id": "second", "type": "end", "text": "SECOND" },
                { "id": "fallback", "type": "end", "text": "FB" } ] }
            """;
        Assert.True(h.Load(Json).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());

        Assert.Equal("FIRST", h.Api.Last.Text);
    }

    // ---- t29: `in` must honour the JSON array in `value` (§7.5). The golden condition-else
    // trace caught that the scalar-expected null guard ran before case "in", so array values
    // never matched. Doc == engine == TS mirror == trace after this fix.

    [Theory]
    [InlineData("b", "HIT")]    // string item in ["a","b",2,true] matches b
    [InlineData("c", "ELSE")]   // …and c does not match
    [InlineData("2", "HIT")]    // number items compare by raw text
    [InlineData("true", "HIT")] // bool items compare as "true"/"false"
    public async Task T29_in_operator_matches_the_value_array(string actual, string expectedBranch)
    {
        using var h = new ScenarioHarness();
        var json = """
            { "schemaVersion": 1, "id": "cin", "entry": "start", "vars": { "v": "__V__" },
              "nodes": [ __NODES__ ] }
            """.Replace("__V__", actual);
        json = json.Replace("__NODES__", """
            { "id": "start", "type": "start", "next": "c" },
            { "id": "c", "type": "condition",
              "branches": [ { "when": { "var": "v", "op": "in", "value": ["a", "b", 2, true] }, "goto": "hit" } ],
              "else": "els" },
            { "id": "hit", "type": "end", "text": "HIT" },
            { "id": "els", "type": "end", "text": "ELSE" }
            """);
        Assert.True(h.Load(json).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());

        Assert.Equal(expectedBranch, h.Api.Last.Text);
    }

    [Fact]
    public async Task T29_in_with_scalar_value_is_rejected_by_the_validator()
    {
        // §7.5: `in` takes an array. Scalar value never loads (E132), so the engine's scalar
        // branch is defensive only — doc == validator == engine == TS mirror.
        using var h = new ScenarioHarness();
        const string Json = """
            { "schemaVersion": 1, "id": "cineq", "entry": "start", "vars": { "v": "x" },
              "nodes": [
                { "id": "start", "type": "start", "next": "c" },
                { "id": "c", "type": "condition",
                  "branches": [ { "when": { "var": "v", "op": "in", "value": "x" }, "goto": "hit" } ],
                  "else": "els" },
                { "id": "hit", "type": "end", "text": "HIT" },
                { "id": "els", "type": "end", "text": "ELSE" } ] }
            """;
        var outcome = h.Load(Json);

        Assert.False(outcome.Success);
        Assert.Contains(outcome.Errors, d => d.Code == "E132");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task T29_contains_operator_matches_substrings()
    {
        using var h = new ScenarioHarness();
        const string Json = """
            { "schemaVersion": 1, "id": "ctn", "entry": "start", "vars": { "plan": "pro" },
              "nodes": [
                { "id": "start", "type": "start", "next": "c" },
                { "id": "c", "type": "condition",
                  "branches": [ { "when": { "var": "plan", "op": "contains", "value": "ro" }, "goto": "hit" } ],
                  "else": "els" },
                { "id": "hit", "type": "end", "text": "HIT" },
                { "id": "els", "type": "end", "text": "ELSE" } ] }
            """;
        Assert.True(h.Load(Json).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());

        Assert.Equal("HIT", h.Api.Last.Text);
    }

    // ---- D6: three invalid answers close via onFail; a valid answer writes a visible var.

    [Fact]
    public async Task D6_question_retries_then_onFail()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.QuestionRetry).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        await h.Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate("1"));
        await h.Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate("2"));
        await h.Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate("3"));

        Assert.Equal("мало", h.Api.Last.Text); // maxRetries=2 → 3rd invalid trips onFail
    }

    [Fact]
    public async Task D6_valid_answer_writes_variable_visible_to_next_node()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.QuestionRetry).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        await h.Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate("Мария"));

        Assert.Equal("Привет, Мария", h.Api.Last.Text);
    }

    // ---- D7: contact → phone var; text → onSkip; silence → onTimeout.

    [Fact]
    public async Task D7_contact_writes_phone_variable()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.CaptureTimer).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        await h.Engine.ProcessMessageAsync(ScenarioHarness.ContactUpdate(
            """{ "type": "contact", "payload": { "vcf_info": { "name": "Пётр", "phones": ["+79001112233"] } } }"""));

        Assert.Equal("Телефон: +79001112233", h.Api.Last.Text);
    }

    [Fact]
    public async Task D7_text_instead_of_contact_takes_onSkip()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.CaptureTimer).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        await h.Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate("не хочу"));

        Assert.Equal("скип", h.Api.Last.Text);
    }

    [Fact]
    public async Task D7_silence_beyond_timeout_takes_onTimeout()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.CaptureTimer).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        h.Clock.Advance(TimeSpan.FromMinutes(11));
        await h.Engine.ScanDueAsync();

        Assert.Equal("таймаут", h.Api.Last.Text);
    }

    // ---- D9: maxSteps trips mid-dialogue with the too-long notice (§5.1.4, W221).

    [Fact]
    public async Task D9_maxSteps_closes_session_with_notice()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.MenuCycleSteps).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        for (var i = 0; i < 10; i++)
        {
            if (h.Api.Sent.Any(s => s.Text is not null && s.Text.Contains("слишком длинный")))
            {
                break;
            }

            await h.PressAsync(0, 0);
        }

        Assert.Contains("слишком длинный", h.Api.Last.Text);
    }

    // ---- D10: maxHopsPerUpdate caps an automatic message chain within a single update.

    [Fact]
    public async Task D10_maxHopsPerUpdate_stops_long_auto_chain()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.MessageChain).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());

        // maxHopsPerUpdate=2: start+m1 sent, then budget trips before m2 completes.
        Assert.DoesNotContain("3", string.Join("|", h.Api.Sent.Select(s => s.Text)));
        Assert.Contains("слишком длинный", h.Api.Last.Text);
    }

    // ---- §6.3: a button from a stale/closed session gets a polite toast, session untouched.

    [Fact]
    public async Task Stale_button_press_toasts_without_touching_the_session()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.QuestionRetry).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        var stalePayload = "sb1:q:deadbeef:ask:r0c0";

        await h.Engine.ProcessCallbackAsync(ScenarioHarness.CallbackUpdate(stalePayload));

        Assert.Contains("устарела", h.Api.Answers.Single().Notification);
        Assert.Empty(h.Api.Sent.Skip(1)); // no dialogue change
        // Session is intact: a valid answer still completes it.
        await h.Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate("Ольга"));
        Assert.Equal("Привет, Ольга", h.Api.Last.Text);
    }

    // ---- §5.3: business chat.denied closes the session.

    [Fact]
    public async Task ChatDenied_during_delivery_closes_the_session()
    {
        using var h = new ScenarioHarness();
        Assert.True(h.Load(ScenarioFixtures.QuestionRetry).Success);

        h.Api.NextSendErrorCode = "chat.denied";
        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());

        Assert.Empty(h.Api.Sent); // the send failed; nothing recorded
        h.Api.Clear();
        await h.Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate("Ирина"));
        Assert.Equal(ScenarioHarnessTest.StartHint, string.Join(' ', h.Api.Sent.Select(s => s.Text)));
    }

    // ---- dynamic menu provider failure → service text, session does not corrupt (§10).

    [Fact]
    public async Task Provider_failure_yields_service_text()
    {
        using var h = new ScenarioHarness(providers: new[] { new ThrowingProvider() });
        const string Json = """
            { "schemaVersion": 1, "id": "pf", "entry": "start",
              "nodes": [
                { "id": "start", "type": "start", "next": "m" },
                { "id": "m", "type": "menu", "text": "?", "source": { "provider": "boom", "action": "dates" }, "onSelect": "m" },
                { "id": "bye", "type": "end" } ] }
            """;
        Assert.True(h.Load(Json).Success);

        await h.Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());

        Assert.Contains("Не получилось загрузить", h.Api.Last.Text);
    }

    private sealed class ThrowingProvider : IMenuSourceProvider
    {
        public string Name => "boom";

        public Task<IReadOnlyList<MenuButton>> ResolveAsync(MenuSourceSpec source, ScenarioSession session, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("provider down");
    }

    // ---- store readers

    private static async Task<IReadOnlyList<ScenarioReminderRow>> ReadRemindersAsync(ScenarioHarness h)
    {
        var path = Path.Combine(h.DataDirectory, "scenario_reminders.json");
        Assert.True(File.Exists(path), "reminders journal not written");
        return System.Text.Json.JsonSerializer.Deserialize<List<ScenarioReminderRow>>(await File.ReadAllBytesAsync(path))!;
    }

    private static async Task<IReadOnlyList<ScenarioRecordRow>> ReadRecordsAsync(ScenarioHarness h)
    {
        var path = Path.Combine(h.DataDirectory, "scenario_records.json");
        Assert.True(File.Exists(path), "records journal not written");
        return System.Text.Json.JsonSerializer.Deserialize<List<ScenarioRecordRow>>(await File.ReadAllBytesAsync(path))!;
    }
}

internal static class ScenarioHarnessTest
{
    public const string StartHint = "Напишите /start, чтобы начать 🙂";
}
