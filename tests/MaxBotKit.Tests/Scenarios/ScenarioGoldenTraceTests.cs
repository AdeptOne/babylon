using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MaxBotKit.Dialogs;
using MaxBotKit.Protocol;
using MaxBotKit.Scenarios;
using Xunit;

namespace MaxBotKit.Tests;

/// <summary>
/// Golden-trace writer for the editor's chat preview (t27). The preview in
/// <c>tools/scenario-editor</c> runs a TypeScript mirror of <see cref="ScenarioEngine"/>; these
/// traces are the anti-drift contract — they are produced by the <b>real</b> engine, and the mirror
/// must reproduce them step by step on the observable level (texts, keyboard rows, full
/// <c>sb1:</c> payloads including the snapshot hash8, session state, record/reminder journals).
/// </summary>
/// <remarks>
/// <para>
/// <b>Opt-in only.</b> Without <c>MAXBOTKIT_GOLDEN=1</c> the test is a no-op, so the ordinary
/// <c>dotnet test</c> gate neither reads nor writes anything. Generation is deterministic: two
/// consecutive runs produce byte-identical files (verified by re-running and diffing).
/// </para>
/// <para>
/// Determinism rules baked into the writer — why each mask exists:
/// record ids come from <c>Guid.NewGuid()</c> in the built-in booking sink and are replaced by a
/// stable alias <c>&lt;recordId:N&gt;</c> numbered by first appearance inside one trace;
/// <c>sys.now.date</c> is built from the real <see cref="DateTime.UtcNow"/>, NOT from the injected
/// <see cref="TimeProvider"/> (<see cref="ScenarioTextRenderer.BuildSysVars"/>), so traced
/// scenarios never use it and any leak is masked to <c>&lt;utc-today&gt;</c> — otherwise a golden
/// file would go stale at midnight. <c>recordId.remindAtUnix</c> is deliberately NOT masked (the
/// mirror must reproduce that arithmetic), and reminder keys
/// (<c>&lt;scenario&gt;:&lt;sessionKey&gt;:&lt;nodeId&gt;</c>) are already deterministic and are
/// emitted verbatim so idempotency can be asserted.
/// </para>
/// </remarks>
public sealed class ScenarioGoldenTraceTests
{
    /// <summary>The only switch of this writer: <c>MAXBOTKIT_GOLDEN=1 dotnet test …</c>.</summary>
    public const string EnvVar = "MAXBOTKIT_GOLDEN";

    /// <summary>Start of <see cref="MutableTimeProvider"/> — the clock every trace begins at.</summary>
    private static readonly DateTimeOffset ClockStart = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

    private static readonly Regex GuidNumber = new(@"\b[0-9a-f]{32}\b", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions PrettyJson = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // JsonNode.Parse produces "customized" values that need an explicit resolver on their options.
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    [Fact]
    public void Write_golden_traces_when_opted_in()
    {
        if (!IsEnabled())
        {
            // Ordinary test run: no file access at all, the golden files in git stay untouched.
            return;
        }

        var directory = GoldenDirectory();
        Directory.CreateDirectory(directory);

        // The folder belongs to this writer: drop everything first so a removed trace cannot survive.
        foreach (var stale in Directory.EnumerateFiles(directory, "*.json"))
        {
            File.Delete(stale);
        }

        foreach (var trace in TraceSources())
        {
            File.WriteAllText(Path.Combine(directory, trace.FileName + ".json"), trace.Build());
        }

        File.WriteAllText(Path.Combine(directory, "README.md"), Readme);
    }

    private static bool IsEnabled() =>
        Environment.GetEnvironmentVariable(EnvVar) is { Length: > 0 } value
        && !value.Equals("0", StringComparison.OrdinalIgnoreCase)
        && !value.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>Repository root, found by walking up to the solution file (tests run from bin/).</summary>
    private static string GoldenDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MaxBotKit.sln")))
        {
            dir = dir.Parent ?? throw new InvalidOperationException("MaxBotKit.sln not found above the test assembly");
        }

        return Path.Combine(dir!.FullName, "tools", "scenario-editor", "test", "golden");
    }

    // ================================================================ trace catalogue

    private sealed record TraceSource(string FileName, string Title, Func<string> Build);

    private static IEnumerable<TraceSource> TraceSources() =>
    [
        new("booking-11", "Полный официальный пример §11 (все 9 типов узлов)", BuildBookingTrace),
        new("question-retries", "question: все 4 текста причин отказа + onFail после maxRetries", BuildQuestionTrace),
        new("capture-onskip", "capture с onSkip и success-исход next по карточке контакта", BuildCaptureOnSkipTrace),
        new("capture-noskip", "capture без onSkip: 2 переспроса и закрытие", BuildCaptureNoSkipTrace),
        new("capture-timeout", "capture по таймауту → onTimeout", BuildCaptureTimeoutTrace),
        new("condition-else", "condition: ветки, else, нечисловой gt, in, exists", BuildConditionTrace),
        new("budget-hops", "maxHopsPerUpdate → TooLongText + закрытие сессии", BuildBudgetHopsTrace),
        new("budget-steps", "maxSteps → TooLongText + закрытие сессии", BuildBudgetStepsTrace),
        new("payload-protocol", "payload-протокол sb1: полные payload, чужой/битый/stale callback", BuildPayloadTrace),
        new("reminder-delivery", "reminder: доставка сканом, resume по then, идемпотентность", BuildReminderTrace),
    ];

    // ---- 1) the official §11 example, end to end -------------------------------------------

