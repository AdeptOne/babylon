namespace MaxBotKit.Scenarios;

/// <summary>
/// Per-scenario load status (§8.4) exposed by <see cref="IScenarioSource.GetStatus"/> — the editor
/// and monitoring read the same contract the engine logs.
/// </summary>
/// <param name="Id">Scenario id (file-level failures without an id use the file name).</param>
/// <param name="Revision">Editor revision marker from the file, if any.</param>
/// <param name="SchemaVersion">Schema version the file declared.</param>
/// <param name="Sha256">SHA-256 of the last successfully loaded snapshot (null if never loaded).</param>
/// <param name="LoadedAtUtc">When the active snapshot was published (null if never).</param>
/// <param name="Errors">Diagnostics of the last load attempt (empty = clean).</param>
/// <param name="LastAttemptAtUtc">When the last load attempt ran.</param>
/// <param name="UsingLastGood">True when the last attempt failed but an older snapshot is still active.</param>
/// <param name="IsLoaded">True when an active snapshot is served by <see cref="IScenarioSource.TryGet"/>.</param>
/// <param name="Removed">True when the file was removed and no new sessions start (§9.4).</param>
public sealed record ScenarioStatus(
    string Id,
    string? Revision,
    int SchemaVersion,
    string? Sha256,
    DateTimeOffset? LoadedAtUtc,
    IReadOnlyList<ScenarioDiagnostic> Errors,
    DateTimeOffset LastAttemptAtUtc,
    bool UsingLastGood,
    bool IsLoaded,
    bool Removed = false);

/// <summary>
/// Source of live scenario snapshots (§10): the engine asks it for the active snapshot on every
/// start and for status for monitoring/editor. Implementations must swap snapshots atomically —
/// a scenario is always either fully the old or fully the new one (§8.1/§9).
/// </summary>
public interface IScenarioSource
{
    /// <summary>Active snapshot for a scenario id, or <c>null</c> when unknown/unloaded.</summary>
    CompiledScenario? TryGet(string scenarioId);

    /// <summary>Status of every scenario the source knows about (loaded or failing), §8.4.</summary>
    IReadOnlyList<ScenarioStatus> GetStatus();
}
