using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MaxBotKit.Examples.BookingBot.Scheduling;

/// <summary>
/// Registers the per-minute reminder scan as a Hangfire recurring job on startup.
/// The in-memory Hangfire storage (demo default) loses jobs on restart — which is fine,
/// because the job is re-registered here and the database stays the source of truth.
/// For multi-instance production, point Hangfire at a persistent storage (see README).
/// </summary>
public sealed class ReminderJobRegistrar : IHostedService
{
    /// <summary>Recurring job identifier.</summary>
    public const string JobId = "booking-reminder-scan";

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ReminderJobRegistrar> _logger;

    public ReminderJobRegistrar(IServiceScopeFactory scopes, ILogger<ReminderJobRegistrar> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IRecurringJobManager>();
        manager.AddOrUpdate<ReminderService>(JobId, service => service.ScanAndSendDueAsync(), Cron.Minutely());
        _logger.LogInformation("Hangfire: напоминания — recurring job «{Job}», каждые 60 секунд.", JobId);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