    private static string BuildBookingTrace()
    {
        var t = new Trace("booking-11", ScenarioFixtures.BookingOriginal);

        t.StartStep("start → greet → main-menu (статическое меню, сессия ждёт callback)");
        t.Press("«🗓 Записаться» → choose-service", 0, 0);
        t.Press("первая услуга (save serviceId) → choose-master", 0, 0);
        t.Press("первый мастер (save masterId) → choose-date, динамический source booking/dates", 0, 0);
        t.Press("первая дата (save date) → choose-slot, динамические slots", 0, 0);
        t.Press("rowsTail «⬅️ Другой день» (второй ряд) → choose-date", 1, 0);
        t.Press("вторая дата, у неё нет свободных окон → onEmpty → no-slots → choose-date", 0, 1);
        t.Press("снова первая дата → choose-slot со слотами", 0, 0);
        t.Press("первый слот (save date/time/slotUnix) → confirm-booking", 0, 0);
        t.Press("«✅ Подтвердить запись» → save-booking (record target=booking, Guid маскируется)", 0, 0);
        t.Text("condition is-returning: visitsCount никто не пишет → else → ask-name; валидный ответ", "Иван");
        t.Contact("capture: карточка контакта (max_info) → saveTo.phone → success-исход next (§7.6/t23)",
            """
            { "vcf_info": "BEGIN:VCARD\r\nTEL;TYPE=cell:+79001234567\r\nEND:VCARD",
              "max_info": { "name": "Иван Петров", "phones": ["+79001234567"] } }
            """);
        t.Scan("reminder due = slotUnix − 24 ч уже наступил относительно часов движка → доставка (then=null, resumed нет)", 60);

        return t.Render("Официальный пример §11 (18 узлов, все 9 типов). Динамические меню строит эталонный "
            + "booking-провайдер: мастера anna/pavel, даты 2026-03-05/2026-03-06, слоты 10:00 и 11:30 только 05.03. "
            + "Подписи дат идут через FormatDate, который сравнивает с РЕАЛЬНЫМ «сегодня» → для этих дат всегда формат «dd.MM (ddd)» "
            + "(локаль ru-RU), «Сегодня»/«Завтра» для них невозможны.");
    }

    // ---- 2) question: every rejection reason text -----------------------------------------

    private const string QuestionScenario = """
        {
          "schemaVersion": 1,
          "id": "q-reasons",
          "name": "Question reasons",
          "entry": "start",
          "nodes": [
            { "id": "start", "type": "start", "next": "ask-number" },
            { "id": "ask-number", "type": "question", "text": "Сколько?", "saveTo": "count",
              "validate": { "type": "number" }, "retryText": "Нужно число", "next": "ask-phone" },
            { "id": "ask-phone", "type": "question", "text": "Телефон?", "saveTo": "phone",
              "validate": { "type": "phone" }, "retryText": "Нужен телефон", "next": "ask-name" },
            { "id": "ask-name", "type": "question", "text": "Имя?", "saveTo": "name",
              "validate": { "type": "text", "minLength": 2, "maxLength": 4 }, "retryText": "Имя", "next": "ask-city" },
            { "id": "ask-city", "type": "question", "text": "Код города?", "saveTo": "city",
              "validate": { "type": "text", "pattern": "^[a-z]+$" }, "retryText": "Код", "next": "ask-word" },
            { "id": "ask-word", "type": "question", "text": "Слово из трёх букв?", "saveTo": "word",
              "validate": { "type": "text", "pattern": "^[а-я]{3}$" }, "retryText": "Ещё раз",
              "maxRetries": 1, "onFail": "give-up", "next": "done" },
            { "id": "give-up", "type": "end", "text": "Не вышло 🙏" },
            { "id": "done", "type": "end", "text": "count={{count}} phone={{phone}} name={{name}} city={{city}}" }
          ]
        }
        """;

    private static string BuildQuestionTrace()
    {
        var t = new Trace("question-retries", QuestionScenario);

        t.StartStep();
        t.Text("не-число → причина «нужно число»", "abc");
        t.Text("число → ask-phone", "42");
        t.Text("плохой телефон → причина «нужен телефон в формате +7…»", "12345");
        t.Text("телефон с восьмёркой и пробелами → нормализация в +7… → ask-name", "8 900 123-45-67");
        t.Text("короче minLength → причина «длина должна быть 2–4 символов»", "Я");
        t.Text("имя по длине ок → ask-city", "Ира");
        t.Text("паттерн ^[a-z]+$ не совпал → причина «не соответствует формату»", "MSK");
        t.Text("паттерн совпал → ask-word", "msk");
        t.Text("1-й отказ при maxRetries=1 → ретрай с причиной", "аб");
        t.Text("2-й отказ — лимит исчерпан → onFail (give-up), сессия закрыта", "абвгд");

        return t.Render("Все четыре текста причин отказа question: «нужно число», «нужен телефон в формате +7…», "
            + "«длина должна быть N–M символов», «не соответствует формату». Ретрай = retryText + «\\n(причина)». "
            + "Превышение maxRetries с onFail ведёт на onFail; без onFail движок вместо этого шлёт "
            + "«Не получилось, начнём заново 🙏 /start» и закрывает сессию.");
    }

    // ---- 3) capture with onSkip ------------------------------------------------------------

    private const string CaptureOnSkipScenario = """
        {
          "schemaVersion": 1,
          "id": "cap-skip",
          "name": "Capture with onSkip",
          "entry": "start",
          "nodes": [
            { "id": "start", "type": "start", "next": "ask-phone" },
            { "id": "ask-phone", "type": "capture", "kind": "contact",
              "text": "Нужен телефон", "buttonText": "📱 Поделиться телефоном",
              "saveTo": { "phone": "phone", "name": "contactName" },
              "next": "thanks", "onSkip": "manual" },
            { "id": "manual", "type": "question", "text": "Тогда напишите телефон текстом", "saveTo": "phone",
              "validate": { "type": "phone" }, "retryText": "Не похоже на телефон", "next": "thanks" },
            { "id": "thanks", "type": "end", "text": "Записали: {{phone}} ({{contactName}})" }
          ]
        }
        """;

