using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using MaxBotKit.Dialogs;
using MaxBotKit.Protocol;

namespace MaxBotKit.Scenarios;

/// <summary>Configuration for <see cref="ScenarioEngine"/>.</summary>
public sealed class ScenarioEngineOptions
{
    /// <summary>Time source (injected in tests for timers/reminders, D8).</summary>
    public TimeProvider TimeProvider { get; init; } = System.TimeProvider.System;

    /// <summary>Optional logger; diagnostics and runtime warnings go here.</summary>
    public ILogger? Logger { get; init; }

    /// <summary>Record/reminder journal store; defaults to <see cref="JsonFileScenarioStore"/> in <see cref="DataDirectory"/>.</summary>
    public IScenarioStore? Store { get; init; }

    /// <summary>Data directory for the default file store (defaults to <c>scenario-data</c> next to the process).</summary>
    public string? DataDirectory { get; init; }

    /// <summary>Dynamic keyboard providers (e.g. the built-in <c>booking</c> reference provider).</summary>
    public IReadOnlyList<IMenuSourceProvider> MenuProviders { get; init; } = Array.Empty<IMenuSourceProvider>();

    /// <summary>Custom record sinks; built-in <c>lead</c>/<c>booking</c>/<c>ticket</c> handling lives in the engine.</summary>
    public IReadOnlyList<IRecordSink> RecordSinks { get; init; } = Array.Empty<IRecordSink>();

    /// <summary>Toast sent to acknowledge a successfully handled button press (MAX requires an answer).</summary>
    public string PressedToast { get; init; } = "✅";

    /// <summary>Text sent when the user presses a button from an outdated snapshot (§6.3).</summary>
    public string StaleButtonToast { get; init; } = "Кнопка устарела — напишите /start 🙂";

    /// <summary>Text sent when the scenario file was removed mid-session (§9.4).</summary>
    public string ReloadingText { get; init; } = "Бот временно обновляется, напишите /start позже.";

    /// <summary>Text sent when <c>maxSteps</c>/<c>maxHopsPerUpdate</c> trips (§5.1.4, W221).</summary>
    public string TooLongText { get; init; } = "Сценарий слишком длинный, начнём заново 🙏 /start";

    /// <summary>Text sent when there is no session and the message is not a start command.</summary>
    public string StartHintText { get; init; } = "Напишите /start, чтобы начать 🙂";
}

/// <summary>
/// The DSL v1 interpreter (§5): routes MAX updates into scenario sessions, executes nodes with
/// step/hop budgets and renders texts/keyboards through <see cref="IMaxBotApi"/>. Sessions are
/// stored in the kit's <see cref="IDialogStateStorage"/> abstraction (one per user, D-key
/// <c>scn:user:&lt;userId&gt;</c>), snapshots are pinned per session, callbacks speak the
/// <c>sb1:</c> payload protocol (§6). Thread-safe: one session executes sequentially (§5.2).
/// </summary>
public sealed class ScenarioEngine : IDisposable
{
    private readonly IScenarioSource _source;
    private readonly IMaxBotApi _api;
    private readonly ScenarioEngineOptions _options;
    private readonly IDialogStateStorage _storage;
    private readonly IScenarioStore _store;
    private readonly Dictionary<string, IMenuSourceProvider> _providers;
    private readonly Dictionary<string, IRecordSink> _sinks;
    private readonly Dictionary<string, CompiledScenario> _pinned = new(StringComparer.Ordinal);
    private readonly object _pinnedGate = new();
    private readonly string _dataKey;

    /// <summary>Creates an engine over a scenario source and the MAX API.</summary>
    /// <param name="source">Live scenario provider (hot-reload aware).</param>
    /// <param name="api">MAX API used for all sends/answers (transport is not duplicated here).</param>
    /// <param name="options">Engine options.</param>
    /// <param name="storage">Session persistence; in-memory by default (swap for a durable store in production).</param>
    public ScenarioEngine(
        IScenarioSource source,
        IMaxBotApi api,
        ScenarioEngineOptions? options = null,
        IDialogStateStorage? storage = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _options = options ?? new ScenarioEngineOptions();
        _storage = storage ?? new InMemoryDialogStateStorage();
        _store = _options.Store ?? new JsonFileScenarioStore(_options.DataDirectory ?? Path.Combine(Directory.GetCurrentDirectory(), "scenario-data"));
        _dataKey = "session";
        _providers = _options.MenuProviders.ToDictionary(p => p.Name, StringComparer.Ordinal);
        _sinks = _options.RecordSinks.ToDictionary(s => s.Target, StringComparer.Ordinal);
        KnownRecordTargets = new HashSet<string>(
            ScenarioLoader.BuiltInRecordTargets.Concat(_sinks.Keys), StringComparer.Ordinal);
    }

    /// <summary>Record targets the engine can resolve at load time (built-ins plus registered sinks) — feed to <see cref="ScenarioLoader"/>.</summary>
    public IReadOnlySet<string> KnownRecordTargets { get; }

    /// <summary>Routes the three relevant update kinds into the engine (payload prefix filtering included).</summary>
    public ScenarioEngine RegisterOn(UpdateRouter router)
    {
        router
            .OnMessage(ProcessMessageAsync)
            .OnCallback(ProcessCallbackAsync)
            .OnBotStarted(ProcessBotStartedAsync);
        return this;
    }

    // ================================================================ entry points

    /// <summary>Handles <c>bot_started</c>: always (re)starts the scenario (§5.1.2).</summary>
    public Task ProcessBotStartedAsync(BotStartedUpdate update, CancellationToken cancellationToken = default)
    {
        var userId = update.User.UserId.ToString(CultureInfo.InvariantCulture);
        return RunExclusiveAsync(SessionKey(userId), () =>
            StartAsync(userId, update.User.DisplayName, ScenarioIdFromPayload(update.Payload), cancellationToken));
    }

