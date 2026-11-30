using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaxBotKit.Scenarios;

/// <summary>The nine DSL v1 node types (§7). Unknown types in a file produce <c>E101</c>.</summary>
public enum ScenarioNodeType
{
    /// <summary>Conversation entry point (§7.1). Exactly one per scenario.</summary>
    Start,

    /// <summary>Fire-and-forget text node (§7.2).</summary>
    Message,

    /// <summary>Text plus one question and wait for free text (§7.4).</summary>
    Question,

    /// <summary>Text plus a static or dynamic button keyboard, then wait (§7.5).</summary>
    Menu,

    /// <summary>Branch by variables or the waiting question's text (§7.3).</summary>
    Condition,

    /// <summary>Ask for a contact card and store its fields (§7.6).</summary>
    Capture,

    /// <summary>Persist a lead/booking/ticket via a record sink (§7.7).</summary>
    Record,

    /// <summary>Schedule a delayed text (and optional resume) message (§7.8).</summary>
    Reminder,

    /// <summary>Close the session with optional farewell text (§7.9).</summary>
    End,
}

/// <summary>A parsed node: identity, type, permissive field bag and its position in the file.</summary>
public sealed class ScenarioNode
{
    /// <summary>Node id, unique inside the scenario.</summary>
    public required string Id { get; init; }

    /// <summary>Node type.</summary>
    public required ScenarioNodeType Type { get; init; }

    /// <summary>Zero-based index inside the <c>nodes</c> array (used in <c>fieldPath</c> diagnostics).</summary>
    public required int Index { get; init; }

    /// <summary>The raw JSON object of the node (permissive bag; the validator reads the typed fields).</summary>
    public required JsonObject Raw { get; init; }

    /// <summary>Reads a string property of the raw node, or <c>null</c>.</summary>
    public string? Str(string field) => Raw[field]?.GetValueKind() == JsonValueKind.String ? Raw[field]!.GetValue<string>() : null;

    /// <summary>Reads a boolean property of the raw node, or <c>null</c>.</summary>
    public bool? Bool(string field)
    {
        var kind = Raw[field]?.GetValueKind();
        return kind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => (bool?)null,
        };
    }
}

/// <summary>Per-scenario runtime limits parsed from the optional <c>limits</c> section (§2.2).</summary>
/// <param name="MaxSteps">Node budget per session.</param>
/// <param name="MaxHopsPerUpdate">Node executions allowed within one update.</param>
/// <param name="SessionTtlMinutes">Session idle TTL in minutes.</param>
public sealed record ScenarioRuntimeLimits(int MaxSteps, int MaxHopsPerUpdate, int SessionTtlMinutes)
{
    /// <summary>Defaults per §2.2.</summary>
    public static ScenarioRuntimeLimits Default { get; } = new(
        ScenarioLimits.DefaultMaxSteps, ScenarioLimits.DefaultMaxHopsPerUpdate, ScenarioLimits.DefaultSessionTtlMinutes);
}

/// <summary>
/// An immutable, fully validated scenario snapshot produced by the load pipeline (§8.1).
/// Instances are never mutated; hot reload swaps whole snapshots atomically.
/// </summary>
public sealed class CompiledScenario
{
    /// <summary>Schema version declared by the file.</summary>
    public required int SchemaVersion { get; init; }

    /// <summary>Scenario id — part of the payload protocol and session keys.</summary>
    public required string Id { get; init; }

    /// <summary>Optional human-readable name.</summary>
    public string? Name { get; init; }

    /// <summary>Optional description.</summary>
    public string? Description { get; init; }

    /// <summary>Optional reserved locale field (multi-language is v2).</summary>
    public string? Locale { get; init; }

    /// <summary>Optional editor revision marker (opaque to the engine).</summary>
    public string? Revision { get; init; }

    /// <summary>Static default variables (§4).</summary>
    public required IReadOnlyDictionary<string, JsonNode> Vars { get; init; }

    /// <summary>Nodes by id.</summary>
    public required IReadOnlyDictionary<string, ScenarioNode> Nodes { get; init; }

    /// <summary>The single <c>start</c> node id.</summary>
    public required string EntryNodeId { get; init; }

    /// <summary>Runtime limits for this scenario.</summary>
    public required ScenarioRuntimeLimits Limits { get; init; }

    /// <summary>
    /// First 8 hex chars of the SHA-256 over the canonical (property-order-normalized) JSON —
    /// the <c>snapshotHash8</c> embedded into every button payload (§5.1).
    /// </summary>
    public required string SnapshotHash8 { get; init; }

    /// <summary>Full SHA-256 hex of the canonical JSON (hot-reload change detection).</summary>
    public required string SnapshotHash { get; init; }

    /// <summary>Looks a node up; the validator guarantees references resolve, so this is the hot path.</summary>
    public ScenarioNode GetNode(string id) => Nodes[id];
}