    private static string BuildCaptureOnSkipTrace()
    {
        var t = new Trace("capture-onskip", CaptureOnSkipScenario);

        t.StartStep("capture ждёт карточку: keyboard из 1 action-кнопки request_contact");
        t.Text("любой текст → немедленный onSkip (waiting снимается, captureDue гасится); "
            + "contactName не заполнен → пустая подстановка §4", "напишу сам");
        t.Text("валидный телефон в question → thanks (end), сессия закрыта", "89001234567");
        t.Raw("перезапуск: /start → снова capture", () => t.StartAsync());
        t.Contact("карточка контакта в плоской форме (payload{name,phone}) → success-исход next → thanks",
            """{ "payload": { "name": "Пётр", "phone": "+79007654321" } }""");

        return t.Render("capture с onSkip: текст уводит по onSkip сразу, success-исход next (§7.6, t23) "
            + "срабатывает только по карточке контакта. Парсер контакта терпит и обёртку payload, и max_info/vcf_info.");
    }

    // ---- 4) capture without onSkip ---------------------------------------------------------

    private const string CaptureNoSkipScenario = """
        {
          "schemaVersion": 1,
          "id": "cap-noskip",
          "name": "Capture without onSkip",
          "entry": "start",
          "nodes": [
            { "id": "start", "type": "start", "next": "ask-phone" },
            { "id": "ask-phone", "type": "capture", "kind": "contact",
              "text": "Нужен телефон", "buttonText": "📱 Поделиться телефоном",
              "saveTo": { "phone": "phone" }, "next": "done" },
            { "id": "done", "type": "end", "text": "Спасибо, {{phone}}" }
          ]
        }
        """;

    private static string BuildCaptureNoSkipTrace()
    {
        var t = new Trace("capture-noskip", CaptureNoSkipScenario);

        t.StartStep();
        t.Text("1-й текст без onSkip → переспрос (skipRetries=1)", "привет");
        t.Text("2-й текст → переспрос (skipRetries=2)", "телефон не дам");
        t.Text("3-й текст > MaxCaptureTextRetries=2 → служебный текст и закрытие сессии", "ну ок");

        return t.Render("capture без onSkip: не больше 2 переспросов «Нужен именно контакт — нажмите кнопку 🙏», "
            + "затем «Не получилось получить контакт 🙏 /start» и закрытие сессии.");
    }

    // ---- 5) capture timeout ---------------------------------------------------------------

    private const string CaptureTimeoutScenario = """
        {
          "schemaVersion": 1,
          "id": "cap-timeout",
          "name": "Capture timeout",
          "entry": "start",
          "limits": { "sessionTtlMinutes": 120 },
          "nodes": [
            { "id": "start", "type": "start", "next": "ask-phone" },
            { "id": "ask-phone", "type": "capture", "kind": "contact",
              "text": "Нужен телефон", "buttonText": "📱 Поделиться",
              "saveTo": { "phone": "phone" }, "next": "done",
              "timeoutMinutes": 10, "onTimeout": "late" },
            { "id": "late", "type": "end", "text": "Время вышло — напишите /start" },
            { "id": "done", "type": "end", "text": "Спасибо, {{phone}}" }
          ]
        }
        """;

    private static string BuildCaptureTimeoutTrace()
    {
        var t = new Trace("capture-timeout", CaptureTimeoutScenario);

        t.StartStep("captureDue = now + 10 мин попадает в сессию");
        t.Scan("9 минут — ещё не таймаут, скан молчит", 9 * 60);
        t.Scan("ещё 2 минуты → captureDue прошёл → onTimeout (late, end), таймер извлечён", 2 * 60);
        t.Scan("повторный скан — сессии и таймера уже нет, тихо", 60);

        return t.Render("capture.timeoutMinutes обрабатывается тем же сканом, что и напоминания: "
            + "истёкший captureDue → переход по onTimeout, таймер срабатывает ровно один раз.");
    }

    // ---- 6) condition ----------------------------------------------------------------------

    private const string ConditionScenario = """
        {
          "schemaVersion": 1,
          "id": "cond",
          "name": "Condition coverage",
          "entry": "start",
          "vars": { "plan": "pro" },
          "nodes": [
            { "id": "start", "type": "start", "next": "ask-plan" },
            { "id": "ask-plan", "type": "question", "text": "Тариф?", "saveTo": "plan",
              "validate": { "type": "text", "minLength": 2 }, "retryText": "Длиннее", "next": "c-visits" },
            { "id": "c-visits", "type": "condition", "text": "",
              "branches": [
                { "when": { "var": "visits", "op": "gte", "value": 3 }, "goto": "n-yes" },
                { "when": { "var": "visits", "op": "gt", "value": "много" }, "goto": "n-broken" }
              ],
              "else": "c-plan" },
            { "id": "n-yes", "type": "message", "text": "ветка gte (visits={{visits}})", "next": "fin" },
            { "id": "n-broken", "type": "message", "text": "нечисловый gt никогда не матчится", "next": "fin" },
            { "id": "c-plan", "type": "condition", "text": "",
              "branches": [
                { "when": { "var": "plan", "op": "eq", "value": "pro" }, "goto": "s-pro" },
                { "when": { "var": "plan", "op": "in", "value": ["team", "ent"] }, "goto": "s-team" }
              ],
              "else": "s-none" },
            { "id": "s-pro", "type": "message", "text": "тариф pro", "next": "c-exists" },
            { "id": "s-team", "type": "message", "text": "тариф team (op=in)", "next": "c-exists" },
            { "id": "s-none", "type": "message", "text": "тариф неизвестен", "next": "c-exists" },
            { "id": "c-exists", "type": "condition", "text": "",
              "branches": [ { "when": { "var": "visits", "op": "exists" }, "goto": "has-visits" } ],
              "else": "no-visits" },
            { "id": "has-visits", "type": "message", "text": "визитов: {{visits}}", "next": "fin" },
            { "id": "no-visits", "type": "message", "text": "visits нет (notExists-логика)", "next": "ask-visits" },
            { "id": "ask-visits", "type": "question", "text": "Сколько визитов?", "saveTo": "visits",
              "validate": { "type": "number" }, "retryText": "Нужно число", "next": "c-again" },
            { "id": "c-again", "type": "condition", "text": "",
              "branches": [ { "when": { "var": "visits", "op": "gte", "value": 3 }, "goto": "n-yes2" } ],
              "else": "n-small" },
            { "id": "n-yes2", "type": "message", "text": "постоянный клиент", "next": "fin" },
            { "id": "n-small", "type": "message", "text": "новый клиент (visits={{visits}})", "next": "fin" },
            { "id": "fin", "type": "end", "text": "готово" }
          ]
        }
        """;

