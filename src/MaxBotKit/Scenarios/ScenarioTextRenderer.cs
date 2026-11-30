using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaxBotKit.Scenarios;

/// <summary>
/// Resolves <c>{{name}}</c> templates against the layered namespaces of §4:
/// <c>sys.*</c> (read-only) &gt; session variables &gt; scenario <c>vars</c>.
/// A missing variable renders as an empty string at runtime (§4: null → "" + warning, never a crash).
/// </summary>
public sealed class ScenarioTextRenderer
{
    private static readonly System.Text.RegularExpressions.Regex Interpolation =
        new(@"\{\{\s*([^{}]+?)\s*\}\}", System.Text.RegularExpressions.RegexOptions.Compiled);

    private ScenarioTextRenderer()
    {
    }

    /// <summary>Renders a template. Unknown variables become empty string and are reported via <paramref name="missing"/>.</summary>
    /// <param name="template">Text with optional <c>{{name}}</c> placeholders.</param>
    /// <param name="vars">Session variables (highest priority after <c>sys</c>).</param>
    /// <param name="scenarioVars">Scenario constant vars.</param>
    /// <param name="sys">System variables for the current user/scenario (<c>sys.user.id</c> etc.).</param>
    /// <param name="missing">Receives the names that resolved to nothing (for warning logs).</param>
    public static string Render(
        string? template,
        IReadOnlyDictionary<string, string?> vars,
        IReadOnlyDictionary<string, string?> scenarioVars,
        IReadOnlyDictionary<string, string?> sys,
        ICollection<string>? missing = null)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        return Interpolation.Replace(template, match =>
        {
            var name = match.Groups[1].Value;
            if (sys.TryGetValue(name, out var sysValue) && sysValue is not null)
            {
                return sysValue;
            }

            if (vars.TryGetValue(name, out var sessionValue) && sessionValue is not null)
            {
                return sessionValue;
            }

            if (scenarioVars.TryGetValue(name, out var constValue) && constValue is not null)
            {
                return constValue;
            }

            missing?.Add(name);
            return string.Empty;
        });
    }

    /// <summary>Projects a JSON scalar (string/number/bool/null) onto its text form (§4 value model).</summary>
    public static string JsonScalarToText(JsonNode? node) => node switch
    {
        null => string.Empty,
        _ when node.GetValueKind() == JsonValueKind.String => node.GetValue<string>(),
        _ when node.GetValueKind() == JsonValueKind.True => "true",
        _ when node.GetValueKind() == JsonValueKind.False => "false",
        _ when node.GetValueKind() == JsonValueKind.Number => node.GetValue<JsonElement>().GetRawText(),
        _ => node.ToJsonString(),
    };

    /// <summary>Builds the <c>sys.*</c> namespace for one user turn (§4).</summary>
    public static Dictionary<string, string?> BuildSysVars(string scenarioId, string userId, string? userName)
    {
        var now = DateTimeOffset.UtcNow;
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["sys.user.id"] = userId,
            ["sys.user.name"] = userName,
            ["sys.chat.id"] = userId, // MAX 1:1 dialogs key the conversation by the user id.
            ["sys.now.date"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["sys.scenario.id"] = scenarioId,
        };
    }
}
