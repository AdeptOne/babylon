using System.Text.RegularExpressions;
using MaxBotKit.Scenarios;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// The showcase criterion, mechanically enforced: not a single user-visible line or button of
/// the dialog may live in the C# sources of examples/BookingBot — all of it must come from
/// scenario.json. Documented exclusions (grep heuristic):
///   * Program.cs — operator-facing CLI output (startup diagnostics, token how-to), never sent to users;
///   * comments (anything after "//" on a line) — code documentation, not copy;
///   * business DATA defaults (Booking:BusinessName, catalog titles/names) — these are values the
///     scenario/cards interpolate ({{businessName}}, {title}, {master}), i.e. data, not dialog lines.
/// </summary>
public class ScenarioPurityTests
{
    private static readonly Regex StringLiteral = new("\"(?:[^\"\\\\]|\\\\.)*\"", RegexOptions.Compiled);

    private static readonly Regex Cyrillic = new("[А-Яа-яЁё]", RegexOptions.Compiled);

    [Fact]
    public void No_user_visible_line_lives_in_the_csharp_sources()
    {
        var root = FindBookingBotDirectory();

        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("obj/", StringComparison.Ordinal)
                || relative.Contains("bin/", StringComparison.Ordinal)
                || relative == "Program.cs") // operator CLI copy — see class remarks
            {
                continue;
            }

            var lineNumber = 0;
            foreach (var rawLine in File.ReadLines(file))
            {
                lineNumber++;
                var comment = rawLine.IndexOf("//", StringComparison.Ordinal);
                var code = comment >= 0 ? rawLine[..comment] : rawLine;
                if (StringLiteral.Matches(code).Any(l => Cyrillic.IsMatch(l.Value)))
                {
                    offenders.Add($"{relative}:{lineNumber}: {rawLine.Trim()}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_shipping_scenario_file_is_valid_and_fully_reachable()
    {
        var path = Path.Combine(FindBookingBotDirectory(), "scenario.json");
        Assert.True(File.Exists(path));

        var outcome = ScenarioLoader.Load(File.ReadAllBytes(path));
        Assert.True(
            outcome.Success,
            string.Join("; ", outcome.Errors.Select(e => e.ToString())));

        Assert.Equal("booking-demo", outcome.Scenario!.Id);

        // E121 demoted to W121 by the engine (t14): a showcase scenario must not leave a node unused.
        Assert.DoesNotContain(outcome.Diagnostics, d => d.Code == "W121");
    }

    [Fact]
    public void Every_string_the_host_reads_exists_in_the_scenario_file()
    {
        // If scenario.json ever drops one of these keys, the showcase must fail loudly in CI,
        // not at the first live user — this test is that loud failure.
        var path = Path.Combine(FindBookingBotDirectory(), "scenario.json");
        var strings = new MaxBotKit.Examples.BookingBot.Bot.ScenarioStrings(path);

        var requiredKeys = new[]
        {
            "businessName",
            "text.staleButton", "text.startHint", "text.reloading", "text.tooLong",
            "text.oops", "text.slotTaken", "text.duplicate",
            "text.adminApproveButton", "text.adminDeclineButton", "text.serviceLine",
            "text.adminCard", "text.adminCardDemo", "text.onlyAdmin", "text.notFound", "text.handled",
            "text.approvedCard", "text.confirmedCustomer", "text.declinedCard", "text.declinedCustomer",
        };

        foreach (var key in requiredKeys)
        {
            Assert.False(string.IsNullOrWhiteSpace(strings.Get(key)), $"scenario.json vars[\"{key}\"] must be a non-empty string");
        }

        var rendered = strings.Format("text.onlyAdmin", new Dictionary<string, string?>());
        Assert.Equal(strings.Get("text.onlyAdmin"), rendered);
    }

    private static string FindBookingBotDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "examples", "BookingBot");
            if (File.Exists(Path.Combine(candidate, "BookingBot.csproj")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("examples/BookingBot not found above the test assembly.");
    }
}
