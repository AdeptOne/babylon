using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// Hot-reload at the bot level (docs/scenario-dsl.md §9): editing scenario.json changes the live
/// dialog within a refresh tick — no rebuild, no restart — while a broken file keeps the last
/// good snapshot and stale buttons degrade to a polite toast.
/// </summary>
public class HotReloadTests
{
    [Fact]
    public async Task Edited_greeting_is_served_without_restart()
    {
        await using var app = await TestApp.CreateAsync();

        app.EditScenario(text => text.Replace("онлайн-запись", "ОНЛАЙН-V2"));

        await app.StartBotAsync();
        ScenarioAssert.SentContains(app.Api, "ОНЛАЙН-V2");
    }

    [Fact]
    public async Task Buttons_from_the_previous_snapshot_only_toast_and_the_new_flow_works()
    {
        await using var app = await TestApp.CreateAsync();

        await app.SendTextAsync(TestApp.CustomerId, "/start");
        await app.PressLabelAsync("🗓 Записаться");
        await app.PressLabelAsync("✂️ Стрижка —");
        var oldMasterPayload = app.Api.CurrentKeyboard.First(b => b.Label == "👤 Анна").Payload;

        // Any content change rotates the snapshot hash — old buttons are history.
        app.EditScenario(text => text.Replace("Барбершоп «Топор»", "Барбершоп «V2»"));

        await app.PressAsync(oldMasterPayload);
        ScenarioAssert.NotifiedContains(app.Api, "устарела");

        // The reloaded dialog is fully operational and speaks the new copy.
        await app.SendTextAsync(TestApp.CustomerId, "/start");
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Label == "🗓 Записаться");
        ScenarioAssert.SentContains(app.Api, "Барбершоп «V2»");
    }

    [Fact]
    public async Task Broken_file_keeps_the_last_good_snapshot_alive()
    {
        await using var app = await TestApp.CreateAsync();
        var good = File.ReadAllText(app.ScenarioFilePath);

        app.EditScenario(_ => "{ this is not valid json ][");

        var statuses = app.Source.GetStatus();
        Assert.Contains(statuses, s => s.UsingLastGood && s.Errors.Count > 0);

        // The dialog keeps running on the last good snapshot until the file is fixed.
        await app.StartBotAsync();
        Assert.Contains(app.Api.ButtonsOfLastSent, b => b.Label == "🗓 Записаться");

        // Fix the file → the new snapshot loads again.
        app.EditScenario(_ => good.Replace("онлайн-запись", "ОНЛАЙН-V3"));
        Assert.DoesNotContain(app.Source.GetStatus(), s => s.UsingLastGood);
        await app.StartBotAsync();
        ScenarioAssert.SentContains(app.Api, "ОНЛАЙН-V3");
    }
}
