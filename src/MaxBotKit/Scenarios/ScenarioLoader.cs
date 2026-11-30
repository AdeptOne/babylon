using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaxBotKit.Scenarios;

/// <summary>
/// The load pipeline of §8.1: read → JSON → schema → semantics → compiled immutable snapshot.
/// A scenario is loadable only when it is fully valid; every finding is reported through the
/// "node → cause" diagnostics, never an exception (callers log and keep the last good snapshot).
/// </summary>
public static class ScenarioLoader
{
    /// <summary>Parses, validates and compiles one scenario file.</summary>
    /// <param name="utf8Bytes">Raw UTF-8 file bytes.</param>
    /// <param name="knownRecordTargets">Record targets known to the engine (for <c>E141</c>); defaults to the built-ins.</param>
    /// <param name="strictReachability"><c>true</c> makes unreachable nodes an error (<c>E121</c>) instead of <c>W121</c>.</param>
    public static ScenarioLoadOutcome Load(
        ReadOnlySpan<byte> utf8Bytes,
        IReadOnlySet<string>? knownRecordTargets = null,
        bool strictReachability = false)
    {
        var (raw, failure) = ScenarioParser.ParseInternal(utf8Bytes);
        if (failure is not null)
        {
            return failure;
        }

        var targets = knownRecordTargets ?? BuiltInRecordTargets;
        var diagnostics = ScenarioValidator.Validate(raw!, targets, strictReachability);
        if (diagnostics.Any(d => d.Severity == ScenarioDiagnosticSeverity.Error))
        {
            return new ScenarioLoadOutcome { Diagnostics = diagnostics };
        }

        return new ScenarioLoadOutcome { Scenario = Compile(raw!), Diagnostics = diagnostics };
    }

    /// <summary>Record targets the engine knows without plugins (§7.7: lead, booking, ticket).</summary>
    public static IReadOnlySet<string> BuiltInRecordTargets { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "lead", "booking", "ticket" };

    private static CompiledScenario Compile(ScenarioRawParse raw)
    {
        var vars = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var (key, value) in raw.Vars ?? new JsonObject())
        {
            vars[key] = value!.DeepClone();
        }

        var nodes = new Dictionary<string, ScenarioNode>(StringComparer.Ordinal);
        foreach (var node in raw.Nodes)
        {
            nodes[node.Id] = node;
        }

        var entry = raw.Entry
            ?? raw.Nodes.First(n => n.Type == ScenarioNodeType.Start).Id;

        var limits = ScenarioRuntimeLimits.Default;
        if (raw.Limits is not null)
        {
            limits = new ScenarioRuntimeLimits(
                GetLimit(raw.Limits, "maxSteps", limits.MaxSteps),
                GetLimit(raw.Limits, "maxHopsPerUpdate", limits.MaxHopsPerUpdate),
                GetLimit(raw.Limits, "sessionTtlMinutes", limits.SessionTtlMinutes));
        }

        return new CompiledScenario
        {
            SchemaVersion = raw.SchemaVersion,
            Id = raw.Id!,
            Name = raw.Name,
            Description = raw.Description,
            Locale = raw.Locale,
            Revision = raw.Revision,
            Vars = vars,
            Nodes = nodes,
            EntryNodeId = entry,
            Limits = limits,
            SnapshotHash = raw.SnapshotHash,
            SnapshotHash8 = raw.SnapshotHash.Length >= 8 ? raw.SnapshotHash[..8] : raw.SnapshotHash,
        };
    }

    private static int GetLimit(JsonObject limits, string key, int fallback) =>
        limits[key]?.GetValueKind() == JsonValueKind.Number ? (int)limits[key]!.GetValue<double>() : fallback;
}
