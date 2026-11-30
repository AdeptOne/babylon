using MaxBotKit;
using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Scheduling;
using MaxBotKit.Scenarios;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MaxBotKit.Examples.BookingBot;

/// <summary>
/// Composition root of the "no-code bot" showcase: the dialog lives entirely in
/// <c>scenario.json</c>; C# only wires the pipeline — the scenario engine plus the booking
/// vertical's business side (SQLite store, schedule data provider, record sink, admin cards,
/// Hangfire-driven scan for reminders). No user-visible string is defined in code.
/// </summary>
public static class BookingBotServiceCollectionExtensions
{
    /// <summary>Adds the booking vertical (options, store, scenario engine, dispatcher, scan job).</summary>
    public static IServiceCollection AddBookingBot(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<BookingOptions>(configuration.GetSection(BookingOptions.SectionName));
        services.Configure<CatalogOptions>(configuration.GetSection(CatalogOptions.SectionName));

        services.AddSingleton(TimeProvider.System);

        services.AddDbContextFactory<BookingDbContext>((provider, options) =>
        {
            var booking = provider.GetRequiredService<IOptions<BookingOptions>>().Value;
            options.UseSqlite(booking.ConnectionString ?? $"Data Source={booking.DatabasePath}");
        });

        services.AddSingleton<IBookingStore, EfBookingStore>();

        // The scenario file: single source of every user-visible string.
        services.AddSingleton(sp => new ScenarioStrings(ResolveScenarioPath(sp)));

        services.AddSingleton(sp => new BookingDataProvider(
            sp.GetRequiredService<IBookingStore>(),
            sp.GetRequiredService<IOptions<CatalogOptions>>().Value,
            sp.GetRequiredService<IOptions<BookingOptions>>().Value,
            sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton<IRecordSink>(sp => new BookingRecordSink(
            sp.GetRequiredService<IMaxBotApi>(),
            sp.GetRequiredService<IBookingStore>(),
            sp.GetRequiredService<IOptions<CatalogOptions>>().Value,
            sp.GetRequiredService<IOptions<BookingOptions>>().Value,
            sp.GetRequiredService<ScenarioStrings>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<BookingRecordSink>>()));

        services.AddSingleton(sp => new AdminFlow(
            sp.GetRequiredService<IMaxBotApi>(),
            sp.GetRequiredService<IBookingStore>(),
            sp.GetRequiredService<IOptions<BookingOptions>>().Value,
            sp.GetRequiredService<IOptions<CatalogOptions>>().Value,
            sp.GetRequiredService<ScenarioStrings>(),
            sp.GetRequiredService<ILogger<AdminFlow>>()));

        // File-backed hot-reload source over the scenario file's directory (§9 of the DSL spec).
        services.AddSingleton(sp => new FileScenarioSource(
            [Path.GetDirectoryName(ResolveScenarioPath(sp)) ?? "."]));

        services.AddSingleton(sp =>
        {
            var strings = sp.GetRequiredService<ScenarioStrings>();
            var booking = sp.GetRequiredService<IOptions<BookingOptions>>().Value;
            return new ScenarioEngine(
                sp.GetRequiredService<FileScenarioSource>(),
                sp.GetRequiredService<IMaxBotApi>(),
                new ScenarioEngineOptions
                {
                    TimeProvider = sp.GetRequiredService<TimeProvider>(),
                    Logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("ScenarioEngine"),
                    DataDirectory = booking.ScenarioDataPath,
                    MenuProviders = [new BookingMenuProvider(sp.GetRequiredService<BookingDataProvider>())],
                    RecordSinks = sp.GetRequiredService<IEnumerable<IRecordSink>>().ToList(),
                    // Even the engine's own notices speak scenario.json.
                    StaleButtonToast = strings.Get("text.staleButton"),
                    StartHintText = strings.Get("text.startHint"),
                    ReloadingText = strings.Get("text.reloading"),
                    TooLongText = strings.Get("text.tooLong"),
                });
        });

        services.AddSingleton(sp => new BotDispatcher(
            sp.GetRequiredService<ScenarioEngine>(),
            sp.GetRequiredService<AdminFlow>(),
            sp.GetRequiredService<IMaxBotApi>(),
            sp.GetRequiredService<ScenarioStrings>(),
            sp.GetRequiredService<ILogger<BotDispatcher>>()));

        services.AddSingleton<ScenarioScanJob>();
        services.AddHostedService<ScenarioScanJobRegistrar>();

        return services;
    }

    /// <summary>Resolves the scenario file path: absolute, relative to the working dir, or next to the binary.</summary>
    public static string ResolveScenarioPath(IServiceProvider provider)
    {
        var configured = provider.GetRequiredService<IOptions<BookingOptions>>().Value.ScenarioPath;
        if (File.Exists(configured))
        {
            return Path.GetFullPath(configured);
        }

        var nextToBinary = Path.Combine(AppContext.BaseDirectory, configured);
        if (File.Exists(nextToBinary))
        {
            return nextToBinary;
        }

        throw new BookingConfigurationException($"Booking:ScenarioPath '{configured}' was not found (working directory or output directory).");
    }
}
