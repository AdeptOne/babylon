using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;

namespace MaxBotKit.Scenarios;

/// <summary>
/// An in-memory <see cref="IScenarioSource"/> for tests and single-file embedding: scenarios are
/// supplied precompiled or as bytes and can be re-set atomically to simulate a reload.
/// </summary>
public sealed class InMemoryScenarioSource : IScenarioSource
{
    private readonly object _gate = new();
    private readonly Dictionary<string, CompiledScenario> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ScenarioStatus> _status = new(StringComparer.Ordinal);

    /// <summary>Loads bytes; when invalid the previous snapshot (if any) stays active and the
    /// error is recorded in the status (§9.3), returning the diagnostics.</summary>
    public IReadOnlyList<ScenarioDiagnostic> Set(string scenarioId, ReadOnlySpan<byte> utf8Bytes)
    {
        var outcome = ScenarioLoader.Load(utf8Bytes, ScenarioLoader.BuiltInRecordTargets, _strict);
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (outcome.Success && outcome.Scenario is { } scenario)
            {
                _active[scenario.Id] = scenario;
                _status[scenario.Id] = new ScenarioStatus(
                    scenario.Id, scenario.Revision, scenario.SchemaVersion, scenario.SnapshotHash,
                    now, outcome.Diagnostics, now, UsingLastGood: false, IsLoaded: true);
            }
            else
            {
                var previous = _status.GetValueOrDefault(scenarioId);
                _status[scenarioId] = new ScenarioStatus(
                    scenarioId, previous?.Revision ?? string.Empty,
                    previous?.SchemaVersion ?? ScenarioLimits.CurrentSchemaVersion,
                    previous?.Sha256, previous?.LoadedAtUtc,
                    outcome.Diagnostics.ToList(), now,
                    UsingLastGood: previous?.IsLoaded == true,
                    IsLoaded: previous?.IsLoaded == true);
            }

            return outcome.Diagnostics;
        }
    }

    /// <summary>Publishes an already-compiled snapshot atomically.</summary>
    public void Set(CompiledScenario scenario)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            _active[scenario.Id] = scenario;
            _status[scenario.Id] = new ScenarioStatus(
                scenario.Id, scenario.Revision, scenario.SchemaVersion, scenario.SnapshotHash,
                now, Array.Empty<ScenarioDiagnostic>(), now, false, true);
        }
    }

    /// <summary>Unloads a scenario (new sessions stop, active sessions keep their pinned snapshot).</summary>
    public void Remove(string scenarioId)
    {
        lock (_gate)
        {
            _active.Remove(scenarioId);
            if (_status.TryGetValue(scenarioId, out var status))
            {
                _status[scenarioId] = status with { IsLoaded = false, Removed = true, LastAttemptAtUtc = DateTimeOffset.UtcNow };
            }
        }
    }

    private readonly bool _strict;

    /// <summary>Creates the source; <paramref name="strictReachability"/> enables <c>E121</c>.</summary>
    public InMemoryScenarioSource(bool strictReachability = false) => _strict = strictReachability;

    /// <inheritdoc />
    public CompiledScenario? TryGet(string scenarioId)
    {
        lock (_gate)
        {
            return _active.GetValueOrDefault(scenarioId);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ScenarioStatus> GetStatus()
    {
        lock (_gate)
        {
            return _status.Values.ToList();
        }
    }
}

/// <summary>
/// Watches one or more directories of <c>*.json</c> scenario files and hot-reloads them (§9):
/// a <see cref="FileSystemWatcher"/> (change/create/delete) plus a SHA-256 polling fallback for
/// network mounts, each debounced. A file compiles to an immutable snapshot that is swapped in by
/// reference (volatile field) — never mutated in place; a file that fails to parse/validate keeps
/// its last good snapshot and records the E-codes in <see cref="GetStatus"/>. Deleting a file
/// unloads the scenario (new sessions get the "reloading" service text).
/// </summary>
public sealed class FileScenarioSource : IScenarioSource, IDisposable
{
    private readonly IReadOnlyList<string> _directories;
    private readonly TimeSpan _poll;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;
    private readonly bool _strict;
    private readonly object _gate = new();
    private readonly Dictionary<string, CompiledScenario> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ScenarioStatus> _status = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _hashes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _dispose = new();
    private Task? _pollLoop;
    private DateTimeOffset _lastScanAtUtc = DateTimeOffset.MinValue;

    /// <summary>Watches <paramref name="directories"/> for scenario JSON files.</summary>
    /// <param name="directories">Directories scanned for <c>*.json</c> (recursively one level deep is not done; flat).</param>
    /// <param name="pollInterval">SHA-256 polling fallback (§9.1). Default 3 s.</param>
    /// <param name="timeProvider">Clock for debounce and tests.</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="strictReachability">Enable strict <c>E121</c> on load.</param>
    public FileScenarioSource(
        IEnumerable<string> directories,
        TimeSpan? pollInterval = null,
        TimeProvider? timeProvider = null,
        ILogger? logger = null,
        bool strictReachability = false)
    {
        _directories = directories.ToList();
        _poll = pollInterval ?? TimeSpan.FromSeconds(3);
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger;
        _strict = strictReachability;
    }

    /// <inheritdoc />
    public CompiledScenario? TryGet(string scenarioId)
    {
        lock (_gate)
        {
            return _active.GetValueOrDefault(scenarioId);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ScenarioStatus> GetStatus()
    {
        lock (_gate)
        {
            return _status.Values.ToList();
        }
    }

    /// <summary>Runs an initial scan and starts the watcher + poll loop. Awaitable so tests can start deterministic.</summary>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        Refresh();
        foreach (var directory in _directories.Where(Directory.Exists))
        {
            var watcher = new FileSystemWatcher(directory)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            watcher.Changed += (_, _) => ScheduleRefresh();
            watcher.Created += (_, _) => ScheduleRefresh();
            watcher.Deleted += (_, _) => ScheduleRefresh();
            watcher.Renamed += (_, _) => ScheduleRefresh();
            _watchers[directory] = watcher;
        }

        _pollLoop = Task.Run(() => PollLoopAsync(_dispose.Token));
        return Task.CompletedTask;
    }

    private void ScheduleRefresh()
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (now - _lastScanAtUtc < TimeSpan.FromMilliseconds(500))
            {
                return; // 500 ms debounce (§9.3).
            }

            _lastScanAtUtc = now;
        }

        try
        {
            Refresh();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "scenario refresh failed");
        }
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_poll);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    Refresh();
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "scenario poll refresh failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down.
        }
    }

    /// <summary>
    /// Scans every watched directory, recompiles files whose SHA-256 changed and swaps snapshots
    /// atomically. Public so hosts/tests can force a deterministic reload.
    /// </summary>
    public void Refresh()
    {
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var directory in _directories)
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.json").OrderBy(System.IO.Path.GetFullPath, StringComparer.Ordinal))
            {
                seenFiles.Add(Path.GetFullPath(file));
                LoadFile(file);
            }
        }

        // Files that disappeared: unload their scenarios (§9.4).
        lock (_gate)
        {
            var lost = _hashes.Keys.Where(path => !seenFiles.Contains(path)).ToList();
            foreach (var path in lost)
            {
                _hashes.Remove(path);
                var id = _statusByFile.GetValueOrDefault(path);
                if (id is not null && _active.TryGetValue(id, out var scenario) && !_hashes.Keys.Any(p => _statusByFile.GetValueOrDefault(p) == id))
                {
                    _active.Remove(id);
                    if (_status.TryGetValue(id, out var st))
                    {
                        _status[id] = st with { IsLoaded = false, Removed = true, LastAttemptAtUtc = _time.GetUtcNow() };
                    }
                }

                _statusByFile.Remove(path);
            }
        }
    }

    private readonly Dictionary<string, string> _statusByFile = new(StringComparer.Ordinal);

    private void LoadFile(string file)
    {
        var fullPath = Path.GetFullPath(file);
        string contentHash;
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(file);
            contentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        }
        catch (IOException)
        {
            return; // transient lock while the editor writes tmp→rename.
        }

        lock (_gate)
        {
            if (_hashes.TryGetValue(fullPath, out var known) && known == contentHash)
            {
                return; // unchanged — no recompile, no churn (§9.2).
            }
        }

        var outcome = ScenarioLoader.Load(bytes, ScenarioLoader.BuiltInRecordTargets, _strict);
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            _hashes[fullPath] = contentHash; // remember the attempt hash so we do not loop on a broken file.
            if (outcome.Success && outcome.Scenario is { } scenario)
            {
                // E003: the same scenario id from another file with different content — first file wins.
                if (_active.TryGetValue(scenario.Id, out var existing) && existing.SnapshotHash != scenario.SnapshotHash)
                {
                    var ownerFile = _statusByFile.FirstOrDefault(kv => kv.Value == scenario.Id).Key;
                    if (ownerFile is not null && ownerFile != fullPath)
                    {
                        _status[$"{scenario.Id}#{Path.GetFileName(fullPath)}"] = new ScenarioStatus(
                            scenario.Id, scenario.Revision, scenario.SchemaVersion, scenario.SnapshotHash,
                            null,
                            new[] { new ScenarioDiagnostic(
                                "E003", ScenarioDiagnosticSeverity.Error, scenario.Id, null, "id",
                                $"scenario id \"{scenario.Id}\" is already loaded from another file with different content",
                                "give the scenarios distinct ids or deduplicate the file") },
                            now, UsingLastGood: false, IsLoaded: false);
                        _logger?.LogWarning("E003 duplicate scenario id {Scenario} from {File}", scenario.Id, file);
                        return;
                    }
                }

                var previous = _status.GetValueOrDefault(scenario.Id);
                _active[scenario.Id] = scenario; // CAS by reference: readers see old or new, never a torn snapshot.
                _status[scenario.Id] = new ScenarioStatus(
                    scenario.Id, scenario.Revision, scenario.SchemaVersion, scenario.SnapshotHash,
                    now, outcome.Diagnostics, now, UsingLastGood: false, IsLoaded: true);
                _statusByFile[fullPath] = scenario.Id;
                _logger?.LogInformation("scenario {Scenario} loaded (snapshot {Hash})", scenario.Id, scenario.SnapshotHash8);
            }
            else
            {
                // Broken file: keep the last good snapshot, publish E-codes in status (§9.3).
                var id = _statusByFile.GetValueOrDefault(fullPath) ?? Path.GetFileNameWithoutExtension(file);
                var prev = _status.GetValueOrDefault(id);
                _status[id] = new ScenarioStatus(
                    id, prev?.Revision ?? string.Empty, prev?.SchemaVersion ?? ScenarioLimits.CurrentSchemaVersion,
                    prev?.Sha256, prev?.LoadedAtUtc, outcome.Diagnostics.ToList(), now,
                    UsingLastGood: prev?.IsLoaded == true, IsLoaded: prev?.IsLoaded == true);
                _logger?.LogWarning("scenario file {File} rejected: {Diags}", file, outcome.DiagnosticsText);
            }
        }
    }

    /// <summary>Stops watchers and the poll loop.</summary>
    public void Dispose()
    {
        _dispose.Cancel();
        foreach (var watcher in _watchers.Values)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        _watchers.Clear();
        try
        {
            _pollLoop?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // expected.
        }

        _dispose.Dispose();
        GC.SuppressFinalize(this);
    }
}
