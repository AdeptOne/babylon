namespace MaxBotKit.Scenarios;

/// <summary>Severity of a <see cref="ScenarioDiagnostic"/>.</summary>
public enum ScenarioDiagnosticSeverity
{
    /// <summary>Blocks the scenario from loading (an <c>E</c>-code).</summary>
    Error,

    /// <summary>Does not block loading (a <c>W</c>-code).</summary>
    Warning,
}

/// <summary>
/// A single validation finding in the "node → cause" shape of <c>docs/scenario-dsl.md</c> §8.2:
/// every finding names the offending node (except file-level ones) and the exact field path,
/// so an editor can highlight precisely that spot.
/// </summary>
/// <param name="Code">The E/W code from the spec tables (§2.3, §8.3, §13).</param>
/// <param name="Severity"><see cref="ScenarioDiagnosticSeverity.Error"/> blocks loading.</param>
/// <param name="Scenario">The scenario id, when known (file-level findings may still have it).</param>
/// <param name="NodeId">The offending node id, or <c>null</c> for file-level findings.</param>
/// <param name="FieldPath">Dotted/indexed path to the field inside the node (e.g. <c>nodes[7].rows[0][1].goto</c>).</param>
/// <param name="Message">Human-readable cause.</param>
/// <param name="Hint">Actionable remediation suggestion, or <c>null</c>.</param>
public sealed record ScenarioDiagnostic(
    string Code,
    ScenarioDiagnosticSeverity Severity,
    string? Scenario,
    string? NodeId,
    string? FieldPath,
    string Message,
    string? Hint = null)
{
    /// <summary>Formats the finding as a single log line: <c>E111 node "x" nodes[1].next: cause (hint)</c>.</summary>
    public override string ToString()
    {
        var scope = NodeId is not null ? $"node \"{NodeId}\"" : "file";
        var path = FieldPath is not null ? $" {FieldPath}:" : ":";
        var hintPart = Hint is not null ? $" ({Hint})" : string.Empty;
        return $"{Code} [{Severity}] {scope}{path} {Message}{hintPart}";
    }
}

/// <summary>
/// Outcome of loading one scenario file: either the compiled scenario or the diagnostics that
/// rejected it. A scenario loads only when it is fully valid (§8.1: all-or-nothing).
/// </summary>
public sealed record ScenarioLoadOutcome
{
    /// <summary>The compiled scenario when there are no error diagnostics; otherwise <c>null</c>.</summary>
    public CompiledScenario? Scenario { get; init; }

    /// <summary>All findings (errors and warnings) produced by parsing and validation.</summary>
    public IReadOnlyList<ScenarioDiagnostic> Diagnostics { get; init; } = Array.Empty<ScenarioDiagnostic>();

    /// <summary><c>true</c> when the scenario is loadable (no error diagnostics).</summary>
    public bool Success => Scenario is not null && Diagnostics.All(d => d.Severity == ScenarioDiagnosticSeverity.Warning);

    /// <summary>Only the error diagnostics.</summary>
    public IEnumerable<ScenarioDiagnostic> Errors => Diagnostics.Where(d => d.Severity == ScenarioDiagnosticSeverity.Error);

    /// <summary>Only the warning diagnostics.</summary>
    public IEnumerable<ScenarioDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == ScenarioDiagnosticSeverity.Warning);

    /// <summary>Comma-joined log-friendly summary of all diagnostics.</summary>
    public string DiagnosticsText => string.Join("; ", Diagnostics.Select(d => d.ToString()));
}
