namespace MaxBotKit.Scenarios;

/// <summary>A parsed <c>sb1:</c> engine callback payload (§6.1).</summary>
/// <param name="ScenarioId">Scenario the button was rendered for.</param>
/// <param name="SnapshotHash8">First 8 hex of the snapshot SHA-256 at render time.</param>
/// <param name="NodeId">Menu node that carried the button.</param>
/// <param name="K">Button index in <c>r&lt;row&gt;c&lt;col&gt;</c> form.</param>
public sealed record ScenarioPayload(string ScenarioId, string SnapshotHash8, string NodeId, string K)
{
    /// <summary>The row of <see cref="K"/>, or <c>null</c> when malformed.</summary>
    public int? Row => int.TryParse(K.AsSpan(1, RowDigitLength()), out var r) ? r : null;

    /// <summary>The column of <see cref="K"/>, or <c>null</c> when malformed.</summary>
    public int? Column => int.TryParse(K.AsSpan(1 + RowDigitLength() + 1), out var c) ? c : null;

    private int RowDigitLength()
    {
        var c = K.IndexOf('c', 1);
        return c < 0 ? 0 : c - 1;
    }
}

/// <summary>
/// Generation and parsing of the engine's callback payload protocol (§6):
/// <c>sb1:&lt;scenarioId&gt;:&lt;snapshotHash8&gt;:&lt;nodeId&gt;:&lt;k&gt;</c>. Payloads are never
/// taken from scenario files — the engine always regenerates them so navigation stays verifiable.
/// </summary>
public static class ScenarioPayloadCodec
{
    /// <summary>Reserved verb prefix that routes callbacks into the scenario engine.</summary>
    public const string Prefix = "sb1:";

    /// <summary>Builds the payload for one button of a menu node.</summary>
    public static string Build(string scenarioId, string snapshotHash8, string nodeId, int row, int column) =>
        $"{Prefix}{scenarioId}:{snapshotHash8}:{nodeId}:r{row}c{column}";

    /// <summary>
    /// Parses a callback payload. Returns <c>null</c> for anything that is not an engine payload
    /// (other bots' buttons, hand-crafted junk) so the router can pass it to other handlers.
    /// </summary>
    public static ScenarioPayload? Parse(string? payload)
    {
        if (payload is null || !payload.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = payload[Prefix.Length..].Split(':');
        if (parts.Length != 4)
        {
            return null;
        }

        var (scenarioId, hash8, nodeId, k) = (parts[0], parts[1], parts[2], parts[3]);
        if (scenarioId.Length == 0 || nodeId.Length == 0
            || hash8.Length != 8 || !IsHex(hash8)
            || k.Length < 4 || k[0] != 'r' || k.IndexOf('c', 1) < 0
            || System.Text.Encoding.UTF8.GetByteCount(payload) > ScenarioLimits.MaxPayloadBytes)
        {
            return null;
        }

        return new ScenarioPayload(scenarioId, hash8, nodeId, k);
    }

    private static bool IsHex(string value) =>
        value.All(Uri.IsHexDigit);
}
