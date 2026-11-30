using MaxBotKit.Scenarios;
using Xunit;

namespace MaxBotKit.Tests;

/// <summary>Hot-reload contract (§9, acceptance D3/D4/D12) and reminder durability (D8).</summary>
public class ScenarioHotReloadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maxbotkit-hotreload-" + Guid.NewGuid().ToString("N"));

    private const string V1 = """
        { "schemaVersion": 1, "id": "hr", "entry": "start",
          "nodes": [ { "id": "start", "type": "start", "next": "a" }, { "id": "a", "type": "end", "text": "V1" } ] }
        """;

    private const string V2 = """
        { "schemaVersion": 1, "id": "hr", "entry": "start",
          "nodes": [ { "id": "start", "type": "start", "next": "a" }, { "id": "a", "type": "end", "text": "V2" } ] }
        """;

    [Fact]
    public async Task Loads_all_json_files_on_start()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "hr.json"), V1);
        using var source = new FileScenarioSource(new[] { _dir });

        await source.StartAsync();

        Assert.NotNull(source.TryGet("hr"));
        Assert.Equal("V1", SnapshotText(source, "hr"));
    }

    [Fact]
    public async Task Poll_picks_up_an_edited_file_within_a_few_seconds_D4()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "hr.json");
        File.WriteAllText(file, V1);
        using var source = new FileScenarioSource(new[] { _dir }, TimeSpan.FromMilliseconds(100));
        await source.StartAsync();
        var before = source.TryGet("hr")!.SnapshotHash;

        // Editor writes file → tmp → rename (§9.2).
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, V2);
        File.Move(tmp, file, overwrite: true);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (source.TryGet("hr") is { } now && now.SnapshotHash != before)
            {
                Assert.Equal("V2", SnapshotText(source, "hr"));
                return;
            }

            Thread.Sleep(50);
        }

        Assert.Fail("new snapshot was not published within 5 s");
    }

    [Fact]
    public async Task Broken_json_keeps_last_good_snapshot_and_reports_E002_D3()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "hr.json");
        File.WriteAllText(file, V1);
        using var source = new FileScenarioSource(new[] { _dir });
        await source.StartAsync();

        File.WriteAllText(file, "{ not json ");
        source.Refresh();

        Assert.NotNull(source.TryGet("hr")); // last good still active
        var status = Assert.Single(source.GetStatus());
        Assert.True(status.UsingLastGood);
        Assert.True(status.IsLoaded);
        Assert.Contains(status.Errors, d => d.Code == "E002");
    }

    [Fact]
    public async Task Newer_schema_version_keeps_previous_version_D12()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "hr.json");
        File.WriteAllText(file, V1);
        using var source = new FileScenarioSource(new[] { _dir });
        await source.StartAsync();

        File.WriteAllText(file, V2.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99"));
        source.Refresh();

        Assert.Equal("V1", SnapshotText(source, "hr"));
        Assert.Contains(Assert.Single(source.GetStatus()).Errors, d => d.Code == "E001");
    }

    [Fact]
    public async Task Duplicate_scenario_id_across_files_reports_E003()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "a.json"), ScenarioFixtures.TwoScenariosSameIdA);
        File.WriteAllText(Path.Combine(_dir, "b.json"), ScenarioFixtures.TwoScenariosSameIdB);
        using var source = new FileScenarioSource(new[] { _dir });

        await source.StartAsync();

        Assert.Contains(source.GetStatus().SelectMany(s => s.Errors), d => d.Code == "E003");
    }

    [Fact]
    public async Task Removing_the_file_unloads_the_scenario_for_new_sessions_D9_4()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "hr.json");
        File.WriteAllText(file, V1);
        using var source = new FileScenarioSource(new[] { _dir });
        await source.StartAsync();

        File.Delete(file);
        source.Refresh();

        Assert.Null(source.TryGet("hr"));
        var status = Assert.Single(source.GetStatus());
        Assert.False(status.IsLoaded);
        Assert.True(status.Removed);
    }

    [Fact]
    public async Task Reload_invalidates_old_buttons_and_keeps_the_session_alive_D4()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "flow.json");
        const string FlowV1 = """
            { "schemaVersion": 1, "id": "flow", "entry": "start",
              "nodes": [ { "id": "start", "type": "start", "next": "m" },
                         { "id": "m", "type": "menu", "text": "?", "rows": [ [ { "text": "X", "goto": "bye" } ] ] },
                         { "id": "bye", "type": "end", "text": "old" } ] }
            """;
        const string FlowV2 = """
            { "schemaVersion": 1, "id": "flow", "entry": "start",
              "nodes": [ { "id": "start", "type": "start", "next": "m" },
                         { "id": "m", "type": "menu", "text": "?", "rows": [ [ { "text": "X", "goto": "bye" } ] ] },
                         { "id": "bye", "type": "end", "text": "NEW" } ] }
            """;
        File.WriteAllText(file, FlowV1);
        using var source = new FileScenarioSource(new[] { _dir });
        await source.StartAsync();
        var api = new FakeScenarioApi();
        using var engine = new ScenarioEngine(source, api, new ScenarioEngineOptions
        {
            DataDirectory = Path.Combine(_dir, "data"),
            TimeProvider = new MutableTimeProvider(),
        });

        await engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        var payload = api.PayloadOf(0, 0);

        File.WriteAllText(file + ".tmp", FlowV2);
        File.Move(file + ".tmp", file, overwrite: true);
        source.Refresh();

        await engine.ProcessCallbackAsync(ScenarioHarness.CallbackUpdate(payload));

        Assert.Contains("устарела", api.Answers.Single().Notification);
    }

    private static string? SnapshotText(IScenarioSource source, string id)
    {
        var scenario = source.TryGet(id)!;
        var endNode = scenario.Nodes.Values.First(n => n.Type == ScenarioNodeType.End);
        return endNode.Str("text");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // best effort.
        }
    }
}

