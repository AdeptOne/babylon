using System.Collections.Concurrent;

namespace MaxBotKit.Dialogs;

/// <summary>
/// Per-conversation dialog record: the current state plus arbitrary session data
/// (counters, collected form fields, …).
/// </summary>
public sealed class DialogRecord
{
    /// <summary>Current state name.</summary>
    public string State { get; set; }

    /// <summary>Free-form session data. Keys are case-sensitive.</summary>
    public IDictionary<string, object?> Data { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>When the record was last modified (UTC).</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Creates a record in the given state.</summary>
    public DialogRecord(string state)
    {
        State = state;
    }
}

/// <summary>Storage abstraction for <see cref="DialogStateMachine"/>; swap in Redis/EF for production.</summary>
public interface IDialogStateStorage
{
    /// <summary>Reads a record or returns <c>null</c>.</summary>
    Task<DialogRecord?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Writes a record.</summary>
    Task SetAsync(string key, DialogRecord record, CancellationToken cancellationToken = default);

    /// <summary>Removes a record (no-op when absent).</summary>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>Thread-safe in-memory storage (default for single-process bots).</summary>
public sealed class InMemoryDialogStateStorage : IDialogStateStorage
{
    private readonly ConcurrentDictionary<string, DialogRecord> _records = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<DialogRecord?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(_records.TryGetValue(key, out var record) ? record : null);

    /// <inheritdoc />
    public Task SetAsync(string key, DialogRecord record, CancellationToken cancellationToken = default)
    {
        _records[key] = record;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _records.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>
/// A small, explicit state machine per conversation: allowed transitions are declared
/// up front, every transition runs under a per-conversation lock, and enter/exit hooks
/// fire in a deterministic order.
/// </summary>
/// <example>
/// <code>
/// var sm = new DialogStateMachine()
///     .Allow("idle", "awaiting_choice")
///     .OnEnter("awaiting_choice", async (key, ct) => await api.SendTextToUserAsync(...));
/// await sm.SetStateAsync(userId.ToString(), "awaiting_choice");
/// </code>
/// </example>
public sealed class DialogStateMachine
{
    private readonly record struct Transition(string From, string To);

    private readonly IDialogStateStorage _storage;
    private readonly HashSet<Transition> _transitions = new();
    private readonly Dictionary<string, Func<string, CancellationToken, Task>> _onEnter = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<string, CancellationToken, Task>> _onExit = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);
    private readonly string _initialState;
    private bool _strict = true;

    /// <summary>Creates the machine.</summary>
    /// <param name="storage">Backing storage; in-memory by default.</param>
    /// <param name="initialState">State assigned to brand-new conversations.</param>
    public DialogStateMachine(IDialogStateStorage? storage = null, string initialState = "idle")
    {
        _storage = storage ?? new InMemoryDialogStateStorage();
        _initialState = initialState;
    }

    /// <summary>When <c>false</c> (default is <c>true</c>), undeclared transitions are allowed.</summary>
    public DialogStateMachine WithStrictTransitions(bool strict = true)
    {
        _strict = strict;
        return this;
    }

    /// <summary>Declares that a conversation may move from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public DialogStateMachine Allow(string from, string to)
    {
        _transitions.Add(new Transition(from, to));
        return this;
    }

    /// <summary>Registers a hook invoked after the conversation entered <paramref name="state"/>.</summary>
    public DialogStateMachine OnEnter(string state, Func<string, CancellationToken, Task> hook)
    {
        _onEnter[state] = hook;
        return this;
    }

    /// <summary>Registers a hook invoked before the conversation leaves <paramref name="state"/>.</summary>
    public DialogStateMachine OnExit(string state, Func<string, CancellationToken, Task> hook)
    {
        _onExit[state] = hook;
        return this;
    }

    /// <summary>Reads the record, creating it in the initial state when the conversation is new.</summary>
    public async Task<DialogRecord> GetOrCreateAsync(string key, CancellationToken cancellationToken = default)
    {
        var gate = Gate(key);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var record = await _storage.GetAsync(key, cancellationToken);
            if (record is not null)
            {
                return record;
            }

            record = new DialogRecord(_initialState);
            await _storage.SetAsync(key, record, cancellationToken);
            return record;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Current state of the conversation (creating it when new).</summary>
    public async Task<string> GetStateAsync(string key, CancellationToken cancellationToken = default) =>
        (await GetOrCreateAsync(key, cancellationToken)).State;

    /// <summary>
    /// Moves the conversation to <paramref name="to"/> if the transition is allowed,
    /// running exit/enter hooks. Returns <c>false</c> when the transition is not declared
    /// (strict mode) — the state is left untouched in that case.
    /// </summary>
    public async Task<bool> TryTransitionAsync(string key, string to, CancellationToken cancellationToken = default)
    {
        var gate = Gate(key);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var record = await _storage.GetAsync(key, cancellationToken) ?? new DialogRecord(_initialState);
            var from = record.State;
            if (from == to)
            {
                return true;
            }

            if (_strict && !_transitions.Contains(new Transition(from, to)))
            {
                return false;
            }

            if (_onExit.TryGetValue(from, out var exit))
            {
                await exit(key, cancellationToken);
            }

            record.State = to;
            record.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _storage.SetAsync(key, record, cancellationToken);

            if (_onEnter.TryGetValue(to, out var enter))
            {
                await enter(key, cancellationToken);
            }

            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Atomically mutates the record's <see cref="DialogRecord.Data"/> under the
    /// conversation lock (typical use: incrementing a counter on a button press).
    /// </summary>
    public async Task MutateAsync(string key, Action<DialogRecord> mutate, CancellationToken cancellationToken = default)
    {
        var gate = Gate(key);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var record = await _storage.GetAsync(key, cancellationToken) ?? new DialogRecord(_initialState);
            mutate(record);
            record.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _storage.SetAsync(key, record, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Ends the conversation (e.g. <c>/reset</c>).</summary>
    public Task ResetAsync(string key, CancellationToken cancellationToken = default) =>
        _storage.RemoveAsync(key, cancellationToken);

    private SemaphoreSlim Gate(string key) => _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
}
