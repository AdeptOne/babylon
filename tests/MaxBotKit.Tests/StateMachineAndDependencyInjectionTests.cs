using MaxBotKit.Dialogs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaxBotKit.Tests;

public class DialogStateMachineTests
{
    [Fact]
    public async Task New_conversation_starts_in_initial_state()
    {
        var machine = new DialogStateMachine(initialState: "greeting");

        Assert.Equal("greeting", await machine.GetStateAsync("user-1"));
    }

    [Fact]
    public async Task Strict_mode_rejects_undeclared_transitions_and_keeps_state()
    {
        var machine = new DialogStateMachine()
            .Allow("idle", "awaiting_choice");

        Assert.False(await machine.TryTransitionAsync("u", "unknown_state"));
        Assert.Equal("idle", await machine.GetStateAsync("u"));

        Assert.True(await machine.TryTransitionAsync("u", "awaiting_choice"));
        Assert.Equal("awaiting_choice", await machine.GetStateAsync("u"));

        // Idempotent transitions are always allowed.
        Assert.True(await machine.TryTransitionAsync("u", "awaiting_choice"));
    }

    [Fact]
    public async Task Exit_and_enter_hooks_fire_in_order()
    {
        var log = new List<string>();
        var machine = new DialogStateMachine()
            .Allow("idle", "active")
            .OnExit("idle", async (_, _) => { log.Add("exit-idle"); await Task.CompletedTask; })
            .OnEnter("active", (_, _) => { log.Add("enter-active"); return Task.CompletedTask; });

        await machine.TryTransitionAsync("u", "active");

        Assert.Equal(new[] { "exit-idle", "enter-active" }, log);
    }

    [Fact]
    public async Task Mutate_is_atomic_under_concurrent_load()
    {
        var machine = new DialogStateMachine();
        const int parallelism = 32;

        await Task.WhenAll(Enumerable.Range(0, parallelism).Select(_ => Task.Run(() =>
            machine.MutateAsync("counter", record =>
            {
                var current = record.Data.TryGetValue("clicks", out var v) ? (int)v! : 0;
                record.Data["clicks"] = current + 1;
            }))));

        var record = await machine.GetOrCreateAsync("counter");
        Assert.Equal(parallelism, record.Data["clicks"]);
    }

    [Fact]
    public async Task Reset_clears_the_conversation()
    {
        var machine = new DialogStateMachine();
        await machine.MutateAsync("u", r => r.Data["x"] = 1);

        await machine.ResetAsync("u");

        var fresh = await machine.GetOrCreateAsync("u");
        Assert.Equal("idle", fresh.State);
        Assert.Empty(fresh.Data);
    }
}

public class OptionsAndDependencyInjectionTests
{
    [Fact]
    public void MaxBot_section_is_bound_from_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBot:BotToken"] = "cfg-token",
            ["MaxBot:BaseUrl"] = "https://example.test",
            ["MaxBot:LongPolling:TimeoutSeconds"] = "45",
            ["MaxBot:Throttle:MinSendInterval"] = "00:00:01",
        }).Build();

        var services = new ServiceCollection().AddMaxBotKit(configuration, useLongPolling: false);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<MaxBotOptions>>().Value;

        Assert.Equal("cfg-token", options.BotToken);
        Assert.Equal("https://example.test", options.BaseUrl);
        Assert.Equal(45, options.LongPolling.TimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(1), options.Throttle.MinSendInterval);
    }

    [Fact]
    public void MAX_BOT_TOKEN_environment_variable_wins_over_section()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBot:BotToken"] = "cfg-token",
            ["MAX_BOT_TOKEN"] = "env-token",
        }).Build();

        var services = new ServiceCollection().AddMaxBotKit(configuration, useLongPolling: false);
        using var provider = services.BuildServiceProvider();

        Assert.Equal("env-token", provider.GetRequiredService<IOptions<MaxBotOptions>>().Value.BotToken);
    }

    [Fact]
    public void Missing_token_fails_options_validation_on_first_resolve()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var services = new ServiceCollection().AddMaxBotKit(configuration, useLongPolling: false);
        using var provider = services.BuildServiceProvider();

        // The kit surfaces its own friendly configuration exception (not a generic OptionsValidationException).
        var resolve = () => provider.GetRequiredService<IOptions<MaxBotOptions>>().Value;
        Assert.Throws<MaxBotConfigurationException>(resolve);
    }

    [Fact]
    public void AddMaxBotKit_registers_client_router_poller_and_state_machine()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBot:BotToken"] = "token",
        }).Build();

        var services = new ServiceCollection()
            .AddLogging()
            .AddMaxBotKit(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.IsType<MaxBotClient>(provider.GetRequiredService<IMaxBotApi>());
        Assert.NotNull(provider.GetRequiredService<UpdateRouter>());
        Assert.NotNull(provider.GetRequiredService<MaxBotPoller>());
        Assert.NotNull(provider.GetRequiredService<DialogStateMachine>());
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(MaxBotPollingHostedService));
    }

    [Fact]
    public void Configure_delegate_can_supply_options_without_configuration_source()
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddMaxBotKit(o =>
            {
                o.BotToken = "direct";
                o.BaseUrl = "https://example.test";
            }, useLongPolling: false);
        using var provider = services.BuildServiceProvider();

        Assert.Equal("direct", provider.GetRequiredService<IOptions<MaxBotOptions>>().Value.BotToken);
        Assert.IsType<MaxBotClient>(provider.GetRequiredService<IMaxBotApi>());
    }
}