    private static string BuildConditionTrace()
    {
        var t = new Trace("condition-else", ConditionScenario);

        t.StartStep("вопрос о тарифе (переменная session перекрывает сценарную vars.plan по §4)");
        t.Text("ответ team → gte не сработал (visits нет) → нечисловой gt не сматчился → else → "
            + "eq pro неверно → in [team,ent] МАТЧИТ (фикс t29: матчинг массива до null-guard) → s-team", "team");
        t.Text("exists=false → else → вводим 2 → gte 3 ложно → else n-small", "2");
        t.Raw("перезапуск сценария (та же графа, другие ответы)", () => t.StartAsync());
        t.Text("ответ pro → eq pro срабатывает раньше ветки in", "pro");
        t.Text("вводим 5 → gte 3 истинно → ветка n-yes2", "5");

        return t.Render("condition: первое совпадение выигрывает, else обязателен; нечисловой gt считается "
            + "несовпадением и отдаёт управление следующей ветке/else; exists/notExists проверяются по непустоте; "
            + "переменная сессии приоритетнее vars сценария. "
            + "ИСТОРИЯ (t27→t29): эта трасса вскрыла баг — op=\"in\" с массивом в value никогда не матчился "
            + "(скалярный expected давал null, и null-guard выходил раньше case \"in\"). Фикс t29: для op=in "
            + "массив из value сравнивается ordinal ДО guard'а (ScenarioEngine.cs, matches()); скалярный value "
            + "у in не загружается валидатором (E132 «in requires an array value»), скалярная ветка движка — "
            + "оборонительная. Док §7.5, движок, "
            + "TS-зеркало и трасса согласованы: team уходит по ветке s-team.");
    }

    // ---- 7/8) budgets ----------------------------------------------------------------------

    private const string HopsScenario = """
        {
          "schemaVersion": 1,
          "id": "hop-limit",
          "name": "Hop budget",
          "entry": "start",
          "limits": { "maxHopsPerUpdate": 2, "maxSteps": 40 },
          "nodes": [
            { "id": "start", "type": "start", "next": "m1" },
            { "id": "m1", "type": "message", "text": "1", "next": "m2" },
            { "id": "m2", "type": "message", "text": "2", "next": "m3" },
            { "id": "m3", "type": "message", "text": "3", "next": "fin" },
            { "id": "fin", "type": "end", "text": "конец" }
          ]
        }
        """;

    private const string StepsScenario = """
        {
          "schemaVersion": 1,
          "id": "step-limit",
          "name": "Step budget",
          "entry": "start",
          "limits": { "maxHopsPerUpdate": 10, "maxSteps": 2 },
          "nodes": [
            { "id": "start", "type": "start", "next": "m1" },
            { "id": "m1", "type": "message", "text": "1", "next": "m2" },
            { "id": "m2", "type": "message", "text": "2", "next": "ask" },
            { "id": "ask", "type": "question", "text": "Есть ещё силы?", "saveTo": "answer", "next": "m3" },
            { "id": "m3", "type": "message", "text": "3", "next": "fin" },
            { "id": "fin", "type": "end", "text": "конец" }
          ]
        }
        """;

    private static string BuildBudgetHopsTrace()
    {
        var t = new Trace("budget-hops", HopsScenario);

        t.StartStep("один update не проходит больше maxHopsPerUpdate=2: до m3 не доходит, TooLongText");

        return t.Render("Превышение maxHopsPerUpdate → TooLongText и закрытие сессии (W221). Порядок проверки "
            + "`++hops > maxHops || ++steps > maxSteps` важен зеркалу: hops считается внутри одного update, "
            + "steps — по всей сессии.");
    }

    private static string BuildBudgetStepsTrace()
    {
        var t = new Trace("budget-steps", StepsScenario);

        t.StartStep("maxSteps=2 кончается на m2 (хопы ещё в норме) → TooLongText + закрытие");

        return t.Render("Превышение maxSteps даёт тот же TooLongText; счётчик шагов живёт в сессии, "
            + "поэтому следующий /start начинает с нуля, а не продолжает.");
    }

    // ---- 9) payload protocol ---------------------------------------------------------------

    private const string PayloadScenario = """
        {
          "schemaVersion": 1,
          "id": "payloads",
          "name": "Payload protocol",
          "entry": "start",
          "nodes": [
            { "id": "start", "type": "start", "next": "menu" },
            { "id": "menu", "type": "menu", "text": "Выберите",
              "rows": [
                [ { "text": "A", "goto": "a", "save": { "var": "choice", "value": "a" } },
                  { "text": "B", "goto": "b" } ],
                [ { "text": "C", "goto": "c" } ]
              ] },
            { "id": "a", "type": "message", "text": "выбрано {{choice}}", "next": "menu" },
            { "id": "b", "type": "message", "text": "B", "next": "menu" },
            { "id": "c", "type": "end", "text": "C" }
          ]
        }
        """;

