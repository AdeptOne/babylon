using MaxBotKit;
using MaxBotKit.Dialogs;
using MaxBotKit.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// ---------------------------------------------------------------------------
// MaxBotKit echo example.
//
// Demonstrates in ~100 lines:
//   * DI wiring via AddMaxBotKit (token from appsettings.json / env MAX_BOT_TOKEN)
//   * long polling with automatic reconnects (hosted service, started by host.Run)
//   * commands (/start, /help, /state)
//   * text echo + inline keyboards (callback, link, clipboard buttons)
//   * callback handling with toast notification and live keyboard counter
//   * a per-user dialog state machine (idle -> chatting) with a click counter
// ---------------------------------------------------------------------------

var builder = Host.CreateApplicationBuilder(args);

// One line wires client + router + polling + state machine.
builder.Services.AddMaxBotKit(builder.Configuration);

var host = builder.Build();

// Fail fast with actionable instructions when the token is missing — before any
// network call and before the polling loop starts.
try
{
    host.Services.GetRequiredService<IOptions<MaxBotOptions>>().Value.Validate();
}
catch (MaxBotConfigurationException ex)
{
    WriteHowToSetToken(ex.Message);
    return 1;
}

var router = host.Services.GetRequiredService<UpdateRouter>();
var api = host.Services.GetRequiredService<IMaxBotApi>();
var dialogs = host.Services.GetRequiredService<DialogStateMachine>();

ConfigureRouting(router, api, dialogs);

try
{
    // Ping the API once so an obviously bad token is reported immediately.
    var me = await api.GetMeAsync();
    Console.WriteLine($"Logged in as @{me.Username} (id {me.UserId}). Waiting for messages… Ctrl+C to stop.");
    await host.RunAsync();
}
catch (MaxApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
{
    Console.Error.WriteLine("The bot token was rejected by MAX (HTTP 401). Check MaxBot:BotToken / MAX_BOT_TOKEN.");
    return 1;
}
catch (MaxApiException ex)
{
    Console.Error.WriteLine($"MAX API is not reachable: {ex.Message}");
    if (ex.InnerException is System.Net.Http.HttpRequestException { } http &&
        http.InnerException is System.Security.Authentication.AuthenticationException)
    {
        Console.Error.WriteLine(
            "Hint: platform-api2.max.ru is signed with the Russian Trusted Root CA (Минцифры). " +
            "Add it to your trust store (copy root.pem to /usr/local/share/ca-certificates, " +
            "run update-ca-certificates) or point the runtime at a CA bundle via SSL_CERT_FILE.");
    }

    return 1;
}

return 0;

// ---------------------------------------------------------------------------

void ConfigureRouting(UpdateRouter router, IMaxBotApi api, DialogStateMachine dialogs)
{
    // Allow the idle -> chatting transition; every new user starts in "idle".
    dialogs.Allow("idle", "chatting");

    router.OnBotStarted(async (update, ct) =>
        await api.SendTextToUserAsync(update.User.UserId, "Привет! Напишите мне что-нибудь — я повторяю 📝, /help покажет команды.", ct));

    router.OnMessage(async (update, ct) =>
    {
        var message = update.Message;
        // В диалоге recipient.user_id — это сам бот (получатель входящего сообщения), человек —
        // sender.user_id; у bot_started chat_id — id диалога, слать надо на user.user_id.
        var userId = message.DialogUserId ?? message.Recipient.ChatId
            ?? throw new InvalidOperationException("Message carries no sender/recipient ids.");
        var text = message.Text ?? string.Empty;

        // Move new conversations to the "chatting" state on first message.
        await dialogs.TryTransitionAsync(Key(userId), "chatting", ct);

        if (text.StartsWith("/start", StringComparison.OrdinalIgnoreCase))
        {
            await api.SendTextToUserAsync(userId, "Бот на связи. Это MaxBotKit echo example 🚀", ct);
            return;
        }

        if (text.StartsWith("/help", StringComparison.OrdinalIgnoreCase))
        {
            var keyboard = Keyboard.Builder()
                .AddRow(Button.Link("Документация MAX", "https://dev.max.ru/docs-api"))
                .AddRow(Button.Clipboard("Скопировать токен-ключ", "MAX_BOT_TOKEN=<ваш токен>"))
                .Build();
            await api.SendMessageAsync(
                SendMessageRequest.ToUser(userId),
                NewMessageBody.WithKeyboard("Команды: /start /help /state", keyboard),
                ct);
            return;
        }

        if (text.StartsWith("/state", StringComparison.OrdinalIgnoreCase))
        {
            var record = await dialogs.GetOrCreateAsync(Key(userId), ct);
            var clicks = record.Data.TryGetValue("clicks", out var value) ? (int)value! : 0;
            await api.SendTextToUserAsync(userId, $"Состояние: {record.State}, нажатий кнопки: {clicks}", ct);
            return;
        }

        // Default behavior: echo + a counter button.
        var counter = Keyboard.Create(new Button[] { Button.Callback("Нажми меня", "counter:inc") });
        await api.SendMessageAsync(
            SendMessageRequest.ToUser(userId),
            NewMessageBody.WithKeyboard($"Вы написали: {text}", counter),
            ct);
    });

    router.OnCallback(async (update, ct) =>
    {
        if (update.Callback.Payload != "counter:inc")
        {
            await api.AnswerCallbackAsync(update.Callback.CallbackId, CallbackAnswer.Notify("Неизвестная кнопка"), ct);
            return;
        }

        var userId = update.Callback.User.UserId;

        // Atomic per-user counter through the dialog state machine.
        await dialogs.MutateAsync(Key(userId), record =>
            record.Data["clicks"] = (record.Data.TryGetValue("clicks", out var v) ? (int)v! : 0) + 1, ct);

        var clicks = (int)(await dialogs.GetOrCreateAsync(Key(userId), ct)).Data["clicks"]!;

        // Update the original message in place + show a toast to the pressing user.
        await api.AnswerCallbackAsync(update.Callback.CallbackId, new CallbackAnswer
        {
            Message = NewMessageBody.WithKeyboard(
                $"Нажато раз: {clicks}",
                Keyboard.Create(new Button[] { Button.Callback("Нажми меня", "counter:inc") })),
            Notification = $"+1 (всего {clicks})",
        }, ct);
    });
}

string Key(long userId) => $"user:{userId}";

void WriteHowToSetToken(string details)
{
    Console.Error.WriteLine("""
        ─────────────────────────────────────────────────────────────
        MaxBotKit EchoBot: не задан токен бота — запускать нечего.

        Как получить токен:
          1. Откройте платформу «MAX для бизнеса» (https://business.max.ru/self).
          2. Чат-боты → ваш бот → ⋮ → Настройки → скопируйте токен.

        Как передать токен (любой вариант):
          a) переменная окружения:  export MAX_BOT_TOKEN="<токен>"
          b) env-файл окружения:    MaxBot__BotToken=<токен>
          c) appsettings.json:      { "MaxBot": { "BotToken": "<токен>" } }

        Подробности:
        """);
    Console.Error.WriteLine(details);
    Console.Error.WriteLine("─────────────────────────────────────────────────────────────");
}
