using Hangfire;
using MaxBotKit.Scenarios;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MaxBotKit.Examples.BookingBot.Scheduling;

/// <summary>
/// One scheduler tick for the scenario engine: delivers due reminders and fires due capture
/// timeouts. Hangfire invokes it every minute; the durable <c>IScenarioStore</c> journal is the
/// source of truth, so a lost tick or a restart only delays delivery (idempotent keys dedup).
/// </summary>
public class ScenarioScanJob
{
    private readonly ScenarioEngine _engine;

    public ScenarioScanJob(ScenarioEngine engine) => _engine = engine;

    /// <summary>Runs one <see cref="ScenarioEngine.ScanDueAsync"/> pass.</summary>
    public virtual Task RunAsync(CancellationToken cancellationToken = default) =>
        _engine.ScanDueAsync(cancellationToken);
}

/// <summary>
/// Registers the scenario scan as a Hangfire recurring job on startup (demo uses in-memory
/// Hangfire storage; the engine journal is what actually persists).
/// </summary>
public sealed class ScenarioScanJobRegistrar : IHostedService
{
    /// <summary>Recurring job identifier.</summary>
    public const string JobId = "scenario-scan";

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ScenarioScanJobRegistrar> _logger;

    public ScenarioScanJobRegistrar(IServiceScopeFactory scopes, ILogger<ScenarioScanJobRegistrar> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IRecurringJobManager>();
        manager.AddOrUpdate<ScenarioScanJob>(JobId, job => job.RunAsync(), Cron.Minutely());
        _logger.LogInformation("Hangfire: scenario scan — recurring job «{Job}», every 60 seconds.", JobId);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