    private static string BuildPayloadTrace()
    {
        var t = new Trace("payload-protocol", PayloadScenario);

        t.StartStep("payload движок генерирует сам: sb1:payloads:<hash8>:menu:r<row>c<col>");
        t.Press("r0c0 → a (save choice=a) → снова menu", 0, 0);
        t.Raw("чужая кнопка (префикс не sb1:) — движок молчит: ни тоста, ни сообщений",
            () => t.Engine.ProcessCallbackAsync(ScenarioHarness.CallbackUpdate("other:whatever")));
        t.Raw("битый payload (меньше 4 частей) — тоже мимо движка",
            () => t.Engine.ProcessCallbackAsync(ScenarioHarness.CallbackUpdate("sb1:payloads:deadbeef:menu")));
        t.Raw("stale: чужой hash8 → тост «Кнопка устарела…», сессия цела (layout сохранён)",
            () => t.RawStalePayloadAsync(new string('a', 8)));
        t.Raw("stale: верный hash8, но payload другого узла → тот же тост",
            () => t.RawWrongNodePayloadAsync());
        t.Press("после stale-попыток настоящая кнопка работает как обычно → c (end)", 1, 0);

        return t.Render("Payload-протокол §6: sb1:<scenarioId>:<snapshotHash8>:<nodeId>:r<row>c<col>. "
            + "Движок не доверяет payload'ам из файла и генерирует их сам; сверка — сценарий + hash8 + узел + "
            + "индекс в layout сессии. Любое расхождение → тост «Кнопка устарела — напишите /start 🙂», сессия не трогается.");
    }

    // ---- 10) reminder delivery -------------------------------------------------------------

    private const string ReminderScenario = """
        {
          "schemaVersion": 1,
          "id": "rem",
          "name": "Reminder delivery",
          "entry": "start",
          "limits": { "sessionTtlMinutes": 1440 },
          "nodes": [
            { "id": "start", "type": "start", "next": "arm" },
            { "id": "arm", "type": "reminder", "delay": "PT2H", "text": "⏰ Не забудьте про визит",
              "then": "after", "next": "wait" },
            { "id": "wait", "type": "menu", "text": "Ждём",
              "rows": [ [ { "text": "ОК", "goto": "finish" } ] ] },
            { "id": "after", "type": "message", "text": "после доставки возобновились", "next": "wait" },
            { "id": "finish", "type": "end", "text": "пока" }
          ]
        }
        """;

    private static string BuildReminderTrace()
    {
        var t = new Trace("reminder-delivery", ReminderScenario);

        t.StartStep("reminder поставлен: dueUnix = now + PT2H, key = {scenario}:{sessionKey}:{node}");
        t.Scan("90 минут — reminder ещё не созрел, скан молчит", 90 * 60);
        t.Scan("ещё 30 минут → доставка текста + resume по then=after → снова wait", 30 * 60);
        t.Scan("повторный скан → sent-идемпотентность, дубля нет", 60);
        t.Press("после resume сессия снова ждёт меню → finish (end)", 0, 0);

        return t.Render("reminder: dueUnix = now + delay, ключ детерминирован, после доставки — MarkReminderSent "
            + "(повторный скан молчит) и resume по then, пока TTL сессии жив.");
    }

    // ================================================================ harness

    /// <summary>One trace: a live engine over the fake transport plus the recorded steps.</summary>
    private sealed class Trace
    {
        private readonly string _title;
        private readonly string _scenarioJson;
        private readonly FakeScenarioApi _api = new();
        private readonly InMemoryScenarioSource _source = new();
        private readonly MutableTimeProvider _clock = new();
        private readonly InMemoryDialogStateStorage _storage = new();
        private readonly JournalStore _journal = new();
        private readonly JsonArray _steps = new();
        private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);

        private JsonArray _latestSent = new();
        private int _stepId;

        public Trace(string title, string scenarioJson)
        {
            _title = title;
            _scenarioJson = scenarioJson;
            Engine = new ScenarioEngine(
                _source,
                _api,
                new ScenarioEngineOptions
                {
                    TimeProvider = _clock,
                    Store = _journal,
                    MenuProviders = new[] { new BookingMenuProvider(new DemoBookingData()) },
                },
                _storage);

            var outcome = ScenarioLoader.Load(
                Encoding.UTF8.GetBytes(scenarioJson),
                Engine.KnownRecordTargets,
                strictReachability: false);
            if (!outcome.Success || outcome.Scenario is null)
            {
                throw new InvalidOperationException(
                    $"golden scenario \"{title}\" is not loadable: {string.Join(" | ", outcome.Diagnostics)}");
            }

            _source.Set(outcome.Scenario);
            Snapshot = outcome.Scenario;
        }

        public ScenarioEngine Engine { get; }

        public CompiledScenario Snapshot { get; }

        // ---- recorded actions

        public JsonObject StartStep(string? note = null) =>
            Record("start", () => StartAsync(), note, null);

