using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaxBotKit.Scenarios;

/// <summary>Raw parse result kept internal to the load pipeline: JSON structure before semantic validation.</summary>
internal sealed record ScenarioRawParse
{
    public int SchemaVersion { get; set; } = 1;
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Locale { get; set; }
    public string? Entry { get; set; }
    public string? Revision { get; set; }
    public JsonObject? Vars { get; set; }
    public JsonObject? Limits { get; set; }
    public List<ScenarioNode> Nodes { get; } = new();
    public string SnapshotHash { get; set; } = string.Empty;
    public List<ScenarioDiagnostic> Diagnostics { get; } = new();
}

/// <summary>
/// Parses scenario file bytes into the raw structure; <see cref="ScenarioValidator"/> then checks
/// semantics and <see cref="ScenarioLoader"/> compiles the immutable snapshot. All findings use the
/// "node → cause" diagnostic shape of <c>docs/scenario-dsl.md</c> §8.2. Malformed input never throws:
/// it comes back as an <c>E</c>-code (§8.1 all-or-nothing loading).
/// </summary>
public static class ScenarioParser
{
    private static readonly string[] KnownTopLevelFields =
        ["$schema", "schemaVersion", "id", "name", "description", "locale", "entry", "limits", "vars", "nodes", "revision"];

    internal static readonly Dictionary<string, ScenarioNodeType> NodeTypes = new(StringComparer.Ordinal)
    {
        ["start"] = ScenarioNodeType.Start,
        ["message"] = ScenarioNodeType.Message,
        ["question"] = ScenarioNodeType.Question,
        ["menu"] = ScenarioNodeType.Menu,
        ["condition"] = ScenarioNodeType.Condition,
        ["capture"] = ScenarioNodeType.Capture,
        ["record"] = ScenarioNodeType.Record,
        ["reminder"] = ScenarioNodeType.Reminder,
        ["end"] = ScenarioNodeType.End,
    };

    /// <summary>Parses UTF-8 scenario file bytes and reports file-level findings (the full pipeline lives in <see cref="ScenarioLoader"/>).</summary>
    public static ScenarioLoadOutcome Parse(ReadOnlySpan<byte> utf8Bytes)
    {
        var (raw, outcome) = ParseInternal(utf8Bytes);
        if (outcome is not null)
        {
            return outcome;
        }

        // Structure parsed fine — surface the raw-stage diagnostics at least.
        return new ScenarioLoadOutcome { Diagnostics = raw!.Diagnostics };
    }

    internal static (ScenarioRawParse? Raw, ScenarioLoadOutcome? Outcome) ParseInternal(ReadOnlySpan<byte> utf8Bytes)
    {
        if (utf8Bytes.Length > ScenarioLimits.MaxFileBytes)
        {
            return (null, Fail(null, Diag("E002", null, null, null,
                $"scenario file is {utf8Bytes.Length} bytes, the hard cap is {ScenarioLimits.MaxFileBytes}",
                "split the scenario into several files or shorten texts")));
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(utf8Bytes.ToArray());
        }
        catch (JsonException ex)
        {
            return (null, Fail(null, Diag("E002", null, null, null, $"invalid JSON: {ex.Message}",
                "validate the file with any JSON linter")));
        }

        if (root is not JsonObject obj)
        {
            return (null, Fail(null, Diag("E002", null, null, null, "the scenario root must be a JSON object", null)));
        }

        var raw = new ScenarioRawParse();
        Collect(raw, obj);
        raw.SnapshotHash = ComputeCanonicalSha256(obj);

        return raw.Diagnostics.Any(d => d.Severity == ScenarioDiagnosticSeverity.Error)
            ? (null, new ScenarioLoadOutcome { Diagnostics = raw.Diagnostics })
            : (raw, null);
    }

