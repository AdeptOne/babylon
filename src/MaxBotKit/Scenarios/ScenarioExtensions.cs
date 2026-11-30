namespace MaxBotKit.Scenarios;

/// <summary>The <c>source</c> section of a dynamic menu node (§7.4).</summary>
/// <param name="Provider">Provider name, e.g. <c>booking</c>.</param>
/// <param name="Action">Provider action, e.g. <c>dates</c> or <c>slots</c>.</param>
/// <param name="ArgsTemplate">Raw argument templates (rendered before the call).</param>
public sealed record MenuSourceSpec(string Provider, string? Action, IReadOnlyDictionary<string, string> ArgsTemplate);

/// <summary>A button returned by an <see cref="IMenuSourceProvider"/> — same shape as static menu buttons.</summary>
public sealed class MenuButton
{
    /// <summary>Button label.</summary>
    public required string Text { get; init; }

    /// <summary>Target node; empty means "go to the menu's <c>onSelect</c>".</summary>
    public string? Goto { get; init; }

    /// <summary>Variables written before the transition (the <c>slots</c> contract sets <c>time</c> and <c>slotUnix</c> together).</summary>
    public IReadOnlyDictionary<string, string?>? Save { get; init; }
}

/// <summary>
/// Extension point for dynamic keyboards of <c>menu.source</c> nodes (§10). The engine renders
/// <c>args</c>, calls the provider and paints the returned buttons into the keyboard; provider
/// failure produces a service text and the session stays put.
/// </summary>
public interface IMenuSourceProvider
{
    /// <summary>Provider name matched against <c>source.provider</c>.</summary>
    string Name { get; }

    /// <summary>Resolves the buttons for one menu render. May read (never write) session vars.</summary>
    /// <param name="source">Parsed source section (action + rendered args).</param>
    /// <param name="session">Current session (variables are visible to the provider).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<MenuButton>> ResolveAsync(MenuSourceSpec source, ScenarioSession session, CancellationToken cancellationToken = default);
}

/// <summary>
/// Extension point for persisting <c>record</c> node payloads (§7.7/§10). The engine always writes
/// its own <c>scenario_records</c> row; sinks add domain behavior (slot reservation, CRM push…)
/// and return the record id exposed to the session as the <c>saveAs</c> variable.
/// </summary>
public interface IRecordSink
{
    /// <summary>Target name matched against <c>record.target</c> (built-ins: lead, booking, ticket).</summary>
    string Target { get; }

    /// <summary>Persists the row and returns the record id (stored into <c>saveAs</c>).</summary>
    /// <param name="fields">Interpolated field map (string/number/bool/null values).</param>
    /// <param name="session">Current session.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<RecordResult> SaveAsync(IReadOnlyDictionary<string, string?> fields, ScenarioSession session, CancellationToken cancellationToken = default);
}

/// <summary>Result of an <see cref="IRecordSink"/> call: id plus optional session variables to merge.</summary>
/// <param name="RecordId">Id surfaced to the scenario via <c>saveAs</c>.</param>
/// <param name="SetVars">Extra session variables (e.g. <c>recordId.remindAtUnix</c> for booking).</param>
public sealed record RecordResult(string RecordId, IReadOnlyDictionary<string, string?>? SetVars = null);
