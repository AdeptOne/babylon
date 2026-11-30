using Hangfire;
using Hangfire.MemoryStorage;
using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Scheduling;
using MaxBotKit.Scenarios;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// End-to-end scheduler test, mirroring Program.cs wiring: memory storage + real Hangfire
/// server (hosted) + the registrar's recurring job. Triggering the job must actually execute
/// <see cref="ScenarioScanJob.RunAsync"/> — Hangfire.NetCore resolves the job from MS DI out of
/// the box, exactly like production resolves the real scan job that calls ScanDueAsync.
/// </summary>
public class HangfireSchedulerTests
{
    [Fact]
    public async Task Recurring_job_from_registrar_executes_the_scenario_scan()
    {
        var scenarioDir = Path.Combine(Path.GetTempPath(), "bookingbot-hangfire-" + Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(scenarioDir, "data");
        Directory.CreateDirectory(scenarioDir);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "scenario.json"), Path.Combine(scenarioDir, "scenario.json"));

        var source = new FileScenarioSource(new[] { scenarioDir });
        await source.StartAsync();

        try
        {
            var engine = new ScenarioEngine(source, new FakeMaxBotApi(), new ScenarioEngineOptions { DataDirectory = dataDir });

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(engine);
            services.AddSingleton<ScenarioScanJob, CountingScanJob>();

            services.AddHangfire(cfg => cfg.UseMemoryStorage());
            services.AddHangfireServer(options =>
            {
                options.WorkerCount = 1;
                options.Queues = new[] { "default" };
            });
            services.AddHostedService<ScenarioScanJobRegistrar>();

            await using var provider = services.BuildServiceProvider();

            var hostedServices = provider.GetServices<IHostedService>().ToList();
            foreach (var hosted in hostedServices)
            {
                await hosted.StartAsync(CancellationToken.None);
            }

            try
            {
                var manager = provider.GetRequiredService<IRecurringJobManagerV2>();
                var enqueuedJobId = manager.TriggerJob(ScenarioScanJobRegistrar.JobId);
                Assert.False(string.IsNullOrEmpty(enqueuedJobId));

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                while (CountingScanJob.Count == 0)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    await Task.Delay(100, CancellationToken.None);
                }

                Assert.True(CountingScanJob.Count >= 1);
            }
            finally
            {
                foreach (var hosted in hostedServices)
                {
                    await hosted.StopAsync(CancellationToken.None);
                }
            }
        }
        finally
        {
            source.Dispose();
            try
            {
                Directory.Delete(scenarioDir, recursive: true);
            }
            catch (IOException)
            {
                // Best effort clean-up of the temp fixture.
            }
        }
    }

    /// <summary>Scan-job stand-in registered over the production job type: records that the tick ran.</summary>
    private sealed class CountingScanJob : ScenarioScanJob
    {
        public static int Count;

        public CountingScanJob(ScenarioEngine engine)
            : base(engine)
        {
        }

        public override Task RunAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Count);
            return Task.CompletedTask;
        }
    }
}
