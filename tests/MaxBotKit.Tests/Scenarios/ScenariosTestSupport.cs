using System.Text.Json;
using MaxBotKit.Dialogs;
using MaxBotKit.Protocol;
using MaxBotKit.Scenarios;

namespace MaxBotKit.Tests;

/// <summary>Recording fake of <see cref="IMaxBotApi"/> for scenario engine tests (offline, no network).</summary>
internal sealed class FakeScenarioApi : IMaxBotApi
{
    public List<SentMessage> Sent { get; } = new();

    public List<(string CallbackId, string? Notification, NewMessageBody? Edit)> Answers { get; } = new();

    /// <summary>When set, the next SendMessageAsync throws a business error with this code.</summary>
    public string? NextSendErrorCode { get; set; }

    public Task<BotInfo> GetMeAsync(CancellationToken cancellationToken = default) => Task.FromResult(new BotInfo());

    public Task<UpdateList> GetUpdatesAsync(GetUpdatesRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(new UpdateList());

    public Task<SendMessageResult> SendMessageAsync(SendMessageRequest request, NewMessageBody body, CancellationToken cancellationToken = default)
    {
        if (NextSendErrorCode is not null)
        {
            var code = NextSendErrorCode;
            NextSendErrorCode = null;
            throw new MaxApiException($"business error: {code}", errorCode: code);
        }

        var buttons = body.Attachments?.OfType<InlineKeyboardAttachmentRequest>()
            .FirstOrDefault()?.Payload.Buttons ?? Array.Empty<IReadOnlyList<Button>>();
        Sent.Add(new SentMessage(request.TargetId, body.Text, buttons));
        return Task.FromResult(new SendMessageResult());
    }

    public Task<OperationResult> EditMessageAsync(string messageId, NewMessageBody body, CancellationToken cancellationToken = default)
        => Task.FromResult(new OperationResult { Success = true });

    public Task<OperationResult> DeleteMessageAsync(string messageId, CancellationToken cancellationToken = default)
        => Task.FromResult(new OperationResult { Success = true });

    public Task<OperationResult> AnswerCallbackAsync(string callbackId, CallbackAnswer answer, CancellationToken cancellationToken = default)
    {
        Answers.Add((callbackId, answer.Notification, answer.Message));
        return Task.FromResult(new OperationResult { Success = true });
    }

    // ---- helpers

    public SentMessage Last => Sent.Count > 0 ? Sent[^1] : throw new InvalidOperationException("nothing was sent");

    public void Clear() => Sent.Clear();

    /// <summary>Picks the callback payload of a button by row/column in the last sent keyboard.</summary>
    public string PayloadOf(int row, int col) => ((CallbackButton)Last.Keyboard[row][col]).Payload;

    /// <summary>Labels of the last keyboard flattened row-major.</summary>
    public IReadOnlyList<string> LastLabels => Last.Keyboard.SelectMany(r => r.Select(b => b.Text)).ToList();
}

internal sealed record SentMessage(long TargetId, string? Text, IReadOnlyList<IReadOnlyList<Button>> Keyboard)
{
    public int RowCount => Keyboard.Count;