/// <summary>D8: reminders survive an engine restart (idempotency key) and deliver exactly once.</summary>
public class ScenarioReminderTests
{
    private const string ReminderScenario = """
        { "schemaVersion": 1, "id": "rem", "entry": "start",
          "nodes": [
            { "id": "start", "type": "start", "next": "r" },
            { "id": "r", "type": "reminder", "delay": "PT10M", "text": "напомнили", "next": "bye" },
            { "id": "bye", "type": "end", "text": "ок" } ] }
        """;

    [Fact]
    public async Task D8_reminder_delivered_once_surviving_restart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "maxbotkit-rem-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var clock = new MutableTimeProvider();
        var source = new InMemoryScenarioSource();
        source.Set(ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(ReminderScenario)).Scenario!);

        // First process run: schedule the reminder.
        var engine1 = new ScenarioEngine(source, new FakeScenarioApi(), new ScenarioEngineOptions
        {
            TimeProvider = clock,
            DataDirectory = dir,
        });
        await engine1.ProcessBotStartedAsync(ScenarioHarness.BotStarted());

        // "Restart": a brand-new engine over the same journal and clock.
        var api2 = new FakeScenarioApi();
        var engine2 = new ScenarioEngine(source, api2, new ScenarioEngineOptions
        {
            TimeProvider = clock,
            DataDirectory = dir,
        });
        clock.Advance(TimeSpan.FromMinutes(11));
        await engine2.ScanDueAsync();
        await engine2.ScanDueAsync(); // second scan must not duplicate (sent flag)

        Assert.Single(api2.Sent, m => m.Text == "напомнили");
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Reminder_not_due_yet_is_not_delivered()
    {
        var dir = Path.Combine(Path.GetTempPath(), "maxbotkit-rem2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var clock = new MutableTimeProvider();
        var source = new InMemoryScenarioSource();
        source.Set(ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(ReminderScenario)).Scenario!);
        var api = new FakeScenarioApi();
        var engine = new ScenarioEngine(source, api, new ScenarioEngineOptions { TimeProvider = clock, DataDirectory = dir });

        await engine.ProcessBotStartedAsync(ScenarioHarness.BotStarted());
        api.Clear();
        clock.Advance(TimeSpan.FromMinutes(5));
        await engine.ScanDueAsync();

        Assert.Empty(api.Sent);
        Directory.Delete(dir, recursive: true);
    }
}