        public Task StartAsync() => Engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());

        public JsonObject Text(string note, string text) =>
            Record("text", () => Engine.ProcessMessageAsync(ScenarioHarness.TextUpdate(text)), note,
                new JsonObject { ["text"] = text });

        public JsonObject Contact(string note, string contactJson) =>
            Record("contact", () => Engine.ProcessMessageAsync(ScenarioHarness.ContactUpdate(contactJson)), note,
                new JsonObject { ["attachment"] = JsonNode.Parse(contactJson)!.AsObject() });

        /// <summary>Presses row/column of the keyboard the engine sent last (§6.2 resolves the payload).</summary>
        public JsonObject Press(string note, int row, int col)
        {
            var payload = PayloadAt(row, col);
            return Record("press", () => Engine.ProcessCallbackAsync(ScenarioHarness.CallbackUpdate(payload)), note,
                new JsonObject { ["row"] = row, ["col"] = col, ["payload"] = payload });
        }

        public JsonObject Scan(string note, long advanceSeconds) =>
            Record("scan", async () =>
            {
                if (advanceSeconds > 0)
                {
                    _clock.Advance(TimeSpan.FromSeconds(advanceSeconds));
                }

                await Engine.ScanDueAsync();
            }, note, new JsonObject { ["advanceSeconds"] = advanceSeconds });

        /// <summary>A step the writer drives by hand (raw engine calls, described in <c>note</c>).</summary>
        public JsonObject Raw(string note, Func<Task> action) => Record("raw", action, note, new JsonObject());

        /// <summary>Callback with a foreign snapshot hash8 → stale toast (§6.3).</summary>
        public Task RawStalePayloadAsync(string hash8)
        {
            var payload = CurrentMenuPayload();
            var parts = payload.Split(':');
            parts[2] = hash8;
            return Engine.ProcessCallbackAsync(ScenarioHarness.CallbackUpdate(string.Join(':', parts)));
        }

        /// <summary>Correct payload of another node → stale toast (node mismatch).</summary>
        public Task RawWrongNodePayloadAsync() =>
            Engine.ProcessCallbackAsync(ScenarioHarness.CallbackUpdate(CurrentMenuPayload().Replace(":menu:", ":a:")));

        private string CurrentMenuPayload() => ButtonPayload(0, 0);

        private string PayloadAt(int row, int col) => ButtonPayload(row, col);

        /// <summary>
        /// The keyboard of the last message that carried one, kept across silent steps: it is the
        /// mirror of what the user actually sees, so presses are addressed through it.
        /// </summary>
        private JsonArray? _lastKeyboard;

        /// <summary>The payload of a button of the keyboard the engine rendered last (row/column as shown).</summary>
        private string ButtonPayload(int row, int col)
        {
            var keyboard = _lastKeyboard ?? throw new InvalidOperationException("no keyboard has been sent yet");
            var rowNode = keyboard[row] ?? throw new InvalidOperationException($"keyboard row {row} is missing");
            var button = (JsonObject?)rowNode[col] ?? throw new InvalidOperationException($"button {row}:{col} is missing");
            return button["payload"]?.GetValue<string>()
                ?? throw new InvalidOperationException($"button {row}:{col} is not a callback");
        }

        private JsonObject Record(string kind, Func<Task> action, string? note, JsonObject? input)
        {
            var doNode = input ?? new JsonObject();
            doNode["kind"] = kind;

            var sentFrom = _api.Sent.Count;
            var answersFrom = _api.Answers.Count;

            action().GetAwaiter().GetResult();

            _latestSent = SentArray(sentFrom);
            var expect = new JsonObject
            {
                ["sent"] = _latestSent,
                ["answers"] = AnswersArray(answersFrom),
                ["session"] = SessionNode(),
                ["records"] = RecordsArray(),
                ["reminders"] = RemindersArray(),
            };

            var step = new JsonObject { ["id"] = ++_stepId, ["do"] = doNode, ["expect"] = expect };
            if (!string.IsNullOrEmpty(note))
            {
                step["note"] = note;
            }

            _steps.Add(step);
            return step;
        }

        // ---- observable state → JSON

        private JsonArray SentArray(int from)
        {
            var array = new JsonArray();
            for (var i = from; i < _api.Sent.Count; i++)
            {
                var message = _api.Sent[i];
                var node = new JsonObject { ["text"] = Mask(message.Text) };
                if (message.Keyboard.Count > 0)
                {
                    var rows = new JsonArray();
                    foreach (var wireRow in message.Keyboard)
                    {
                        var row = new JsonArray();
                        foreach (var button in wireRow)
                        {
                            var buttonNode = new JsonObject { ["type"] = button.Type, ["text"] = Mask(button.Text) };
                            if (button is CallbackButton callback)
                            {
                                buttonNode["payload"] = callback.Payload;
                            }

                            row.Add(buttonNode);
                        }

                        rows.Add(row);
                    }

                    node["keyboard"] = rows;
                    _lastKeyboard = rows;
                }

                array.Add(node);
            }

            return array;
        }

        private JsonArray AnswersArray(int from)
        {
            var array = new JsonArray();
            for (var i = from; i < _api.Answers.Count; i++)
            {
                array.Add(new JsonObject { ["notification"] = Mask(_api.Answers[i].Notification) });
            }

            return array;
        }

        private JsonObject? SessionNode()
        {
            var record = _storage.GetAsync($"scn:user:{ScenarioHarness.User}").GetAwaiter().GetResult();
            if (record is null || !record.Data.TryGetValue("session", out var raw) || raw is not string json)
            {
                return null;
            }

            var session = ScenarioSession.FromJson(json)
                ?? throw new InvalidOperationException("session JSON did not round-trip");

            var vars = new JsonObject();
            foreach (var (key, value) in session.Vars.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                vars[key] = Mask(value);
            }

            var layout = new JsonArray();
            foreach (var layoutRow in session.KeyboardLayout)
            {
                var row = new JsonArray();
                foreach (var button in layoutRow)
                {
                    JsonNode? saves = null;
                    if (button.Saves is not null)
                    {
                        var savesObject = new JsonObject();
                        foreach (var (saveKey, saveValue) in button.Saves)
                        {
                            savesObject[saveKey] = Mask(saveValue);
                        }

                        saves = savesObject;
                    }

                    row.Add(new JsonObject
                    {
                        ["text"] = Mask(button.Text),
                        ["goto"] = button.Goto,
                        ["saves"] = saves,
                    });
                }

                layout.Add(row);
            }

            return new JsonObject
            {
                ["scenario"] = session.ScenarioId,
                ["node"] = session.NodeId,
                ["waiting"] = session.WaitingOn,
                ["vars"] = vars,
                ["steps"] = session.Steps,
                ["retries"] = session.Retries,
                ["skipRetries"] = session.SkipRetries,
                ["captureDue"] = session.CaptureDueUnix,
                ["layout"] = layout,
            };
        }

        private JsonArray RecordsArray()
        {
            var array = new JsonArray();
            foreach (var row in _journal.Records)
            {
                var fields = new JsonObject();
                if (JsonSerializer.Deserialize<Dictionary<string, string?>>(row.FieldsJson) is { } parsed)
                {
                    foreach (var (key, value) in parsed.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        fields[key] = Mask(value);
                    }
                }

                array.Add(new JsonObject
                {
                    ["id"] = Mask(row.Id),
                    ["scenario"] = row.Scenario,
                    ["target"] = row.Target,
                    ["userId"] = row.UserId,
                    ["tsUnix"] = row.TsUnix,
                    ["fields"] = fields,
                });
            }

            return array;
        }

        private JsonArray RemindersArray()
        {
            var array = new JsonArray();
            foreach (var row in _journal.Reminders)
            {
                array.Add(new JsonObject
                {
                    ["key"] = row.Key,
                    ["userId"] = row.UserId,
                    ["scenario"] = row.Scenario,
                    ["hash"] = row.SnapshotHash,
                    ["nodeId"] = row.NodeId,
                    ["text"] = Mask(row.Text),
                    ["then"] = row.Then,
                    ["dueUnix"] = row.DueUnix,
                    ["sent"] = row.Sent,
                });
            }

            return array;
        }

        // ---- masks (the class remarks explain each one)

        private string? Mask(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            var masked = GuidNumber.Replace(value, match => Alias(match.Value));
            var today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return masked.Replace(today, "<utc-today>");
        }

        private string Alias(string guid)
        {
            if (!_aliases.TryGetValue(guid, out var alias))
            {
                alias = $"<recordId:{_aliases.Count + 1}>";
                _aliases[guid] = alias;
            }

            return alias;
        }

        // ---- envelope

        public string Render(string note)
        {
            var root = new JsonObject
            {
                ["traceFormat"] = "maxbotkit-golden-trace/1",
                ["title"] = _title,
                ["note"] = note,
                ["generatedBy"] = $"tests/MaxBotKit.Tests/Scenarios/ScenarioGoldenTraceTests.cs ({EnvVar}=1 dotnet test)",
                ["engine"] = new JsonObject
                {
                    ["assembly"] = typeof(ScenarioEngine).Assembly.GetName().Version?.ToString() ?? "unknown",
                    ["dslSchemaVersion"] = ScenarioLimits.CurrentSchemaVersion,
                    ["maxStepsDefault"] = ScenarioLimits.DefaultMaxSteps,
                    ["maxHopsDefault"] = ScenarioLimits.DefaultMaxHopsPerUpdate,
                    ["sessionTtlMinutesDefault"] = ScenarioLimits.DefaultSessionTtlMinutes,
                    ["maxQuestionRetries"] = 3,
                    ["maxCaptureTextRetries"] = 2,
                },
                ["clock"] = new JsonObject
                {
                    ["kind"] = "MutableTimeProvider (fixed)",
                    ["startUtc"] = ClockStart.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    ["startUnix"] = ClockStart.ToUnixTimeSeconds(),
                    ["note"] = "sys.now.date в трассируемых сценариях не используется: он строится из реального "
                        + "DateTime.UtcNow, а не из TimeProvider (ScenarioTextRenderer.BuildSysVars).",
                },
                ["user"] = new JsonObject
                {
                    ["id"] = ScenarioHarness.User.ToString(CultureInfo.InvariantCulture),
                    ["name"] = "Тест",
                    ["sessionKey"] = $"scn:user:{ScenarioHarness.User}",
                },
                ["bookingFixture"] = new JsonObject
                {
                    ["masters"] = new JsonArray
                    {
                        new JsonObject { ["id"] = "anna", ["name"] = "Анна" },
                        new JsonObject { ["id"] = "pavel", ["name"] = "Павел" },
                    },
                    ["dates"] = new JsonArray { "2026-03-05", "2026-03-06" },
                    ["slots"] = new JsonObject
                    {
                        ["2026-03-05"] = new JsonArray
                        {
                            new JsonObject { ["date"] = "2026-03-05", ["time"] = "10:00", ["startUnix"] = DemoBookingData.Slot1 },
                            new JsonObject { ["date"] = "2026-03-05", ["time"] = "11:30", ["startUnix"] = DemoBookingData.Slot2 },
                        },
                        ["2026-03-06"] = new JsonArray(),
                    },
                    ["buttonLabelFormat"] = "👤 {name} · дата dd.MM (ddd) для прошедших дат, Сегодня/Завтра — иначе",
                },
                ["masks"] = new JsonObject
                {
                    ["recordId"] = "<recordId:N> — Guid.NewGuid() встроенного booking-sink, алиас по первому появлению",
                    ["utcToday"] = "<utc-today> — маска sys.now.date и любой сегодняшней даты",
                    ["notMasked"] = "recordId.remindAtUnix, dueUnix, ключи напоминаний и hash8 в payload — "
                        + "это зеркало обязано вычислить само",
                },
                ["snapshot"] = new JsonObject
                {
                    ["scenario"] = Snapshot.Id,
                    ["hash"] = Snapshot.SnapshotHash,
                    ["hash8"] = Snapshot.SnapshotHash8,
                    ["payloadTemplate"] = $"sb1:{Snapshot.Id}:<hash8>:<nodeId>:r<row>c<col>",
                },
                ["scenario"] = JsonNode.Parse(_scenarioJson)!.AsObject(),
                ["steps"] = _steps,
            };

            return root.ToJsonString(PrettyJson) + Environment.NewLine;
        }
    }

    /// <summary>In-memory <see cref="IScenarioStore"/>: journal rows are read back into the trace.</summary>
    private sealed class JournalStore : IScenarioStore
    {
        public List<ScenarioRecordRow> Records { get; } = new();

        public List<ScenarioReminderRow> Reminders { get; } = new();

        public Task AppendRecordAsync(ScenarioRecordRow row, CancellationToken cancellationToken = default)
        {
            Records.Add(row);
            return Task.CompletedTask;
        }

        public Task ScheduleReminderAsync(ScenarioReminderRow row, CancellationToken cancellationToken = default)
        {
            if (!Reminders.Any(r => r.Key == row.Key))
            {
                Reminders.Add(row);
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ScenarioReminderRow>> GetDueRemindersAsync(long nowUnix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ScenarioReminderRow>>(
                Reminders.Where(r => !r.Sent && r.DueUnix <= nowUnix).OrderBy(r => r.DueUnix).ToList());

        public Task MarkReminderSentAsync(string key, CancellationToken cancellationToken = default)
        {
            var row = Reminders.FirstOrDefault(r => r.Key == key && !r.Sent);
            if (row is not null)
            {
                row.Sent = true;
            }

            return Task.CompletedTask;
        }
    }

    private const string Readme = """
        # golden/ — эталонные трассы C#-движка (анти-дрейф предпросмотра)

        Это не данные редактора, а **контракт**: каждый файл выдал настоящий
        `MaxBotKit.Scenarios.ScenarioEngine` (тот же код, что в проде), а зеркало предпросмотра
        (`src/engine/`) обязано воспроизвести шаг за шагом всё наблюдаемое.

        ## Как перегенерировать

        ```bash
        MAXBOTKIT_GOLDEN=1 dotnet test tests/MaxBotKit.Tests
        ```

        Без переменной `MAXBOTKIT_GOLDEN` тест-писатель — no-op: обычный `dotnet test` ничего не
        читает и не пишет. Генерация детерминирована: повторный прогон даёт побайтово те же файлы
        (`git diff --stat tools/scenario-editor/test/golden` — пусто).

        ## Формат трассы (`traceFormat: maxbotkit-golden-trace/1`)

        * `scenario` — файл сценария как есть; `snapshot.hash8` — первые 8 hex канонического
          SHA-256, те же, что едут в payload каждого кнопки.
        * `clock.startUnix` — часы движка на начало трассы (`MutableTimeProvider`, фиксированные).
          Зеркалу нужно стартовать с того же `nowUnix`, иначе разойдутся `dueUnix` и `captureDue`.
        * `steps[].do.kind`: `start` | `text` | `contact` | `press` (ряд/колонка клавиатуры
          последнего сообщения; распознанный `payload` приложен) | `scan` (сдвинуть часы на
          `advanceSeconds` и вызвать `ScanDueAsync`) | `raw` (низкий уровень — смысл в `note`).
        * `steps[].expect` — **абсолютное** состояние после шага: `sent` (тексты + ряды кнопок с
          полными `payload`), `answers` (тосты на callback), `session` (`null` = сессия закрыта),
          `records`, `reminders`.
        * `bookingFixture` — данные эталонного booking-провайдера, которыми движок строил
          динамические клавиатуры.

        ## Что замаскировано и почему

        | Маска | Причина |
        |---|---|
        | `<recordId:N>` | id записей — `Guid.NewGuid()` во встроенном booking-sink |
        | `<utc-today>` | `sys.now.date` и `FormatDate` берут РЕАЛЬНЫЙ `DateTime.UtcNow`, а не инжектированные часы: без маски трасса протухала бы на следующий день |
        | не маскируется | `recordId.remindAtUnix`, `dueUnix`, ключи напоминаний `{scenario}:{sessionKey}:{node}`, `hash8` в payload — зеркало обязано вычислить это само |

        ## История расхождений (зафиксировано трассами)

        * **ИСПРАВЛЕНО (t29):** `condition.op = "in"` с **массивом** в `value` в C#-движке не
          матчился вообще: скалярный `expected` вычислялся только из string/number/bool, для
          массива получался `null`, и guard `if (actual is null || expected is null) return false`
          выходил раньше `case "in"`. Трасса `condition-else.json` (t27) вскрыла расхождение с
          доком §7.5. Фикс: матчинг массива (ordinal) выполняется до guard'а; скалярный `value`
          у `in` отвергается валидатором (E132 «in requires an array value») — скалярная ветка
          движка оборонительная.
          Док == движок == TS-зеркало == трасса: `team` уходит по ветке `s-team`.

        * Расхождений док↔движок, требующих копирования бага в зеркало, на сейчас **нет**.

        ## Трассы

        | Файл | Что закреплено |
        |---|---|
        | `booking-11.json` | официальный пример §11 целиком: все 9 типов узлов, динамические меню, record + reminder |
        | `question-retries.json` | все 4 текста причин отказа `question` + `onFail` после `maxRetries` |
        | `capture-onskip.json` | `onSkip` и success-исход `next` по карточке контакта |
        | `capture-noskip.json` | 2 переспроса и закрытие без `onSkip` |
        | `capture-timeout.json` | `timeoutMinutes` → `onTimeout` через скан |
        | `condition-else.json` | ветки, `else`, нечисловой `gt`, `in`, `exists` |
        | `budget-hops.json`, `budget-steps.json` | `TooLongText` + закрытие сессии по hops/steps |
        | `payload-protocol.json` | полные `sb1:` payload, чужой/битый/stale callback |
        | `reminder-delivery.json` | доставка сканом, resume по `then`, идемпотентность |

        """;
}