    /// <summary>Handles an incoming message: start commands, waiting question/capture answers, help (§5.1).</summary>
    public Task ProcessMessageAsync(MessageCreatedUpdate update, CancellationToken cancellationToken = default)
    {
        var message = update.Message;
        var userId = message.Sender?.UserId.ToString(CultureInfo.InvariantCulture);
        if (userId is null)
        {
            return Task.CompletedTask;
        }

        var text = message.Text?.Trim() ?? string.Empty;
        var contact = message.Body?.Attachments?.FirstOrDefault(a => a.Type == "contact");
        return RunExclusiveAsync(SessionKey(userId), () =>
            RouteMessageAsync(userId, message.Sender?.DisplayName, text, contact, cancellationToken));
    }

    /// <summary>Handles a pressed button: parses the <c>sb1:</c> payload and advances the session (§6.2).</summary>
    public Task ProcessCallbackAsync(MessageCallbackUpdate update, CancellationToken cancellationToken = default)
    {
        var payload = ScenarioPayloadCodec.Parse(update.Callback.Payload);
        if (payload is null)
        {
            return Task.CompletedTask; // not an engine button — another handler's business.
        }

        var userId = update.Callback.User.UserId.ToString(CultureInfo.InvariantCulture);
        return RunExclusiveAsync(SessionKey(userId), () =>
            RouteCallbackAsync(userId, update.Callback.User.DisplayName, update.Callback.CallbackId, payload, cancellationToken));
    }

    /// <summary>
    /// Delivers due reminders and fires due capture timeouts (§7.8 scan contract, D7/D8).
    /// Hosts call this every ~60 s (BackgroundService/Hangfire); tests inject <see cref="TimeProvider"/>.
    /// </summary>
    public async Task ScanDueAsync(CancellationToken cancellationToken = default)
    {
        var nowUnix = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds();

        foreach (var reminder in await _store.GetDueRemindersAsync(nowUnix, cancellationToken).ConfigureAwait(false))
        {
            // Serialize reminder delivery + resume against the same user's events (§5.2).
            await RunExclusiveAsync(SessionKey(reminder.UserId),
                () => DeliverReminderAsync(reminder, cancellationToken)).ConfigureAwait(false);
        }

        foreach (var (key, capture) in _captureTimers.ToList())
        {
            if (capture.DueUnix <= nowUnix)
            {
                _captureTimers.TryRemove(key, out _);
                await RunExclusiveAsync(key, () => ExpireCaptureAsync(key, capture, cancellationToken)).ConfigureAwait(false);
            }
        }
    }

    // ================================================================ routing core

