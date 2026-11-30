using System.Text.Json;

namespace MaxBotKit.Examples.BookingBot.Bot;

/// <summary>
/// The showcase rule: the bot speaks only what <c>scenario.json</c> says. The scenario file is
/// the single source of every user-visible string; the engine renders dialog texts from its
/// nodes, and this class exposes the file's <c>vars</c> (keys <c>text.*</c>) so the host-side
/// pieces (engine notices, admin cards, admin buttons) can stay literal-free too.
/// Templates use single-brace tokens (<c>{name}</c>) — distinct from the DSL's <c>{{var}}</c>.
/// </summary>
public sealed class ScenarioStrings
{
    private Dictionary<string, string> _values;

    public ScenarioStrings(string scenarioFilePath)
    {
        FilePath = scenarioFilePath;
        _values = Read(scenarioFilePath);
    }

    /// <summary>Path the strings were loaded from (also the hot-reload source file).</summary>
    public string FilePath { get; }

    /// <summary>Value for <c>vars["text.*"]</c>; throws when the showcase file forgot a key.</summary>
    public string Get(string key) =>
        _values.TryGetValue(key, out var value)
            ? value
            : throw new InvalidOperationException($"scenario.json vars are missing \"{key}\"");

    /// <summary>Value for <c>key</c>, or <c>null</c> when absent.</summary>
    public string? TryGet(string key) =>
        _values.TryGetValue(key, out var value) ? value : null;

    /// <summary>Formats a template, replacing <c>{token}</c> with the given values (ordinal match).</summary>
    public string Format(string key, IReadOnlyDictionary<string, string?> tokens)
    {
        var template = Get(key);
        if (tokens.Count == 0)
        {
            return template;
        }

        foreach (var (name, value) in tokens)
        {
            template = template.Replace("{" + name + "}", value ?? string.Empty, StringComparison.Ordinal);
        }

        return template;
    }

    /// <summary>Re-reads the file after an edit (host texts pick up new strings; the engine reloads itself).</summary>
    public void Reload() => _values = Read(FilePath);

    private static Dictionary<string, string> Read(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("vars", out var vars) &&
            vars.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in vars.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    result[property.Name] = property.Value.GetString()!;
                }
            }
        }

        return result;
    }
}
