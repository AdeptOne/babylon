using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MaxBotKit.Examples.BookingBot;

/// <summary>One-line wiring of the booking vertical on top of <c>AddMaxBotKit</c>.</summary>
public static class BookingBotServiceCollectionExtensions
{
    /// <summary>
    /// Registers storage (SQLite), the dialog flow, the reminder service and the Hangfire timer.
    /// Call after <c>AddMaxBotKit</c>; then resolve <see cref="BookingFlow"/> and call
    /// <see cref="BookingFlow.RegisterOn"/> on the kit's <see cref="UpdateRouter"/>.
    /// </summary>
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
        services.AddSingleton(sp => new BookingFlow(
            sp.GetRequiredService<MaxBotKit.IMaxBotApi>(),
            sp.GetRequiredService<IBookingStore>(),
            sp.GetRequiredService<MaxBotKit.Dialogs.DialogStateMachine>(),
            sp.GetRequiredService<IOptions<BookingOptions>>().Value,
            sp.GetRequiredService<IOptions<CatalogOptions>>().Value,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BookingFlow>>()));
        services.AddSingleton(sp => new ReminderService(
            sp.GetRequiredService<MaxBotKit.IMaxBotApi>(),
            sp.GetRequiredService<IBookingStore>(),
            sp.GetRequiredService<IOptions<BookingOptions>>().Value,
            sp.GetRequiredService<IOptions<CatalogOptions>>().Value,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ReminderService>>()));
        services.AddHostedService<ReminderJobRegistrar>();

        return services;
    }
}
