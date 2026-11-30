using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaxBotKit.Scenarios;

/// <summary>One rendered keyboard button stored inside the session so a later callback can be
/// resolved to its goto/save even when the buttons came from a dynamic source.</summary>
public sealed class SessionButton
{
    /// <summary>Rendered label (kept for layout fidelity; payloads never carry text).</summary>
    [JsonPropertyName("text")]
    public string Text { get; set; } = "…";

    /// <summary>Node to run when pressed; <c>null</c> routes to the node's <c>onSelect</c>.</summary>
    [JsonPropertyName("goto")]
    public string? Goto { get; set; }

    /// <summary>Variables written (atomically, before the transition) when this button is pressed.</summary>
    [JsonPropertyName("saves")]
    public Dictionary<string, string?>? Saves { get; set; }
}

/// <summary>
/// Durable per-user scenario session (§5.1): pinned snapshot, current node, waiting state,
/// variables and budgets. Serialized as JSON into the kit's <see cref="Dialogs.DialogRecord"/>
/// data slot so the existing storage abstraction does the persistence.
/// </summary>
public sealed class ScenarioSession
{
    /// <summary>Scenario this session belongs to.</summary>
    [JsonPropertyName("scn")]
    public required string ScenarioId { get; set; }

    /// <summary>MAX user id (string form) the session belongs to.</summary>
    [JsonPropertyName("userId")]
    public string? UserId { get; set; }

    /// <summary>Latest known display name of the user (feeds <c>sys.user.name</c>).</summary>
    [JsonPropertyName("userName")]
    public string? UserName { get; set; }

    /// <summary>SHA-256 of the pinned snapshot (full hash; payloads carry the first 8).</summary>
    [JsonPropertyName("hash")]
    public required string SnapshotHash { get; set; }

    /// <summary>Current node id, or a pseudo-state while awaiting contact/capture timers.</summary>
    [JsonPropertyName("node")]
    public required string NodeId { get; set; }

    /// <summary>Node whose input the session is waiting for (<c>question</c>/<c>capture</c>); <c>null</c> = not waiting.</summary>
    [JsonPropertyName("waiting")]
    public string? WaitingOn { get; set; }

    /// <summary>Layout of the keyboard last sent from a waiting menu: rows of buttons (index = payload <c>k</c>).</summary>
    [JsonPropertyName("layout")]
    public List<List<SessionButton>> KeyboardLayout { get; set; } = new();

    /// <summary>Session variables written by saveTo/save/record/capture.</summary>
    [JsonPropertyName("vars")]
    public Dictionary<string, string?> Vars { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Nodes executed so far (budget: <c>limits.maxSteps</c>).</summary>
    [JsonPropertyName("steps")]
    public int Steps { get; set; }

    /// <summary>Consecutive invalid answers for the current question node.</summary>
    [JsonPropertyName("retries")]
    public int Retries { get; set; }

    /// <summary>Consecutive plain-text answers while awaiting a contact card.</summary>
    [JsonPropertyName("skipRetries")]
    public int SkipRetries { get; set; }

    /// <summary>Unix seconds of session creation.</summary>
    [JsonPropertyName("started")]
    public long StartedUnix { get; set; }

    /// <summary>Unix seconds of the last event routed into this session.</summary>
    [JsonPropertyName("lastActive")]
    public long LastActiveUnix { get; set; }

    /// <summary>When the waiting capture times out (unix seconds), if it has a timeout.</summary>
    [JsonPropertyName("captureDue")]
    public long? CaptureDueUnix { get; set; }

    /// <summary>Snapshot pin marker: <see cref="SnapshotHash"/> first 8 chars (payload check).</summary>
    [JsonIgnore]
    public string SnapshotHash8 => SnapshotHash.Length >= 8 ? SnapshotHash[..8] : SnapshotHash;

    /// <summary>Serializes the session for the dialog-state data slot.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json.Options);

    /// <summary>Deserializes a session written by <see cref="ToJson"/>.</summary>
    public static ScenarioSession? FromJson(string? json) =>
        string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<ScenarioSession>(json, Json.Options);

    private static class Json
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
    }
}