    public int MaxRowLength => Keyboard.Count == 0 ? 0 : Keyboard.Max(r => r.Count);
}

/// <summary>Injectable clock for timers/reminders (D7/D8).</summary>
internal sealed class MutableTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>In-memory booking data mirroring the BookingBot demo catalog (offline fixture).</summary>
internal sealed class DemoBookingData : IBookingDataProvider
{
    public static readonly long Slot1 = new DateTimeOffset(2026, 3, 5, 7, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    public static readonly long Slot2 = new DateTimeOffset(2026, 3, 5, 8, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    public Task<IReadOnlyList<BookingMaster>> GetMastersAsync(string serviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BookingMaster>>(new[] { new BookingMaster("anna", "Анна"), new BookingMaster("pavel", "Павел") });

    public Task<IReadOnlyList<string>> GetFreeDatesAsync(string serviceId, string masterId, int count, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(new[] { "2026-03-05", "2026-03-06" });

    public Task<IReadOnlyList<BookingSlot>> GetFreeSlotsAsync(string masterId, string date, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BookingSlot>>(date == "2026-03-05"
            ? new[] { new BookingSlot(date, "10:00", Slot1), new BookingSlot(date, "11:30", Slot2) }
            : Array.Empty<BookingSlot>());
}

/// <summary>Shared fixture: engine over fake api/in-memory storage/file store in a temp directory.</summary>
internal sealed class ScenarioHarness : IDisposable
{
    public const long User = 777;
    public const long Bot = 900;

    public FakeScenarioApi Api { get; } = new();

    public InMemoryScenarioSource Source { get; } = new();

    public MutableTimeProvider Clock { get; } = new();

    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "maxbotkit-scenarios-" + Guid.NewGuid().ToString("N"));

    public ScenarioEngine Engine { get; }

    public ScenarioHarness(
        bool strict = false,
        IReadOnlyList<IMenuSourceProvider>? providers = null,
        IReadOnlyList<IRecordSink>? sinks = null,
        ScenarioEngineOptions? options = null)
    {
        Engine = new ScenarioEngine(
            Source,
            Api,
            options ?? new ScenarioEngineOptions
            {
                TimeProvider = Clock,
                DataDirectory = DataDirectory,
                MenuProviders = providers ?? new[] { new BookingMenuProvider(new DemoBookingData()) },
                RecordSinks = sinks ?? Array.Empty<IRecordSink>(),
            });
        Strict = strict;
    }

    public bool Strict { get; }

    /// <summary>Loads JSON into the source; returns the load outcome.</summary>
    public ScenarioLoadOutcome Load(string json)
    {
        var outcome = ScenarioLoader.Load(
            System.Text.Encoding.UTF8.GetBytes(json),
            ScenarioLoader.BuiltInRecordTargets
                .Union(Engine.KnownRecordTargets)
                .ToHashSet(StringComparer.Ordinal),
            Strict);
        if (outcome.Success && outcome.Scenario is not null)
        {
            Source.Set(outcome.Scenario);
        }

        return outcome;
    }

    public JsonFileScenarioStore Store => new(DataDirectory);

    // ---- update builders

    public static MessageCreatedUpdate TextUpdate(string? text, long userId = User) => new()
    {
        Message = new Message
        {
            Sender = new User { UserId = userId, FirstName = "Тест" },
            Recipient = new Recipient { ChatType = ChatType.Dialog, UserId = Bot },
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Body = new MessageBody { Mid = Guid.NewGuid().ToString("N"), Text = text },
        },
    };

    public static MessageCreatedUpdate ContactUpdate(string contactJson, long userId = User) => new()
    {
        Message = new Message
        {
            Sender = new User { UserId = userId, FirstName = "Тест" },
            Recipient = new Recipient { ChatType = ChatType.Dialog, UserId = Bot },
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Body = new MessageBody
            {
                Mid = Guid.NewGuid().ToString("N"),
                Attachments = new[]
                {
                    new Attachment
                    {
                        Type = "contact",
                        RawPayload = JsonDocument.Parse(contactJson).RootElement.Clone(),
                    },
                },
            },
        },
    };

    public static MessageCallbackUpdate CallbackUpdate(string payload, long userId = User) => new()
    {
        Callback = new Callback
        {
            CallbackId = "cb-" + Guid.NewGuid().ToString("N"),
            Payload = payload,
            User = new User { UserId = userId, FirstName = "Тест" },
        },
    };

    public static BotStartedUpdate BotStarted(long userId = User) => new()
    {
        ChatId = 800,
        User = new User { UserId = userId, FirstName = "Тест" },
    };

    // ---- press helpers

    public async Task PressAsync(int row, int col, long userId = User)
    {
        var payload = Api.PayloadOf(row, col);
        await Engine.ProcessCallbackAsync(CallbackUpdate(payload, userId));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(DataDirectory))
            {
                Directory.Delete(DataDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // best effort cleanup.
        }
    }
}

/// <summary>The §11 example and friends, kept verbatim from docs/scenario-dsl.md where marked.</summary>
internal static class ScenarioFixtures
{
    /// <summary>
    /// The §11 "booking" example copied verbatim from docs/scenario-dsl.md, with the single
    /// documented deviation for the engine (see docs/scenario-engine.md): the capture node
    /// <c>ask-phone</c> gets an explicit <c>next: remind-day-before</c> — the spec omits the
    /// success transition for capture, which would make the reminder node unreachable (D1/D2
    /// cannot both hold otherwise).
    /// </summary>
    public static string BookingExample => Build();

    public const string CaptureTimer = """
        {
          "schemaVersion": 1,
          "id": "cap",
          "entry": "start",
          "nodes": [
            { "id": "start", "type": "start", "next": "ask" },
            { "id": "ask", "type": "capture", "kind": "contact",
              "text": "Нужен телефон", "buttonText": "📱 Телефон",
              "saveTo": { "phone": "phone" },
              "timeoutMinutes": 10, "onTimeout": "bye", "onSkip": "skip", "next": "ok" },
            { "id": "ok", "type": "message", "text": "Телефон: {{phone}}", "next": "done" },
            { "id": "skip", "type": "end", "text": "скип" },
            { "id": "bye", "type": "end", "text": "таймаут" },
            { "id": "done", "type": "end" }
          ]
        }
        """;

    public const string QuestionRetry = """
        {
          "schemaVersion": 1,
          "id": "q",
          "entry": "start",
          "nodes": [
            { "id": "start", "type": "start", "next": "ask" },
            { "id": "ask", "type": "question", "text": "Имя?", "saveTo": "name",
              "validate": { "type": "text", "minLength": 2, "pattern": "^[^0-9]+$" },
              "retryText": "не так", "maxRetries": 2, "onFail": "fail", "next": "ok" },
            { "id": "ok", "type": "message", "text": "Привет, {{name}}", "next": "done" },
            { "id": "fail", "type": "end", "text": "мало" },
            { "id": "done", "type": "end" }
          ]
        }
        """;

    public const string MessageChain = """
        {
          "schemaVersion": 1,
          "id": "chain",
          "entry": "start",
          "limits": { "maxHopsPerUpdate": 2 },
          "nodes": [
            { "id": "start", "type": "start", "next": "m1" },
            { "id": "m1", "type": "message", "text": "1", "next": "m2" },
            { "id": "m2", "type": "message", "text": "2", "next": "m3" },
            { "id": "m3", "type": "message", "text": "3", "next": "done" },
            { "id": "done", "type": "end" }
          ]
        }
        """;

    public const string MenuCycleSteps = """
        {
          "schemaVersion": 1,
          "id": "spin",
          "entry": "start",
          "limits": { "maxSteps": 4 },
          "nodes": [
            { "id": "start", "type": "start", "next": "m" },
            { "id": "m", "type": "menu", "text": "крутим",
              "rows": [ [ { "text": "ещё", "goto": "m" } ] ] }
          ]
        }
        """;

    public static string TwoScenariosSameIdA => """
        { "schemaVersion": 1, "id": "dup", "entry": "start",
          "nodes": [ { "id": "start", "type": "start", "next": "a" }, { "id": "a", "type": "end", "text": "A" } ] }
        """;

    public static string TwoScenariosSameIdB => """
        { "schemaVersion": 1, "id": "dup", "entry": "start",
          "nodes": [ { "id": "start", "type": "start", "next": "b" }, { "id": "b", "type": "end", "text": "B" } ] }
        """;

    private static string Build()
    {
        const string marker = @"""saveTo"": { ""phone"": ""phone"" },";
        var occurrences = 0;
        for (var i = 0; (i = BookingOriginal.IndexOf(marker, i, StringComparison.Ordinal)) >= 0; i += marker.Length)
        {
            occurrences++;
        }

        if (occurrences != 1)
        {
            throw new InvalidOperationException($"fixture deviation marker found {occurrences} times — did the spec text move?");
        }

        return BookingOriginal.Replace(
            marker,
            marker + " \"next\": \"remind-day-before\",",
            StringComparison.Ordinal);
    }

    /// <summary>Verbatim §11 file (without the capture-next deviation) — used by the D1 loading test.</summary>
    public static string BookingOriginal { get; } = """
        {
          "$schema": "https://maxbotkit.dev/schema/scenario-1.0.json",
          "schemaVersion": 1,
          "id": "booking",
          "name": "Запись на услугу",
          "description": "Мини-барбершоп: выбор услуги, мастера, времени; заявка, контакт, напоминание.",
          "entry": "start",
          "limits": { "maxSteps": 40, "sessionTtlMinutes": 60 },
          "vars": { "businessName": "Барбершоп «Топор»" },
          "nodes": [
            { "id": "start", "type": "start", "next": "greet" },

            { "id": "greet", "type": "message",
              "text": "💈 {{businessName}} — онлайн-запись\n\nВыберите услугу и время — мастер подтвердит, а мы напомним о визите.",
              "next": "main-menu" },

            { "id": "main-menu", "type": "menu", "text": "С чего начнём? 👇",
              "rows": [
                [ { "text": "🗓 Записаться", "goto": "choose-service" } ],
                [ { "text": "ℹ️ О нас", "goto": "about" } ]
              ] },

            { "id": "about", "type": "message",
              "text": "Мы каждый день 9:00–20:00. Запись — кнопками, напоминание — за сутки.",
              "next": "main-menu" },

            { "id": "choose-service", "type": "menu", "text": "Что выбираем? 👇",
              "rows": [
                [ { "text": "✂️ Стрижка — 1 500 ₽", "goto": "choose-master",
                    "save": { "var": "serviceId", "value": "haircut" } } ],
                [ { "text": "🪒 Борода — 900 ₽", "goto": "choose-master",
                    "save": { "var": "serviceId", "value": "beard" } } ],
                [ { "text": "💈 Стрижка + борода — 2 100 ₽", "goto": "choose-master",
                    "save": { "var": "serviceId", "value": "complex" } } ],
                [ { "text": "✖️ Отмена", "goto": "bye" } ]
              ] },

            { "id": "choose-master", "type": "menu", "text": "Кого из мастеров?",
              "rows": [
                [ { "text": "👤 Анна", "goto": "choose-date",
                    "save": { "var": "masterId", "value": "anna" } } ],
                [ { "text": "👤 Павел", "goto": "choose-date",
                    "save": { "var": "masterId", "value": "pavel" } } ],
                [ { "text": "⬅️ Назад", "goto": "choose-service" } ]
              ] },

            { "id": "choose-date", "type": "menu",
              "text": "Когда удобно? (мастер {{masterId}})",
              "source": { "provider": "booking", "action": "dates",
                          "args": { "service": "{{serviceId}}", "master": "{{masterId}}" } },
              "onSelect": "choose-slot",
              "onEmpty": "no-slots" },

            { "id": "choose-slot", "type": "menu",
              "text": "📅 {{date}} — свободные окна (UTC+3):",
              "source": { "provider": "booking", "action": "slots",
                          "args": { "service": "{{serviceId}}", "master": "{{masterId}}", "date": "{{date}}" } },
              "onSelect": "confirm-booking",
              "rowsTail": [ [ { "text": "⬅️ Другой день", "goto": "choose-date" } ] ],
              "onEmpty": "no-slots" },

            { "id": "no-slots", "type": "message",
              "text": "В этот день свободных окон нет 🙏 Выберите другое:",
              "next": "choose-date" },

            { "id": "confirm-booking", "type": "menu",
              "text": "💈 {{businessName}} — проверьте запись\n\n{{serviceId}} · мастер {{masterId}}\n📅 {{date}} в {{time}}\n\nВсё верно?",
              "rows": [
                [ { "text": "✅ Подтвердить запись", "goto": "save-booking" } ],
                [ { "text": "⬅️ Другое время", "goto": "choose-slot" } ]
              ] },

            { "id": "save-booking", "type": "record", "target": "booking",
              "fields": {
                "service": "{{serviceId}}", "master": "{{masterId}}",
                "startUnix": "{{slotUnix}}", "remindOffsetHours": 24
              },
              "saveAs": "recordId",
              "next": "is-returning" },

            { "id": "is-returning", "type": "condition", "text": "",
              "branches": [
                { "when": { "var": "visitsCount", "op": "gte", "value": 1 }, "goto": "ask-phone" }
              ],
              "else": "ask-name" },

            { "id": "ask-name", "type": "question",
              "text": "Как вас зовут?",
              "saveTo": "customerName",
              "validate": { "type": "text", "minLength": 2, "maxLength": 60, "pattern": "^[^0-9]+$" },
              "retryText": "Напишите имя без цифр (2–60 символов) 🙂",
              "maxRetries": 2,
              "onFail": "give-up",
              "next": "ask-phone" },

            { "id": "give-up", "type": "end",
              "text": "Не получилось записать 🙏 Напишите /start, когда будете готовы." },

            { "id": "ask-phone", "type": "capture", "kind": "contact",
              "text": "Нужен телефон: на него придёт напоминание. Нажмите кнопку — MAX подставит номер из профиля.",
              "buttonText": "📱 Поделиться телефоном",
              "saveTo": { "phone": "phone" },
              "onSkip": "give-up",
              "timeoutMinutes": 10,
              "onTimeout": "give-up" },

            { "id": "remind-day-before", "type": "reminder",
              "at": { "var": "recordId.remindAtUnix" },
              "text": "⏰ Завтра запись в {{businessName}} ({{serviceId}}, мастер {{masterId}}). Перенести/отменить — /start",
              "then": null,
              "next": "done" },

            { "id": "done", "type": "end", "text": "Готово! Ждите напоминание ⏰" },

            { "id": "bye", "type": "end", "text": "До встречи! 👋" }
          ]
        }
        """;
}
