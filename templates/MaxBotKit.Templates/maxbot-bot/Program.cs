using MaxBotKit;
using MaxBotKit.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

// ---------------------------------------------------------------------------
// MaxBotKit starter bot.
//
// A minimal working bot on MaxBotKit:
//   * DI wiring via AddMaxBotKit (token from the MaxBot section / env MAX_BOT_TOKEN)
//   * long polling as a hosted service (automatic restarts with backoff, 429/401 aware)
//   * /start and /help commands, text echo, inline keyboard
//   * callback handling with a toast notification
//
// Next steps: replace the echo with your business logic; for the full API
// (keyboards, dialogs, state machine, CA certificates) see the starter kit
// docs (docs/api-tour.md in the release archive).
// ---------------------------------------------------------------------------

var builder = Host.CreateApplicationBuilder(args);

// One line wires client + router + polling.
builder.Services.AddMaxBotKit(builder.Configuration);

var host = builder.Build();

// Fail fast with actionable instructions when the token is missing.
try
{
    host.Services.GetRequiredService<IOptions<MaxBotOptions>>().Value.Validate();
}
catch (MaxBotConfigurationException ex)
{
    Console.Error.WriteLine("MaxBotKit: конфигурация неверна, запускать нечего.");
    Console.Error.WriteLine(ex.Message);
    return 1;
}

var router = host.Services.GetRequiredService<UpdateRouter>();
var api = host.Services.GetRequiredService<IMaxBotApi>();

router.OnMessage(async (update, ct) =>
{
    var userId = update.Message.Recipient.UserId
        ?? update.Message.Recipient.ChatId
        ?? throw new InvalidOperationException("Message carries no recipient ids.");
    var text = update.Message.Text ?? string.Empty;

    if (text.StartsWith("/start", StringComparison.OrdinalIgnoreCase))
    {
        await api.SendTextToUserAsync(userId, "Привет! Я бот на MaxBotKit. /help — помощь, любое другое сообщение я повторю.", ct);
        return;
    }

    if (text.StartsWith("/help", StringComparison.OrdinalIgnoreCase))
    {
        var keyboard = Keyboard.Builder()
            .AddRow(Button.Callback("Пример кнопки", "hello"))
            .AddRow(Button.Link("Документация MAX Bot API", "https://dev.max.ru/docs-api"))
            .Build();
        await api.SendKeyboardToUserAsync(userId, "Команды: /start /help. Кнопка ниже — callback, вторая — ссылка.", keyboard, ct);
        return;
    }

    await api.ReplyAsync(update.Message, $"Вы написали: {text}", ct);
});

router.OnCallback(async (update, ct) =>
{
    // Acknowledge the press so the user sees the button as handled (toast).
    await api.AnswerWithNotificationAsync(update, "Кнопка нажата 👌", ct);
});

try
{
    // Ping the API once so a bad token is reported immediately.
    var me = await api.GetMeAsync();
    Console.WriteLine($"Logged in as @{me.Username} (id {me.UserId}). Waiting for messages… Ctrl+C to stop.");
    await host.RunAsync();
}
catch (MaxApiException ex)
{
    Console.Error.WriteLine($"Ошибка MAX API: {ex.Message}");
    return 1;
}

return 0;