    private static void Collect(ScenarioRawParse raw, JsonObject obj)
    {
        foreach (var property in obj)
        {
            if (!KnownTopLevelFields.Contains(property.Key, StringComparer.Ordinal))
            {
                raw.Diagnostics.Add(Diag("E010", raw.Id, null, null, $"unknown top-level field \"{property.Key}\"",
                    $"known fields: {string.Join(", ", KnownTopLevelFields)}"));
            }
        }

        if (obj["schemaVersion"]?.GetValueKind() == JsonValueKind.Number)
        {
            raw.SchemaVersion = obj["schemaVersion"]!.GetValue<int>();
        }

        if (raw.SchemaVersion > ScenarioLimits.CurrentSchemaVersion)
        {
            raw.Diagnostics.Add(Diag("E001", raw.Id, null, "schemaVersion",
                $"schemaVersion {raw.SchemaVersion} is newer than the engine supports ({ScenarioLimits.CurrentSchemaVersion})",
                "update MaxBotKit or downgrade the file via the editor"));
        }

        raw.Id = Scalar(obj, "id");
        raw.Name = Scalar(obj, "name");
        raw.Description = Scalar(obj, "description");
        raw.Locale = Scalar(obj, "locale");
        raw.Entry = Scalar(obj, "entry");
        raw.Revision = Scalar(obj, "revision");

        if (string.IsNullOrWhiteSpace(raw.Id))
        {
            raw.Diagnostics.Add(Diag("E020", null, null, "id", "the scenario is missing a non-empty \"id\"", null));
        }
        else if (raw.Id!.Length > ScenarioLimits.MaxScenarioIdLength || !IsSafeIdentifier(raw.Id))
        {
            raw.Diagnostics.Add(Diag("E020", raw.Id, null, "id",
                "scenario id must be 1..64 chars of [a-z0-9._-]", "use a lowercase slug like \"booking-demo\""));
        }

        if (obj["vars"] is JsonNode varsNode)
        {
            if (varsNode is JsonObject varsObj)
            {
                raw.Vars = varsObj;
                foreach (var (key, value) in varsObj)
                {
                    if (value is JsonObject or JsonArray)
                    {
                        raw.Diagnostics.Add(Diag("E313", raw.Id, null, $"vars.{key}",
                            $"variable \"{key}\" must be a scalar (string/number/bool/null)", null));
                    }
                }
            }
            else
            {
                raw.Diagnostics.Add(Diag("E313", raw.Id, null, "vars", "\"vars\" must be a JSON object", null));
            }
        }

        switch (obj["limits"])
        {
            case JsonObject limitsObj:
                raw.Limits = limitsObj;
                break;
            case not null:
                raw.Diagnostics.Add(Diag("E010", raw.Id, null, "limits", "\"limits\" must be a JSON object", null));
                break;
        }

        if (obj["nodes"] is not JsonArray nodesArray)
        {
            raw.Diagnostics.Add(Diag("E002", raw.Id, null, "nodes", "the \"nodes\" array is missing or is not an array", null));
            return;
        }

        if (nodesArray.Count > ScenarioLimits.MaxNodes)
        {
            raw.Diagnostics.Add(Diag("E004", raw.Id, null, "nodes",
                $"{nodesArray.Count} nodes exceed the hard cap of {ScenarioLimits.MaxNodes}", "split the scenario"));
        }

        for (var i = 0; i < nodesArray.Count; i++)
        {
            if (nodesArray[i] is not JsonObject nodeObj)
            {
                raw.Diagnostics.Add(Diag("E002", raw.Id, null, $"nodes[{i}]", "every node must be a JSON object", null));
                continue;
            }

            var id = Scalar(nodeObj, "id");
            var typeText = Scalar(nodeObj, "type");

            ScenarioNodeType? type = null;
            if (typeText is not null && NodeTypes.TryGetValue(typeText, out var parsed))
            {
                type = parsed;
            }
            else
            {
                raw.Diagnostics.Add(Diag("E101", raw.Id, id, $"nodes[{i}].type",
                    $"unknown node type \"{typeText ?? "<missing>"}\"",
                    $"v1 types: {string.Join(", ", NodeTypes.Keys)}"));
            }

            if (string.IsNullOrWhiteSpace(id))
            {
                raw.Diagnostics.Add(Diag("E002", raw.Id, null, $"nodes[{i}].id", "node id is missing", null));
                continue;
            }

            if (id!.Length > ScenarioLimits.MaxNodeIdLength || !IsSafeIdentifier(id))
            {
                raw.Diagnostics.Add(Diag("E020", raw.Id, id, $"nodes[{i}].id",
                    "node id must be 1..64 chars of [a-z0-9._-]", "use a lowercase slug"));
            }

            if (type is null)
            {
                continue;
            }

            raw.Nodes.Add(new ScenarioNode { Id = id, Type = type.Value, Index = i, Raw = nodeObj });
        }
    }

