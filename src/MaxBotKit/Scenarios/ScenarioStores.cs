using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaxBotKit.Scenarios;

/// <summary>A row of the engine's <c>scenario_records</c> journal (§7.7).</summary>
public sealed class ScenarioRecordRow
{
    /// <summary>Record id (also surfaced via <c>saveAs</c>).</summary>
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    /// <summary>Scenario id.</summary>
    [JsonPropertyName("scenario")]
    public required string Scenario { get; set; }

    /// <summary>Record target/sink name.</summary>
    [JsonPropertyName("target")]
    public required string Target { get; set; }

    /// <summary>MAX user id of the author.</summary>
    [JsonPropertyName("userId")]
    public required string UserId { get; set; }

    /// <summary>Creation time, unix seconds.</summary>
    [JsonPropertyName("tsUnix")]
    public required long TsUnix { get; set; }

    /// <summary>Interpolated record fields as JSON.</summary>
    [JsonPropertyName("fieldsJson")]
    public required string FieldsJson { get; set; }
}

/// <summary>A row of the engine's <c>scenario_reminders</c> journal (§7.8).</summary>
public sealed class ScenarioReminderRow
{
    /// <summary>Idempotency key: <c>&lt;scenario&gt;:&lt;sessionKey&gt;:&lt;nodeId&gt;</c> (§7.8 — no duplicates after restart).</summary>
    [JsonPropertyName("key")]
    public required string Key { get; set; }

    /// <summary>User to deliver to.</summary>
    [JsonPropertyName("userId")]
    public required string UserId { get; set; }

    /// <summary>Scenario id.</summary>
    [JsonPropertyName("scenario")]
    public required string Scenario { get; set; }

    /// <summary>Pinned snapshot hash (delivery reuses the pinned snapshot for <c>then</c>).</summary>
    [JsonPropertyName("hash")]
    public required string SnapshotHash { get; set; }

    /// <summary>Reminder node id.</summary>
    [JsonPropertyName("nodeId")]
    public required string NodeId { get; set; }

    /// <summary>Rendered text frozen at schedule time (null-vars already resolved worst-case).</summary>
    [JsonPropertyName("text")]
    public required string Text { get; set; }

    /// <summary>Node to resume after delivery (or <c>null</c>).</summary>
    [JsonPropertyName("then")]
    public string? Then { get; set; }

    /// <summary>Delivery time, unix seconds.</summary>
    [JsonPropertyName("dueUnix")]
    public required long DueUnix { get; set; }

    /// <summary>Whether the reminder was already delivered.</summary>
    [JsonPropertyName("sent")]
    public bool Sent { get; set; }
}

/// <summary>
/// Persistence for record/reminder journals. The default implementation is a JSON file journal
/// under the data directory; product hosts may swap in an EF/SQLite store (that is exactly the
/// scenario_reminders contract of the BookingBot vertical).
/// </summary>
public interface IScenarioStore
{
    /// <summary>Appends a record row.</summary>
    Task AppendRecordAsync(ScenarioRecordRow row, CancellationToken cancellationToken = default);

    /// <summary>Upserts a reminder row by its idempotency key (existing keys are kept as-is).</summary>
    Task ScheduleReminderAsync(ScenarioReminderRow row, CancellationToken cancellationToken = default);

    /// <summary>Loads due unsent reminders (dueUnix ≤ now).</summary>
    Task<IReadOnlyList<ScenarioReminderRow>> GetDueRemindersAsync(long nowUnix, CancellationToken cancellationToken = default);

    /// <summary>Marks a reminder delivered (idempotent).</summary>
    Task MarkReminderSentAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// File-backed <see cref="IScenarioStore"/>: two append/rewrite JSON journals with atomic
/// tmp+rename writes and an in-process lock. Suitable for single-process bots and tests;
/// replace via <see cref="ScenarioEngineOptions.Store"/> for multi-instance deployments.
/// </summary>
public sealed class JsonFileScenarioStore : IScenarioStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _directory;

    /// <summary>Creates the store rooted at a directory (created on demand).</summary>
    public JsonFileScenarioStore(string directory) => _directory = directory;

    private string RecordsPath => Path.Combine(_directory, "scenario_records.json");

    private string RemindersPath => Path.Combine(_directory, "scenario_reminders.json");

    /// <inheritdoc />
    public async Task AppendRecordAsync(ScenarioRecordRow row, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = await ReadListAsync<ScenarioRecordRow>(RecordsPath, cancellationToken).ConfigureAwait(false);
            rows.Add(row);
            await WriteListAsync(RecordsPath, rows, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task ScheduleReminderAsync(ScenarioReminderRow row, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = await ReadListAsync<ScenarioReminderRow>(RemindersPath, cancellationToken).ConfigureAwait(false);
            if (rows.Any(r => r.Key == row.Key))
            {
                return; // idempotency key already scheduled — restart-safe no-op (§7.8).
            }

            rows.Add(row);
            await WriteListAsync(RemindersPath, rows, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ScenarioReminderRow>> GetDueRemindersAsync(long nowUnix, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = await ReadListAsync<ScenarioReminderRow>(RemindersPath, cancellationToken).ConfigureAwait(false);
            return rows.Where(r => !r.Sent && r.DueUnix <= nowUnix).OrderBy(r => r.DueUnix).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task MarkReminderSentAsync(string key, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = await ReadListAsync<ScenarioReminderRow>(RemindersPath, cancellationToken).ConfigureAwait(false);
            var row = rows.FirstOrDefault(r => r.Key == key && !r.Sent);
            if (row is null)
            {
                return;
            }

            row.Sent = true;
            await WriteListAsync(RemindersPath, rows, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<List<T>> ReadListAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return new List<T>();
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<T>>(bytes, JsonOptions) ?? new List<T>();
        }
        catch (JsonException)
        {
            return new List<T>();
        }
    }

    private static async Task WriteListAsync<T>(string path, List<T> rows, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var tempPath = path + ".tmp";
        await File.WriteAllBytesAsync(tempPath, JsonSerializer.SerializeToUtf8Bytes(rows, JsonOptions), cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, path, overwrite: true);
    }
}
