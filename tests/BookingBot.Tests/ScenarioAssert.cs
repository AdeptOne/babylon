namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>Assertions with a full transcript dump on failure — failing dialog tests stay debuggable.</summary>
internal static class ScenarioAssert
{
    public static void SentContains(FakeMaxBotApi api, string fragment)
    {
        if (api.Sent.All(m => !(m.Text?.Contains(fragment, StringComparison.Ordinal) ?? false)
                && m.Buttons.All(b => !b.Label.Contains(fragment, StringComparison.Ordinal))))
        {
            throw new Xunit.Sdk.XunitException(
                $"No sent message contains \"{fragment}\". Transcript:\n{Dump(api)}");
        }
    }

    public static void NotifiedContains(FakeMaxBotApi api, string fragment)
    {
        if (!api.AnyAnswerNotificationContaining(fragment))
        {
            throw new Xunit.Sdk.XunitException(
                $"No callback notification contains \"{fragment}\". Notifications: " +
                $"[{string.Join(" | ", api.Answers.Select(a => a.Notification ?? "-"))}]\nTranscript:\n{Dump(api)}");
        }
    }

    private static string Dump(FakeMaxBotApi api) =>
        string.Join(
            "\n",
            api.Sent.Select((m, i) => $"[{i}] → {m.TargetUserId}: {Collapse(m.Text)} {(m.Buttons.Count > 0 ? $"[{string.Join(" | ", m.Buttons.Select(b => b.Label))}]" : string.Empty)}"));

    private static string Collapse(string? text) =>
        (text ?? string.Empty).ReplaceLineEndings(" ⏎ ");
}