    private static string? Scalar(JsonObject obj, string key) =>
        obj[key]?.GetValueKind() == JsonValueKind.String ? obj[key]!.GetValue<string>() : null;

    /// <summary>
    /// Scenario/node id shape per spec §3.2: <c>^[a-z][a-z0-9_-]{0,63}$</c> (no <c>:</c> — payload separator).
    /// </summary>
    internal static bool IsSafeIdentifier(string value) =>
        value.Length is > 0 and <= 64
        && value[0] is >= 'a' and <= 'z'
        && value.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '_' or '-');

    /// <summary>
    /// Variable name shape. The spec §3.2 says lowercase, but the spec's own examples (§4, §7.3, §11)
    /// use camelCase (serviceId, customerName, recordId) — the executable example wins; documented
    /// deviation: camelCase accepted, one optional dotted suffix allowed (recordId.remindAtUnix).
    /// </summary>
    internal static bool IsSafeVarName(string value)
    {
        // "sys." is a reserved namespace (§3.2) — never writable.
        if (value.StartsWith("sys.", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = value.Split('.');
        if (parts.Length is 0 or > 2 || parts.Any(p => p.Length is 0 or > 64))
        {
            return false;
        }

        return parts.All(p => p[0] is >= 'a' and <= 'z' or >= 'A' and <= 'Z'
            && p.Skip(1).All(c => (c is >= 'a' and <= 'z') || (c is >= 'A' and <= 'Z') || (c >= '0' && c <= '9') || c is '_'));
    }

    /// <summary>
    /// SHA-256 over the canonical JSON: object properties recursively sorted by ordinal name,
    /// arrays in order, compact UTF-8 output (§5.1 — the snapshotHash source).
    /// </summary>
    internal static string ComputeCanonicalSha256(JsonObject root)
    {
        var buffer = new StringBuilder(4096);
        WriteCanonical(root, buffer);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(buffer.ToString()))).ToLowerInvariant();
    }

    private static void WriteCanonical(JsonNode? node, StringBuilder sink)
    {
        switch (node)
        {
            case null:
                sink.Append("null");
                break;
            case JsonObject obj:
                sink.Append('{');
                var first = true;
                foreach (var property in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        sink.Append(',');
                    }

                    first = false;
                    sink.Append(JsonSerializer.Serialize(property.Key));
                    sink.Append(':');
                    // The top-level nodes[] order is not significant (§3.1: navigation only by links),
                    // so the snapshot hash must not change when the array is merely reordered.
                    if (property.Key == "nodes" && property.Value is JsonArray nodes)
                    {
                        WriteCanonicalSorted(nodes, sink);
                    }
                    else
                    {
                        WriteCanonical(property.Value, sink);
                    }
                }

                sink.Append('}');
                break;
            case JsonArray arr:
                sink.Append('[');
                for (var i = 0; i < arr.Count; i++)
                {
                    if (i > 0)
                    {
                        sink.Append(',');
                    }

                    WriteCanonical(arr[i], sink);
                }

                sink.Append(']');
                break;
            default:
                sink.Append(node.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
                break;
        }
    }

    private static void WriteCanonicalSorted(JsonArray array, StringBuilder sink)
    {
        var parts = new List<string>(array.Count);
        foreach (var element in array)
        {
            var local = new StringBuilder();
            WriteCanonical(element, local);
            parts.Add(local.ToString());
        }

        parts.Sort(StringComparer.Ordinal);
        sink.Append('[');
        sink.Append(string.Join(',', parts));
        sink.Append(']');
    }

    private static ScenarioDiagnostic Diag(
        string code, string? scenario, string? nodeId, string? fieldPath, string message, string? hint) =>
        new(code, ScenarioDiagnosticSeverity.Error, scenario, nodeId, fieldPath, message, hint);

    private static ScenarioLoadOutcome Fail(string? scenario, ScenarioDiagnostic diagnostic) =>
        new() { Diagnostics = new[] { diagnostic with { Scenario = scenario ?? diagnostic.Scenario } } };
}
