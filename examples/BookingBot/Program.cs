using Hangfire;
using Hangfire.MemoryStorage;
using MaxBotKit;
using MaxBotKit.Examples.BookingBot;
using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Scenarios;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// ---------------------------------------------------------------------------
// MaxBotKit vertical example: «Бот записи клиентов + напоминания» — the no-code showcase.
//
// The whole conversation (texts, buttons, transitions, reminders, even the admin-card copy)
// lives in examples/BookingBot/scenario.json and is executed by MaxBotKit's ScenarioEngine.
// C# only wires the pipeline and the business side:
//   * scenario hot-reload source (FileScenarioSource) + engine + dispatcher  → the dialog
//   * BookingDataProvider  → free dates/slots (SQLite + schedule)
//   * BookingRecordSink    → SQLite appointment + admin approval card (record target «booking»)
//   * AdminFlow            → «adm:» approval buttons outside the customer scenario
//   * Hangfire every minute→ ScenarioEngine.ScanDueAsync: due reminders / capture timeouts
//
// Editing scenario.json changes the live bot within seconds — no rebuild, no restart (§9).
// Demo mode (default): with no Booking:AdminUserIds the admin card goes to the customer.
// NOTE: the Russian copy in this file is operator-facing CLI output (startup diagnostics and
// the token how-to), not bot dialog text — user-visible strings live only in scenario.json.
// ---------------------------------------------------------------------------

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddMaxBotKit(builder.Configuration);
builder.Services.AddBookingBot(builder.Configuration);

// Hangfire: in-memory storage for the demo; the timer only ticks, the engine journal is the truth.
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

// 2) Validate the vertical configuration and the scenario file before any side effect.
BookingOptions booking;
CatalogOptions catalog;
ScenarioLoadOutcome scenario;
try
{
    booking = host.Services.GetRequiredService<IOptions<BookingOptions>>().Value;
    booking.Validate();
    catalog = host.Services.GetRequiredService<IOptions<CatalogOptions>>().Value;
    catalog.Validate();

    var scenarioPath = BookingBotServiceCollectionExtensions.ResolveScenarioPath(host.Services);
    scenario = ScenarioLoader.Load(await File.ReadAllBytesAsync(scenarioPath));
    if (!scenario.Success)
    {
        Console.Error.WriteLine($"⚠️  scenario.json failed to load ({Path.GetFileName(scenarioPath)}):");
        foreach (var diagnostic in scenario.Errors)
        {
            Console.Error.WriteLine($"    {diagnostic}");
        }

        return 1;
    }
}
catch (Exception ex) when (ex is BookingConfigurationException or InvalidOperationException)
{
    Console.Error.WriteLine($"⚠️  Booking configuration is invalid: {ex.Message}");
    return 1;
}

var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("BookingBot");

if (booking.DemoMode && booking.AdminUserIds.Count == 0)
{
    logger.LogWarning("Demo mode: Booking:AdminUserIds is empty — admin cards go to the customer and admin buttons work for everyone.");
}

// 3) Create the SQLite schema (demo; use EF Core migrations for production).
try
{
    await host.Services.GetRequiredService<IBookingStore>().EnsureCreatedAsync();
}
catch (Exception ex)
{
    Console.Error.WriteLine($"⚠️  Could not create the database \"{booking.DatabasePath}\": {ex.Message}");
    return 1;
}

// 4) Start the scenario source (watcher + poller over the scenario file) and wire the dispatcher.
var scenarioSource = host.Services.GetRequiredService<FileScenarioSource>();
await scenarioSource.StartAsync();
host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() => scenarioSource.Dispose());

host.Services.GetRequiredService<BotDispatcher>().RegisterOn(host.Services.GetRequiredService<UpdateRouter>());

try
{
    // 5) Ping the API once so an obviously bad token or a broken trust store is reported immediately.
    var me = await host.Services.GetRequiredService<IMaxBotApi>().GetMeAsync();
    Console.WriteLine($"💈 {booking.BusinessName}: bot @{me.Username} is online.");
    Console.WriteLine($"   Dialog: scenario \"{scenario.Scenario!.Id}\" ({scenario.Scenario.Nodes.Count} nodes) — all copy from scenario.json, hot-reload active.");
    Console.WriteLine($"   Services: {string.Join(", ", catalog.Services.Select(s => s.Title))}.");
    Console.WriteLine("   Reminders and capture timeouts — driven by the scenario, scanned every minute (Hangfire).");
    Console.WriteLine("   Waiting for messages in MAX… Ctrl+C to stop.");
    await host.RunAsync();
}
catch (MaxApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
{
    Console.Error.WriteLine("MAX rejected the bot token (HTTP 401). Check MaxBot:BotToken / MAX_BOT_TOKEN.");
    return 1;
}
catch (MaxApiException ex)
{
    Console.Error.WriteLine($"MAX API unavailable: {ex.Message}");
    if (ex.InnerException is System.Net.Http.HttpRequestException { } http &&
        http.InnerException is System.Security.Authentication.AuthenticationException)
    {
        Console.Error.WriteLine(
            "Hint: platform-api2.max.ru is signed by the Russian trusted root (Минцифры). " +
            "Add it to the trust store (/usr/local/share/ca-certificates + update-ca-certificates) " +
            "or point SSL_CERT_FILE at a bundle.");
    }

    return 1;
}

return 0;

// Operator-facing CLI help (not bot dialog text).
static void WriteHowToSetToken(string details)
{
    Console.Error.WriteLine("""
        ─────────────────────────────────────────────────────────────
        BookingBot: no bot token configured — nothing to run.

        How to get a token:
          1. Open the «MAX для бизнеса» platform (https://business.max.ru/self).
          2. Чат-боты → your bot → ⋮ → Настройки → copy the token.

        How to pass it (any one):
          a) environment variable:  export MAX_BOT_TOKEN="<token>"
          b) environment variable:  MaxBot__BotToken=<token>
          c) appsettings.json:      { "MaxBot": { "BotToken": "<token>" } }

        Details:
        """);
    Console.Error.WriteLine(details);
    Console.Error.WriteLine("─────────────────────────────────────────────────────────────");
}
