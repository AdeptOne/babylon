using Hangfire;
using Hangfire.MemoryStorage;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// End-to-end scheduler test, mirroring Program.cs wiring: memory storage + real Hangfire
/// server (hosted) + the registrar's recurring job. Triggering the job must actually
/// execute <see cref="ReminderService.ScanAndSendDueAsync"/> — Hangfire.NetCore resolves
/// ReminderService from MS DI out of the box.
/// </summary>
public class HangfireSchedulerTests
{
    [Fact]
    public async Task Recurring_job_from_registrar_executes_the_reminder_scan()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        var store = new RecordingStore();
        services.AddSingleton<IBookingStore>(store);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new ReminderService(
            new FakeMaxBotApi(),
            store,
            new BookingOptions { TimeZoneId = "UTC" },
            new CatalogOptions(),
            TimeProvider.System,
            NullLogger<ReminderService>.Instance));

        services.AddHangfire(cfg => cfg.UseMemoryStorage());
        services.AddHangfireServer(options =>
        {
            options.WorkerCount = 1;
            options.Queues = new[] { "default" };
        });
        services.AddHostedService<ReminderJobRegistrar>();

        await using var provider = services.BuildServiceProvider();

        var hostedServices = provider.GetServices<IHostedService>().ToList();
        foreach (var hosted in hostedServices)
        {
            await hosted.StartAsync(CancellationToken.None);
        }

        try
        {
            var manager = provider.GetRequiredService<IRecurringJobManagerV2>();
            var enqueuedJobId = manager.TriggerJob(ReminderJobRegistrar.JobId);
            Assert.False(string.IsNullOrEmpty(enqueuedJobId));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            while (store.ScanCount == 0)
            {
                timeout.Token.ThrowIfCancellationRequested();
                await Task.Delay(100, CancellationToken.None);
            }

            Assert.True(store.ScanCount >= 1);
        }
        finally
        {
            foreach (var hosted in hostedServices)
            {
                await hosted.StopAsync(CancellationToken.None);
            }
        }
    }

    /// <summary>Store stub that only records that the scan ran (empty DB ⇒ zero work).</summary>
    private sealed class RecordingStore : IBookingStore
    {
        public int ScanCount;

        public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<Appointment?> FindAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Appointment?>(null);

        public Task<IReadOnlyList<Appointment>> ListActiveForCustomerAsync(long customerUserId, long nowUnix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Appointment>>(Array.Empty<Appointment>());

        public Task<IReadOnlyList<(long StartUnix, long EndUnix)>> GetBusyRangesAsync(string masterId, long fromUnix, long toUnix, string? excludeId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<(long, long)>>(Array.Empty<(long, long)>());

        public Task AddAsync(Appointment appointment, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SaveAsync(Appointment appointment, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<Appointment>> GetDueRemindersAsync(long nowUnix, long leadSeconds, int take = 50, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref ScanCount);
            return Task.FromResult<IReadOnlyList<Appointment>>(Array.Empty<Appointment>());
        }

        public Task<IReadOnlyList<Appointment>> GetStaleConfirmedAsync(long nowUnix, int take = 50, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Appointment>>(Array.Empty<Appointment>());
    }
}
