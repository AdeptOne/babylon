using Hangfire;
using Hangfire.MemoryStorage;
using MaxBotKit;
using MaxBotKit.Examples.BookingBot;
using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// ---------------------------------------------------------------------------
// MaxBotKit vertical example: «Бот записи клиентов + напоминания».
//
// Demonstrates a sellable product built purely on the MaxBotKit kit:
//   * service → master → date → slot → confirmation dialog (inline keyboards)
//   * bookings persisted in SQLite via EF Core (Postgres switch documented in README)
//   * administrator confirmation cards (admin approval over MAX itself)
//   * automatic reminders N hours ahead (Hangfire recurring scan over the DB)
//   * one-tap cancel / reschedule from «Мои записи»
//
// Demo mode (default): with no Booking:AdminUserIds configured the admin cards are
// sent to the customer, so one person can walk the whole flow.
// ---------------------------------------------------------------------------

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddMaxBotKit(builder.Configuration);
builder.Services.AddBookingBot(builder.Configuration);

// Hangfire: in-memory storage for the demo; the timer only ticks, the DB is the truth.
builder.Services.AddHangfire(cfg => cfg.UseMemoryStorage());
builder.Services.AddHangfireServer();

var host = builder.Build();

// 1) Fail fast with actionable instructions when the bot token is missing.
try
{
    host.Services.GetRequiredService<IOptions<MaxBotOptions>>().Value.Validate();
}
catch (MaxBotConfigurationException ex)
{
    WriteHowToSetToken(ex.Message);
    return 1;
}

// 2) Validate the vertical configuration before any side effect.
BookingOptions booking;
CatalogOptions catalog;
try
{
    booking = host.Services.GetRequiredService<IOptions<BookingOptions>>().Value;
    booking.Validate();
    catalog = host.Services.GetRequiredService<IOptions<CatalogOptions>>().Value;
    catalog.Validate();
}
catch (Exception ex) when (ex is BookingConfigurationException or InvalidOperationException)
{
    Console.Error.WriteLine($"⚠️  Конфигурация записи некорректна: {ex.Message}");
    return 1;
}

var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("BookingBot");

if (booking.DemoMode && booking.AdminUserIds.Count == 0)
{
    logger.LogWarning("Демо-режим: Booking:AdminUserIds пуст — карточки подтверждения приходят клиенту, кнопки администратора доступны всем.");
}

// 3) Create the SQLite schema (demo; use EF Core migrations for production).
try
{
    await host.Services.GetRequiredService<IBookingStore>().EnsureCreatedAsync();
}
catch (Exception ex)
{
    Console.Error.WriteLine($"⚠️  Не удалось создать базу «{booking.DatabasePath}»: {ex.Message}");
    return 1;
}

// 4) Attach the dialog flow to the kit router (polling starts with the host).
host.Services.GetRequiredService<BookingFlow>().RegisterOn(host.Services.GetRequiredService<UpdateRouter>());

try
{
    // 5) Ping the API once so an obviously bad token or a broken trust store is reported immediately.
    var me = await host.Services.GetRequiredService<IMaxBotApi>().GetMeAsync();
    Console.WriteLine($"💈 {booking.BusinessName}: бот @{me.Username} в сети.");
    Console.WriteLine($"   Услуги: {string.Join(", ", catalog.Services.Select(s => s.Title))}.");
    Console.WriteLine($"   Напоминания: за {booking.ReminderHoursBefore} ч (Hangfire, проверка каждую минуту).");
    Console.WriteLine("   Ожидаю сообщения в MAX… Ctrl+C для остановки.");
    await host.RunAsync();
}
catch (MaxApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
{
    Console.Error.WriteLine("MAX отклонил токен бота (HTTP 401). Проверьте MaxBot:BotToken / MAX_BOT_TOKEN.");
    return 1;
}
catch (MaxApiException ex)
{
    Console.Error.WriteLine($"MAX API недоступен: {ex.Message}");
    if (ex.InnerException is System.Net.Http.HttpRequestException { } http &&
        http.InnerException is System.Security.Authentication.AuthenticationException)
    {
        Console.Error.WriteLine(
            "Подсказка: platform-api2.max.ru подписан Российским доверенным корнем (Минцифры). " +
            "Добавьте его в хранилище доверенных (/usr/local/share/ca-certificates + update-ca-certificates) " +
            "или укажите бандл через SSL_CERT_FILE.");
    }

    return 1;
}

return 0;

static void WriteHowToSetToken(string details)
{
    Console.Error.WriteLine("""
        ─────────────────────────────────────────────────────────────
        BookingBot: не задан токен бота — запускать нечего.

        Как получить токен:
          1. Откройте платформу «MAX для бизнеса» (https://business.max.ru/self).
          2. Чат-боты → ваш бот → ⋮ → Настройки → скопируйте токен.

        Как передать токен (любой вариант):
          a) переменная окружения:  export MAX_BOT_TOKEN="<токен>"
          b) env-переменная:        MaxBot__BotToken=<токен>
          c) appsettings.json:      { "MaxBot": { "BotToken": "<токен>" } }

        Подробности:
        """);
    Console.Error.WriteLine(details);
    Console.Error.WriteLine("─────────────────────────────────────────────────────────────");
}