    private async Task RunExclusiveAsync(string key, Func<Task> action)
    {
        // §5.2: one session is a sequential automaton — serialize all work per session key.
        var gate = _sessionGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task RouteMessageAsync(
        string userId, string? userName, string text, Attachment? contact, CancellationToken cancellationToken)
    {
        var key = SessionKey(userId);
        var (session, _) = await LoadSessionAsync(key, cancellationToken).ConfigureAwait(false);

        if (text.StartsWith("/start", StringComparison.OrdinalIgnoreCase))
        {
            var scenarioId = text.Length > "/start".Length ? text["/start".Length..].Trim() : null;
            await StartAsync(userId, userName, string.IsNullOrEmpty(scenarioId) ? null : scenarioId, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (session is null)
        {
            await SendAsync(userId, _options.StartHintText, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!TryResolvePinned(session, out var snapshot))
        {
            await SendAsync(userId, _options.ReloadingText, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Event-based TTL check (§5.1.5): a dead session restarts on the next start command only.
        var idle = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds() - session.LastActiveUnix;
        if (idle > snapshot.Limits.SessionTtlMinutes * 60L)
        {
            await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            await SendAsync(userId, _options.StartHintText, cancellationToken).ConfigureAwait(false);
            return;
        }

        session.LastActiveUnix = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds();

        if (session.WaitingOn is null)
        {
            // Should not happen (the loop always parks at a waiting node); steer back sanely.
            await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            await SendAsync(userId, _options.StartHintText, cancellationToken).ConfigureAwait(false);
            return;
        }

        var waiting = snapshot.GetNode(session.WaitingOn);
        switch (waiting.Type)
        {
            case ScenarioNodeType.Capture when contact is not null:
                await HandleContactAsync(key, session, snapshot, waiting, contact, cancellationToken).ConfigureAwait(false);
                return;

            case ScenarioNodeType.Capture:
                await HandleCaptureTextAsync(key, session, snapshot, waiting, cancellationToken).ConfigureAwait(false);
                return;

            case ScenarioNodeType.Question:
                await HandleQuestionAnswerAsync(key, session, snapshot, waiting, text, cancellationToken).ConfigureAwait(false);
                return;

            default:
                await SendAsync(userId, _options.StartHintText, cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    private async Task RouteCallbackAsync(string userId, string? userName, string callbackId, ScenarioPayload payload, CancellationToken cancellationToken)
    {
        var key = SessionKey(userId);
        var (session, _) = await LoadSessionAsync(key, cancellationToken).ConfigureAwait(false);

        // §6.3: any mismatch → polite toast, session untouched, W5xx event logged.
        if (session is null
            || session.ScenarioId != payload.ScenarioId
            || session.SnapshotHash8 != payload.SnapshotHash8
            || session.WaitingOn != payload.NodeId)
        {
            await StaleAsync(callbackId, "callback on a closed/foreign session", cancellationToken).ConfigureAwait(false);
            return;
        }

        var active = _source.TryGet(payload.ScenarioId);
        if (active is null)
        {
            await _api.AnswerCallbackAsync(callbackId, CallbackAnswer.Notify(_options.ReloadingText), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!active.SnapshotHash8.Equals(payload.SnapshotHash8, StringComparison.Ordinal)
            || !session.SnapshotHash.Equals(active.SnapshotHash, StringComparison.Ordinal))
        {
            await StaleAsync(callbackId, $"payload snapshot {payload.SnapshotHash8} != active {active.SnapshotHash8}", cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!TryResolvePinned(session, out var snapshot))
        {
            await _api.AnswerCallbackAsync(callbackId, CallbackAnswer.Notify(_options.ReloadingText), cancellationToken).ConfigureAwait(false);
            return;
        }

        var row = payload.Row ?? -1;
        var column = payload.Column ?? -1;
        var button = row >= 0 && row < session.KeyboardLayout.Count && column >= 0 && column < session.KeyboardLayout[row].Count
            ? session.KeyboardLayout[row][column]
            : null;

        if (button is null)
        {
            await StaleAsync(callbackId, $"payload index r{row}c{column} not in session layout", cancellationToken).ConfigureAwait(false);
            return;
        }

        session.UserName = userName ?? session.UserName;
        await _api.AnswerCallbackAsync(callbackId, CallbackAnswer.Notify(_options.PressedToast), cancellationToken).ConfigureAwait(false);

        session.WaitingOn = null;
        session.KeyboardLayout.Clear();
        session.Retries = 0;
        if (button.Saves is not null)
        {
            foreach (var (name, value) in button.Saves)
            {
                session.Vars[name] = value;
            }
        }

        var target = button.Goto ?? snapshot.GetNode(payload.NodeId).Str("onSelect") ?? snapshot.EntryNodeId;
        await RunLoopAsync(key, session, snapshot, target, cancellationToken).ConfigureAwait(false);
    }

    private async Task StartAsync(string userId, string? userName, string? scenarioId, CancellationToken cancellationToken)
    {
        CompiledScenario? scenario;
        if (scenarioId is null)
        {
            var loaded = _source.GetStatus().Where(s => s.IsLoaded).Select(s => s.Id).ToList();
            scenario = loaded.Count == 1 ? _source.TryGet(loaded[0]) : null;
            if (loaded.Count > 1)
            {
                await SendAsync(userId, $"Доступны сценарии: {string.Join(", ", loaded)} — напишите /start <имя>.", cancellationToken).ConfigureAwait(false);
                return;
            }
        }
        else
        {
            scenario = _source.TryGet(scenarioId);
            if (scenario is null)
            {
                await SendAsync(userId,
                    _source.GetStatus().Any(s => s.Id == scenarioId) ? _options.ReloadingText : _options.StartHintText,
                    cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        if (scenario is null)
        {
            await SendAsync(userId, _options.ReloadingText, cancellationToken).ConfigureAwait(false);
            return;
        }

        var key = SessionKey(userId);
        var now = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds();
        var session = new ScenarioSession
        {
            ScenarioId = scenario.Id,
            UserId = userId,
            UserName = userName,
            SnapshotHash = scenario.SnapshotHash,
            NodeId = scenario.EntryNodeId,
            StartedUnix = now,
            LastActiveUnix = now,
        };

        PinSnapshot(scenario);
        await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false); // "start always restarts" (§5.1.2).
        await RunLoopAsync(key, session, scenario, scenario.EntryNodeId, cancellationToken).ConfigureAwait(false);
    }

    // ================================================================ node loop

    private async Task RunLoopAsync(string key, ScenarioSession session, CompiledScenario snapshot, string startNodeId, CancellationToken cancellationToken)
    {
        var nodeId = startNodeId;
        var hops = 0;

        while (true)
        {
            if (++hops > snapshot.Limits.MaxHopsPerUpdate || ++session.Steps > snapshot.Limits.MaxSteps)
            {
                _options.Logger?.LogWarning("W221 scenario {Scenario}: step/hop budget tripped at node {Node}", snapshot.Id, nodeId);
                await SendAsync(SessionUserId(key), _options.TooLongText, cancellationToken).ConfigureAwait(false);
                await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
                return;
            }

            var node = snapshot.GetNode(nodeId);
            switch (node.Type)
            {
                case ScenarioNodeType.Start:
                case ScenarioNodeType.Message:
                    {
                        var text = RenderText(session, snapshot, node.Str("text"));
                        if (text.Length > 0 && !await SendAsync(SessionUserId(key), text, cancellationToken).ConfigureAwait(false))
                        {
                            return; // chat.denied → session closed (§5.3).
                        }

                        nodeId = Advance(node, "next") ?? snapshot.EntryNodeId;
                        continue;
                    }

                case ScenarioNodeType.Condition:
                    nodeId = ChooseBranch(session, snapshot, node) ?? snapshot.EntryNodeId;
                    continue;

                case ScenarioNodeType.Record:
                    if (!await ExecuteRecordAsync(session, snapshot, node, cancellationToken).ConfigureAwait(false))
                    {
                        return;
                    }

                    nodeId = Advance(node, "next") ?? snapshot.EntryNodeId;
                    continue;

                case ScenarioNodeType.Reminder:
                    await ScheduleReminderAsync(key, session, snapshot, node, cancellationToken).ConfigureAwait(false);
                    nodeId = Advance(node, "next") ?? snapshot.EntryNodeId;
                    continue;

                case ScenarioNodeType.End:
                    {
                        var text = RenderText(session, snapshot, node.Str("text"));
                        if (text.Length > 0)
                        {
                            await SendAsync(SessionUserId(key), text, cancellationToken).ConfigureAwait(false);
                        }

                        await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                case ScenarioNodeType.Question:
                    {
                        var prompt = RenderText(session, snapshot, node.Str("text") ?? node.Str("question"));
                        if (!await SendAsync(SessionUserId(key), prompt, cancellationToken).ConfigureAwait(false))
                        {
                            return;
                        }

                        session.WaitingOn = node.Id;
                        session.Retries = 0;
                        await SaveSessionAsync(key, session, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                case ScenarioNodeType.Menu:
                    if (!await ShowMenuAsync(key, session, snapshot, node, cancellationToken).ConfigureAwait(false))
                    {
                        return;
                    }

                    return;

                case ScenarioNodeType.Capture:
                    {
                        var prompt = RenderText(session, snapshot, node.Str("text"));
                        var keyboard = Keyboard.Builder().AddRow(Button.RequestContact(node.Str("buttonText") ?? "📱 Поделиться контактом")).Build();
                        if (!await SendKeyboardAsync(SessionUserId(key), prompt, keyboard, cancellationToken).ConfigureAwait(false))
                        {
                            return;
                        }

                        session.WaitingOn = node.Id;
                        session.SkipRetries = 0;
                        var timeout = node.Raw["timeoutMinutes"]?.GetValueKind() == JsonValueKind.Number
                            ? node.Raw["timeoutMinutes"]!.GetValue<double>()
                            : 0;
                        session.CaptureDueUnix = timeout > 0
                            ? _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds() + (long)(timeout * 60)
                            : null;
                        if (session.CaptureDueUnix is { } due)
                        {
                            _captureTimers[key] = (due, snapshot.Id, session.SnapshotHash, node.Id);
                        }

                        await SaveSessionAsync(key, session, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                default:
                    await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
                    return;
            }
        }
    }

    private async Task<bool> ShowMenuAsync(string key, ScenarioSession session, CompiledScenario snapshot, ScenarioNode node, CancellationToken cancellationToken)
    {
        session.KeyboardLayout = new List<List<SessionButton>>();
        IReadOnlyList<IReadOnlyList<SessionButton>> buttons;

        if (node.Raw["source"] is JsonObject source)
        {
            var providerName = source["provider"]?.GetValueKind() == JsonValueKind.String ? source["provider"]!.GetValue<string>() : null;
            if (providerName is null || !_providers.TryGetValue(providerName, out var provider))
            {
                _options.Logger?.LogError("menu source provider {Provider} is not registered (node {Node})", providerName, node.Id);
                await SendAsync(SessionUserId(key), "Бот временно не может показать варианты, попробуйте /start позже.", cancellationToken).ConfigureAwait(false);
                await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
                return false;
            }

            var spec = new MenuSourceSpec(
                providerName,
                source["action"]?.GetValueKind() == JsonValueKind.String ? source["action"]!.GetValue<string>() : null,
                (source["args"] as JsonObject)?.Where(p => p.Value?.GetValueKind() == JsonValueKind.String)
                    .ToDictionary(p => p.Key, p => RenderText(session, snapshot, p.Value!.GetValue<string>()), StringComparer.Ordinal)
                ?? new Dictionary<string, string>(StringComparer.Ordinal));

            IReadOnlyList<MenuButton> resolved;
            try
            {
                resolved = await provider.ResolveAsync(spec, session, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _options.Logger?.LogError(ex, "menu source provider {Provider} failed (node {Node})", providerName, node.Id);
                await SendAsync(SessionUserId(key), "Не получилось загрузить варианты, попробуйте ещё раз /start.", cancellationToken).ConfigureAwait(false);
                await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
                return false;
            }

            if (resolved.Count == 0)
            {
                var onEmpty = node.Str("onEmpty");
                if (onEmpty is not null)
                {
                    await RunLoopAsync(key, session, snapshot, onEmpty, cancellationToken).ConfigureAwait(false);
                    return true;
                }
            }

            var generated = Batch(
                    resolved.Select(b => new SessionButton
                    {
                        Text = b.Text,
                        Goto = b.Goto,
                        Saves = b.Save is null ? null : new Dictionary<string, string?>(b.Save, StringComparer.Ordinal),
                    }),
                    ScenarioLimits.MaxButtonsPerRow)
                .ToList();
            var tail = ParseRows(node, "rowsTail");
            buttons = generated.Concat(tail).ToList();
        }
        else
        {
            buttons = ParseRows(node, "rows");
        }

        if (buttons.Count == 0)
        {
            _options.Logger?.LogWarning("menu node {Node} produced an empty keyboard", node.Id);
            await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            return false;
        }

        var keyboard = Keyboard.Builder();
        for (var r = 0; r < buttons.Count; r++)
        {
            var rowButtons = buttons[r];
            var wireRow = new Button[rowButtons.Count];
            for (var c = 0; c < rowButtons.Count; c++)
            {
                wireRow[c] = Button.Callback(
                    rowButtons[c].Text,
                    ScenarioPayloadCodec.Build(snapshot.Id, snapshot.SnapshotHash8, node.Id, r, c));
            }

            keyboard.AddRow(wireRow);
        }

        var text = RenderText(session, snapshot, node.Str("text"));
        if (!await SendKeyboardAsync(SessionUserId(key), text, keyboard.Build(), cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        session.KeyboardLayout = buttons.Select(r => r.ToList()).ToList();
        session.WaitingOn = node.Id;
        await SaveSessionAsync(key, session, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static string ButtonLabel(ScenarioNode node, IReadOnlyList<IReadOnlyList<SessionButton>> buttons, IReadOnlyList<SessionButton> row, SessionButton button, int col)
    {
        _ = node;
        _ = buttons;
        _ = row;
        _ = col;
        return button.Text;
    }

    // ================================================================ waitings

    private async Task HandleQuestionAnswerAsync(string key, ScenarioSession session, CompiledScenario snapshot, ScenarioNode node, string text, CancellationToken cancellationToken)
    {
        var maxRetries = node.Raw["maxRetries"]?.GetValueKind() == JsonValueKind.Number
            ? (int)node.Raw["maxRetries"]!.GetValue<double>()
            : ScenarioLimits.MaxQuestionRetries;

        var (valid, reason) = ValidateAnswer(node, text);
        if (valid)
        {
            var saveTo = node.Str("saveTo");
            if (saveTo is not null)
            {
                session.Vars[saveTo] = NormalizeForType(node, text);
            }

            session.WaitingOn = null;
            session.Retries = 0;
            await RunLoopAsync(key, session, snapshot, Advance(node, "next") ?? snapshot.EntryNodeId, cancellationToken).ConfigureAwait(false);
            return;
        }

        session.Retries++;
        if (session.Retries > maxRetries)
        {
            var onFail = node.Str("onFail");
            session.WaitingOn = null;
            session.Retries = 0;
            if (onFail is null)
            {
                await SendAsync(SessionUserId(key), "Не получилось, начнём заново 🙏 /start", cancellationToken).ConfigureAwait(false);
                await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
                return;
            }

            await RunLoopAsync(key, session, snapshot, onFail, cancellationToken).ConfigureAwait(false);
            return;
        }

        await SaveSessionAsync(key, session, cancellationToken).ConfigureAwait(false);
        var retry = RenderText(session, snapshot, node.Str("retryText") ?? "Не получилось, попробуйте ещё раз.");
        if (!string.IsNullOrEmpty(reason))
        {
            retry += $"\n({reason})";
        }

        await SendAsync(SessionUserId(key), retry, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleCaptureTextAsync(string key, ScenarioSession session, CompiledScenario snapshot, ScenarioNode node, CancellationToken cancellationToken)
    {
        // Text instead of a contact card (§7.6): onSkip path, max 2 reprompts, then close.
        var onSkip = node.Str("onSkip");
        if (onSkip is not null)
        {
            session.WaitingOn = null;
            _captureTimers.TryRemove(key, out _);
            await RunLoopAsync(key, session, snapshot, onSkip, cancellationToken).ConfigureAwait(false);
            return;
        }

        session.SkipRetries++;
        if (session.SkipRetries > ScenarioLimits.MaxCaptureTextRetries)
        {
            await SendAsync(SessionUserId(key), "Не получилось получить контакт 🙏 /start", cancellationToken).ConfigureAwait(false);
            await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            return;
        }

        await SaveSessionAsync(key, session, cancellationToken).ConfigureAwait(false);
        await SendAsync(SessionUserId(key), "Нужен именно контакт — нажмите кнопку 🙏", cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleContactAsync(string key, ScenarioSession session, CompiledScenario snapshot, ScenarioNode node, Attachment contact, CancellationToken cancellationToken)
    {
        var fields = ParseContact(contact);
        var savedAny = false;
        if (node.Raw["saveTo"] is JsonObject saveTo)
        {
            foreach (var (field, varName) in saveTo)
            {
                if (varName?.GetValueKind() == JsonValueKind.String && fields.TryGetValue(field, out var value))
                {
                    session.Vars[varName.GetValue<string>()] = value;
                    savedAny = true;
                }
            }
        }

        if (!savedAny)
        {
            // W531: empty/partial contact attachment — keep waiting until timeout (§7.6).
            _options.Logger?.LogWarning("W531 contact attachment without usable fields (node {Node})", node.Id);
            await SaveSessionAsync(key, session, cancellationToken).ConfigureAwait(false);
            return;
        }

        session.WaitingOn = null;
        _captureTimers.TryRemove(key, out _);
        // Success transition after a contact card arrives. The spec §7.6 omits it (known gap,
        // fixed by the spec amendment): canonical name is "next"; "success" is accepted as alias.
        var next = node.Str("next") ?? node.Str("success");
        if (next is null)
        {
            // Capture with no success transition closes the session silently.
            await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunLoopAsync(key, session, snapshot, next, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExpireCaptureAsync(string key, (long DueUnix, string Scenario, string Hash, string NodeId) capture, CancellationToken cancellationToken)
    {
        var (session, _) = await LoadSessionAsync(key, cancellationToken).ConfigureAwait(false);
        if (session is null || session.WaitingOn != capture.NodeId || session.ScenarioId != capture.Scenario)
        {
            return;
        }

        if (!TryResolvePinned(session, out var snapshot))
        {
            return;
        }

        var node = snapshot.GetNode(capture.NodeId);
        var onTimeout = node.Str("onTimeout");
        session.WaitingOn = null;
        if (onTimeout is null)
        {
            await _storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunLoopAsync(key, session, snapshot, onTimeout, cancellationToken).ConfigureAwait(false);
    }

    // ================================================================ record / reminder

    private async Task<bool> ExecuteRecordAsync(ScenarioSession session, CompiledScenario snapshot, ScenarioNode node, CancellationToken cancellationToken)
    {
        var target = node.Str("target") ?? "lead";
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (node.Raw["fields"] is JsonObject rawFields)
        {
            foreach (var (key, value) in rawFields)
            {
                fields[key] = value?.GetValueKind() switch
                {
                    JsonValueKind.String => RenderText(session, snapshot, value.GetValue<string>()),
                    JsonValueKind.Number => value.GetValue<JsonElement>().GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => null,
                };
            }
        }

        string recordId;
        Dictionary<string, string?>? extraVars = null;

        if (_sinks.TryGetValue(target, out var sink))
        {
            var result = await sink.SaveAsync(fields, session, cancellationToken).ConfigureAwait(false);
            recordId = result.RecordId;
            extraVars = result.SetVars is null ? null : new Dictionary<string, string?>(result.SetVars, StringComparer.Ordinal);
        }
        else
        {
            recordId = Guid.NewGuid().ToString("N");
            if (target == "booking")
            {
                // Built-in booking sink: the only computing sink in v1 (§7.7) — remindAt = start − offset.
                var startUnix = ParseLong(fields.GetValueOrDefault("startUnix"));
                var offsetRaw = ParseLong(fields.GetValueOrDefault("remindOffsetHours"));
                var offsetHours = offsetRaw > 0 ? (int)offsetRaw : 24;
                if (startUnix > 0)
                {
                    extraVars ??= new Dictionary<string, string?>(StringComparer.Ordinal);
                    extraVars["__remindAtUnix"] = (startUnix - offsetHours * 3600L).ToString(CultureInfo.InvariantCulture);
                }
            }
        }

        var saveAs = node.Str("saveAs");
        if (saveAs is not null)
        {
            session.Vars[saveAs] = recordId;
            if (extraVars is not null)
            {
                foreach (var (key, value) in extraVars)
                {
                    session.Vars[$"{saveAs}.{key.TrimStart('_')}"] = value;
                }
            }
        }

        await _store.AppendRecordAsync(new ScenarioRecordRow
        {
            Id = recordId,
            Scenario = snapshot.Id,
            Target = target,
            UserId = session.UserId ?? "unknown",
            TsUnix = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds(),
            FieldsJson = JsonSerializer.Serialize(fields),
        }, cancellationToken).ConfigureAwait(false);

        return true;

        static long ParseLong(string? value) =>
            long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    private async Task ScheduleReminderAsync(string key, ScenarioSession session, CompiledScenario snapshot, ScenarioNode node, CancellationToken cancellationToken)
    {
        long dueUnix;
        if (node.Str("delay") is { } delay && ScenarioValidator.TryParseIso8601Duration(delay) is { } span)
        {
            dueUnix = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds() + (long)span.TotalSeconds;
        }
        else
        {
            var varName = (node.Raw["at"] as JsonObject)?["var"]?.GetValue<string>();
            var raw = varName is null ? null : ResolveVar(session, snapshot, varName);
            dueUnix = long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        }

        if (dueUnix <= 0)
        {
            _options.Logger?.LogWarning("reminder node {Node}: time source did not resolve, skipping", node.Id);
            return;
        }

        await _store.ScheduleReminderAsync(new ScenarioReminderRow
        {
            Key = $"{snapshot.Id}:{key}:{node.Id}",
            UserId = SessionUserId(key),
            Scenario = snapshot.Id,
            SnapshotHash = session.SnapshotHash,
            NodeId = node.Id,
            Text = RenderText(session, snapshot, node.Str("text")),
            Then = node.Str("then"),
            DueUnix = dueUnix,
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeliverReminderAsync(ScenarioReminderRow reminder, CancellationToken cancellationToken)
    {
        var sent = await SendAsync(reminder.UserId, reminder.Text, cancellationToken).ConfigureAwait(false);
        if (!sent)
        {
            // chat.denied / suspended dialog: treat as delivered-and-done, do not loop forever.
            await _store.MarkReminderSentAsync(reminder.Key, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _store.MarkReminderSentAsync(reminder.Key, cancellationToken).ConfigureAwait(false);

        if (reminder.Then is null)
        {
            return;
        }

        var key = SessionKey(reminder.UserId);
        var (session, _) = await LoadSessionAsync(key, cancellationToken).ConfigureAwait(false);
        var pinned = FindPinned(reminder.Scenario, reminder.SnapshotHash) ?? _source.TryGet(reminder.Scenario);
        if (session is null || pinned is null
            || session.ScenarioId != reminder.Scenario
            || !session.SnapshotHash.Equals(reminder.SnapshotHash, StringComparison.Ordinal))
        {
            _options.Logger?.LogWarning("W541 reminder resumed dead session {Key}", key);
            return;
        }

        var ttlAgo = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds() - session.LastActiveUnix;
        if (ttlAgo > pinned.Limits.SessionTtlMinutes * 60L)
        {
            _options.Logger?.LogWarning("W541 reminder session {Key} expired by TTL", key);
            return;
        }

        await RunLoopAsync(key, session, pinned, reminder.Then, cancellationToken).ConfigureAwait(false);
    }

    // ================================================================ validation helpers

    private static (bool Valid, string? Reason) ValidateAnswer(ScenarioNode node, string text)
    {
        if (node.Raw["validate"] is not JsonObject validate)
        {
            return (text.Length > 0, "пустой ответ");
        }

        var type = validate["type"]?.GetValue<string>();
        var trimmed = text.Trim();

        var (typedOk, typedReason) = type switch
        {
            "number" => (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _), "нужно число"),
            "phone" => (NormalizePhone(trimmed) is not null, "нужен телефон в формате +7…"),
            _ => (trimmed.Length > 0, "пустой ответ"),
        };

        if (!typedOk)
        {
            return (false, typedReason);
        }

        var min = validate["minLength"]?.GetValueKind() == JsonValueKind.Number ? (int)validate["minLength"]!.GetValue<double>() : 0;
        var max = validate["maxLength"]?.GetValueKind() == JsonValueKind.Number ? (int)validate["maxLength"]!.GetValue<double>() : int.MaxValue;
        if (trimmed.Length < min || trimmed.Length > max)
        {
            return (false, $"длина должна быть {min}–{max} символов");
        }

        if (validate["pattern"]?.GetValueKind() == JsonValueKind.String)
        {
            try
            {
                if (!Regex.IsMatch(trimmed, validate["pattern"]!.GetValue<string>(), RegexOptions.None, TimeSpan.FromMilliseconds(100)))
                {
                    return (false, "не соответствует формату");
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // W522: regex timeout counts as invalid (§7.4).
                return (false, "слишком сложный шаблон, не подошло");
            }
            catch (ArgumentException)
            {
                return (false, "некорректный шаблон");
            }
        }

        return (true, null);
    }

    private static string? NormalizeForType(ScenarioNode node, string text)
    {
        var type = (node.Raw["validate"] as JsonObject)?["type"]?.GetValue<string>();
        return type == "phone" ? NormalizePhone(text.Trim()) ?? text.Trim() : text.Trim();
    }

    /// <summary>Normalizes <c>8</c>/<c>+7</c>/<c>7</c> prefixed phone numbers to <c>+7XXXXXXXXXX</c> (§7.4).</summary>
    internal static string? NormalizePhone(string raw)
    {
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length == 11 && (digits[0] is '7' or '8'))
        {
            return "+7" + digits[1..];
        }

        return null;
    }

    private static Dictionary<string, string> ParseContact(Attachment contact)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (contact.RawPayload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return result;
        }

        void Read(JsonElement payload, bool isRoot)
        {
            if (payload.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!result.ContainsKey("name") && payload.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            {
                result["name"] = name.GetString()!;
            }

            if (!result.ContainsKey("phone"))
            {
                if (payload.TryGetProperty("phone", out var phone) && phone.ValueKind == JsonValueKind.String)
                {
                    result["phone"] = phone.GetString()!;
                }
                else if (payload.TryGetProperty("phones", out var phones) && phones.ValueKind == JsonValueKind.Array)
                {
                    var first = phones.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.String);
                    if (first.ValueKind == JsonValueKind.String)
                    {
                        result["phone"] = first.GetString()!;
                    }
                }
            }

            if (!isRoot)
            {
                return;
            }

            if (payload.TryGetProperty("max_info", out var maxInfo))
            {
                Read(maxInfo, false);
            }

            if (payload.TryGetProperty("vcf_info", out var vcf))
            {
                Read(vcf, false);
            }
        }

        // The wire shape wraps the contact fields in a "payload" object; tolerate both shapes.
        var root = contact.RawPayload;
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("payload", out var inner)
            && inner.ValueKind == JsonValueKind.Object)
        {
            root = inner;
        }

        Read(root, true);
        return result;
    }

    // ================================================================ condition eval

    private string? ChooseBranch(ScenarioSession session, CompiledScenario snapshot, ScenarioNode node)
    {
        if (node.Raw["branches"] is JsonArray branches)
        {
            foreach (var branch in branches.OfType<JsonObject>())
            {
                if (branch["when"] is JsonObject when && Matches(session, snapshot, when))
                {
                    return branch["goto"]?.GetValue<string>();
                }
            }
        }

        return node.Str("else");
    }

    private bool Matches(ScenarioSession session, CompiledScenario snapshot, JsonObject when)
    {
        var name = when["var"]?.GetValue<string>();
        var op = when["op"]?.GetValue<string>() ?? "eq";
        var actual = name is null ? null : ResolveVar(session, snapshot, name);

        if (op == "exists")
        {
            return actual is not null && actual.Length > 0;
        }

        if (op == "notExists")
        {
            return actual is null || actual.Length == 0;
        }

        // §7.5: `in` takes a JSON array in `value`. It must be resolved before the scalar
        // `expected` below (an array yields null there), otherwise the null guard would
        // swallow every array match (t29 fix; golden condition-else trace).
        if (op == "in" && when["value"] is JsonArray inOptions)
        {
            return actual is not null && inOptions
                .OfType<JsonNode>()
                .Select(o => o.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : o.ToJsonString())
                .Any(o => string.Equals(actual, o, StringComparison.Ordinal));
        }

        var expected = when["value"] switch
        {
            JsonNode value when value.GetValueKind() == JsonValueKind.String => RenderText(session, snapshot, value.GetValue<string>()),
            JsonNode value when value.GetValueKind() == JsonValueKind.Number => value.GetValue<JsonElement>().GetRawText(),
            JsonNode value when value.GetValueKind() == JsonValueKind.True => "true",
            JsonNode value when value.GetValueKind() == JsonValueKind.False => "false",
            _ => null,
        };

        if (actual is null || expected is null)
        {
            return false;
        }

        switch (op)
        {
            case "eq":
                return string.Equals(actual, expected, StringComparison.Ordinal);
            case "ne":
                return !string.Equals(actual, expected, StringComparison.Ordinal);
            case "contains":
                return actual.Contains(expected, StringComparison.Ordinal);
            case "startsWith":
                return actual.StartsWith(expected, StringComparison.Ordinal);
            case "in":
                return when["value"] is JsonArray options
                    && options.OfType<JsonNode>().Select(o => o.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : o.ToJsonString())
                        .Any(o => string.Equals(actual, o, StringComparison.Ordinal));
            case "gt" or "gte" or "lt" or "lte":
                {
                    if (!TryNumber(actual, out var a) || !TryNumber(expected, out var b))
                    {
                        return false; // non-numeric gt = no match, fall to next branch (§7.5).
                    }

                    return op switch
                    {
                        "gt" => a > b,
                        "gte" => a >= b,
                        "lt" => a < b,
                        _ => a <= b,
                    };
                }

            default:
                return false;
        }

        static bool TryNumber(string value, out double result) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    // ================================================================ plumbing

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long DueUnix, string Scenario, string Hash, string NodeId)> _captureTimers = new(StringComparer.Ordinal);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _sessionGates = new(StringComparer.Ordinal);

    private static string SessionKey(string userId) => $"scn:user:{userId}";

    private static string SessionUserId(string key) => key.StartsWith("scn:user:", StringComparison.Ordinal) ? key["scn:user:".Length..] : key;

    private static string SessionUserId(ScenarioSession session) => session.UserId ?? "unknown";

    private static string Advance(ScenarioNode node, string field) => node.Str(field) ?? throw new InvalidOperationException($"node \"{node.Id}\" has no \"{field}\"");

    private string RenderText(ScenarioSession session, CompiledScenario snapshot, string? template)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        var scenarioVars = snapshot.Vars.ToDictionary(p => p.Key, p => (string?)ScenarioTextRenderer.JsonScalarToText(p.Value), StringComparer.Ordinal);
        var sys = ScenarioTextRenderer.BuildSysVars(snapshot.Id, session.UserId ?? string.Empty, session.UserName);
        var missing = new List<string>();
        var rendered = ScenarioTextRenderer.Render(template, session.Vars, scenarioVars, sys, missing);
        if (missing.Count > 0)
        {
            // §4: null variable renders empty + warning log, never breaks a node.
            _options.Logger?.LogWarning("unresolved variables at runtime: {Vars} (scenario {Scenario})", string.Join(",", missing), snapshot.Id);
        }

        return rendered.Length > ScenarioLimits.MaxTextChars ? rendered[..ScenarioLimits.MaxTextChars] : rendered;
    }

    private string? ResolveVar(ScenarioSession session, CompiledScenario snapshot, string name)
    {
        if (session.Vars.TryGetValue(name, out var sessionValue))
        {
            return sessionValue;
        }

        if (name.StartsWith("sys.", StringComparison.Ordinal))
        {
            return ScenarioTextRenderer
                .BuildSysVars(snapshot.Id, session.UserId ?? string.Empty, session.UserName)
                .GetValueOrDefault(name);
        }

        return snapshot.Vars.TryGetValue(name, out var constant) ? ScenarioTextRenderer.JsonScalarToText(constant) : null;
    }

    private static List<IReadOnlyList<SessionButton>> ParseRows(ScenarioNode node, string field)
    {
        var rows = new List<IReadOnlyList<SessionButton>>();
        if (node.Raw[field] is not JsonArray rawRows)
        {
            return rows;
        }

        foreach (var rawRow in rawRows.OfType<JsonArray>())
        {
            rows.Add(rawRow.OfType<JsonObject>().Select(b => new SessionButton
            {
                Text = b["text"]?.GetValueKind() == JsonValueKind.String ? b["text"]!.GetValue<string>() : "…",
                Goto = b["goto"]?.GetValueKind() == JsonValueKind.String ? b["goto"]!.GetValue<string>() : null,
                Saves = ParseButtonSave(b["save"] as JsonObject),
            }).ToList());
        }

        return rows;
    }

    private static Dictionary<string, string?>? ParseButtonSave(JsonObject? save)
    {
        if (save is null)
        {
            return null;
        }

        var varName = save["var"]?.GetValueKind() == JsonValueKind.String ? save["var"]!.GetValue<string>() : null;
        if (varName is null)
        {
            return null;
        }

        var value = save["value"]?.GetValueKind() switch
        {
            JsonValueKind.String => save["value"]!.GetValue<string>(),
            JsonValueKind.Number => save["value"]!.GetValue<JsonElement>().GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => (string?)null,
        };

        return new Dictionary<string, string?>(StringComparer.Ordinal) { [varName] = value };
    }

    private void PinSnapshot(CompiledScenario snapshot)
    {
        lock (_pinnedGate)
        {
            _pinned[$"{snapshot.Id}@{snapshot.SnapshotHash}"] = snapshot;
        }
    }

    private CompiledScenario? FindPinned(string scenarioId, string hash)
    {
        lock (_pinnedGate)
        {
            return _pinned.GetValueOrDefault($"{scenarioId}@{hash}");
        }
    }

    private bool TryResolvePinned(ScenarioSession session, out CompiledScenario snapshot)
    {
        var pinned = FindPinned(session.ScenarioId, session.SnapshotHash)
            ?? EqualSnapshot(_source.TryGet(session.ScenarioId), session.SnapshotHash);
        if (pinned is null)
        {
            snapshot = null!;
            return false;
        }

        PinSnapshot(pinned);
        snapshot = pinned;
        return true;
    }

    private static CompiledScenario? EqualSnapshot(CompiledScenario? candidate, string hash) =>
        candidate is not null && candidate.SnapshotHash.Equals(hash, StringComparison.Ordinal) ? candidate : null;

    private async Task<(ScenarioSession? Session, DialogRecord Record)> LoadSessionAsync(string key, CancellationToken cancellationToken)
    {
        var record = await _storage.GetAsync(key, cancellationToken).ConfigureAwait(false) ?? new DialogRecord("scenario");
        var json = record.Data.TryGetValue(_dataKey, out var raw) ? raw as string : null;
        return (ScenarioSession.FromJson(json), record);
    }

    private async Task SaveSessionAsync(string key, ScenarioSession session, CancellationToken cancellationToken)
    {
        var record = await _storage.GetAsync(key, cancellationToken).ConfigureAwait(false) ?? new DialogRecord("scenario");
        record.Data[_dataKey] = session.ToJson();
        record.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _storage.SetAsync(key, record, cancellationToken).ConfigureAwait(false);
    }

    private async Task StaleAsync(string callbackId, string reason, CancellationToken cancellationToken)
    {
        // §6.3 W5xx: toast, session untouched.
        _options.Logger?.LogWarning("W5xx stale callback: {Reason}", reason);
        await _api.AnswerCallbackAsync(callbackId, CallbackAnswer.Notify(_options.StaleButtonToast), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends plain text; returns <c>false</c> when the session must close (chat.denied, §5.3).</summary>
    private async Task<bool> SendAsync(string userId, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        try
        {
            if (!long.TryParse(userId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            {
                _options.Logger?.LogError("cannot send to non-numeric user id {UserId}", userId);
                return false;
            }

            await _api.SendMessageAsync(SendMessageRequest.ToUser(id), NewMessageBody.FromText(text), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (MaxApiException ex) when (string.Equals(ex.ErrorCode, "chat.denied", StringComparison.Ordinal))
        {
            _options.Logger?.LogWarning("chat.denied for user {UserId} — closing session", userId);
            return false;
        }
    }

    /// <summary>Sends text + keyboard; same session-close semantics as <see cref="SendAsync"/>.</summary>
    private async Task<bool> SendKeyboardAsync(string userId, string text, Keyboard keyboard, CancellationToken cancellationToken)
    {
        try
        {
            if (!long.TryParse(userId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            {
                _options.Logger?.LogError("cannot send to non-numeric user id {UserId}", userId);
                return false;
            }

            await _api.SendMessageAsync(SendMessageRequest.ToUser(id), NewMessageBody.WithKeyboard(text.Length > 0 ? text : null, keyboard), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (MaxApiException ex) when (string.Equals(ex.ErrorCode, "chat.denied", StringComparison.Ordinal))
        {
            _options.Logger?.LogWarning("chat.denied for user {UserId} — closing session", userId);
            return false;
        }
    }

    private static string? ScenarioIdFromPayload(string? payload) =>
        string.IsNullOrWhiteSpace(payload) ? null : payload;

    /// <summary>Releases per-session gates.</summary>
    public void Dispose()
    {
        foreach (var gate in _sessionGates.Values)
        {
            gate.Dispose();
        }

        _sessionGates.Clear();
        GC.SuppressFinalize(this);
    }

    private static IEnumerable<IReadOnlyList<T>> Batch<T>(IEnumerable<T> source, int size)
    {
        var bucket = new List<T>(size);
        foreach (var item in source)
        {
            bucket.Add(item);
            if (bucket.Count == size)
            {
                yield return bucket;
                bucket = new List<T>(size);
            }
        }

        if (bucket.Count > 0)
        {
            yield return bucket;
        }
    }
}
