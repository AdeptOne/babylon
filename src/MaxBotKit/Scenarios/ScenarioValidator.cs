using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaxBotKit.Scenarios;

/// <summary>
/// Semantic validation of a parsed scenario (spec §8.3): reference integrity, entry shape,
/// dead-end cycles, condition/record/reminder/menu/capture rules, variable names and text
/// budgets. Every finding is a <see cref="ScenarioDiagnostic"/> carrying the offending node and
/// field path ("node → cause"). Called via <see cref="ScenarioLoader"/>; never mutates input.
/// </summary>
public static class ScenarioValidator
{
    private static readonly string[] SysVars =
        ["sys.user.name", "sys.user.id", "sys.chat.id", "sys.now.date", "sys.scenario.id"];

    private static readonly HashSet<string> Operators =
        new(StringComparer.Ordinal) { "eq", "ne", "contains", "startsWith", "gt", "gte", "lt", "lte", "exists", "notExists", "in" };

    private static readonly string[] LinkFields =
        ["next", "success", "goto", "else", "onFail", "onTimeout", "onSkip", "onSelect", "onEmpty", "then"];

    private static readonly string[] TemplateFields =
        ["text", "question", "retryText", "buttonText"];

    /// <summary>Validates the raw parse result against the known extension registrations.</summary>
    /// <param name="raw">Output of <see cref="ScenarioParser.ParseInternal"/>.</param>
    /// <param name="knownRecordTargets">Record sink names registered with the engine (built-ins plus plugins).</param>
    /// <param name="strictReachability">When <c>true</c>, unreachable nodes are errors (<c>E121</c>); default is the warning <c>W121</c>.</param>
    internal static IReadOnlyList<ScenarioDiagnostic> Validate(
        ScenarioRawParse raw,
        IReadOnlySet<string> knownRecordTargets,
        bool strictReachability = false)
    {
        var diags = new List<ScenarioDiagnostic>(raw.Diagnostics);
        var scenarioId = raw.Id ?? "scenario";

        // Scenario id presence/format already produced by the parser.
        if (raw.Nodes.Count == 0 && !diags.Any(d => d.Code == "E002"))
        {
            diags.Add(Err("E002", scenarioId, null, "nodes", "the scenario has no nodes", null));
            return diags;
        }

        // Duplicate ids.
        foreach (var group in raw.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            var first = group.First();
            diags.Add(Err("E021", scenarioId, group.Key, $"nodes[{first.Index}].id",
                $"duplicate node id \"{group.Key}\" — ids must be unique inside the scenario", "rename the second node"));
        }

        var nodesById = raw.Nodes
            .GroupBy(n => n.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        ValidateLimits(raw, scenarioId, diags);
        ValidateStartAndEntry(raw, scenarioId, nodesById, diags);

        var writers = CollectWriters(raw, scenarioId, diags);
        var varValues = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in raw.Vars ?? new JsonObject())
        {
            if (value is not (JsonObject or JsonArray))
            {
                varValues[key] = ScenarioTextRenderer.JsonScalarToText(value);
            }
        }

        foreach (var node in raw.Nodes)
        {
            ValidateReferences(node, scenarioId, nodesById, diags);
            ValidateTemplates(node, scenarioId, varValues, writers, diags);
            ValidateByType(node, scenarioId, knownRecordTargets, writers, diags);
        }

        ValidatePayloadBudget(raw, scenarioId, diags);
        ValidateReachability(raw, scenarioId, nodesById, strictReachability, diags);
        ValidateDeadEndCycles(raw, scenarioId, nodesById, diags);

        return diags;
    }

    // ---------------------------------------------------------------- limits

    private static void ValidateLimits(ScenarioRawParse raw, string scenarioId, List<ScenarioDiagnostic> diags)
    {
        if (raw.Limits is null)
        {
            return;
        }

        foreach (var property in raw.Limits)
        {
            var (min, max) = property.Key switch
            {
                "maxSteps" => (1, 200),
                "maxHopsPerUpdate" => (1, 30),
                "sessionTtlMinutes" => (1, 1440),
                _ => default,
            };

            if (min == 0)
            {
                diags.Add(Err("E010", scenarioId, null, $"limits.{property.Key}",
                    $"unknown limit \"{property.Key}\"", "known limits: maxSteps, maxHopsPerUpdate, sessionTtlMinutes"));
                continue;
            }

            var invalid = property.Value?.GetValueKind() != JsonValueKind.Number;
            if (!invalid)
            {
                var value = property.Value!.GetValue<double>();
                invalid = value < min || value > max;
            }

            if (invalid)
            {
                diags.Add(Err("E021", scenarioId, null, $"limits.{property.Key}",
                    $"limit \"{property.Key}\" must be a number in [{min}..{max}]",
                    $"hard engine ceiling: {property.Key} ≤ {max} (§5.4)"));
            }
        }
    }

    // ---------------------------------------------------------------- entry / start

    private static void ValidateStartAndEntry(
        ScenarioRawParse raw,
        string scenarioId,
        Dictionary<string, ScenarioNode> nodesById,
        List<ScenarioDiagnostic> diags)
    {
        var starts = raw.Nodes.Where(n => n.Type == ScenarioNodeType.Start).ToList();
        if (starts.Count != 1)
        {
            diags.Add(Err("E113", scenarioId, null, "nodes",
                $"the scenario must contain exactly one \"start\" node, found {starts.Count}", "add/remove start nodes"));
            return;
        }

        if (raw.Entry is null)
        {
            return;
        }

        if (!nodesById.TryGetValue(raw.Entry, out var entry) || entry.Type != ScenarioNodeType.Start)
        {
            diags.Add(Err("E112", scenarioId, null, "entry",
                $"entry \"{raw.Entry}\" does not reference the scenario's start node",
                $"the start node is \"{starts[0].Id}\""));
        }
    }

    // ---------------------------------------------------------------- writers

    private static HashSet<string> CollectWriters(ScenarioRawParse raw, string scenarioId, List<ScenarioDiagnostic> diags)
    {
        var writers = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in raw.Nodes)
        {
            switch (node.Type)
            {
                case ScenarioNodeType.Question:
                    if (node.Str("saveTo") is { } qSave)
                    {
                        AddWriter(writers, qSave, node, "saveTo", diags);
                    }

                    break;

                case ScenarioNodeType.Menu:
                    foreach (var button in EnumerateButtons(node, "rows").Concat(EnumerateButtons(node, "rowsTail")))
                    {
                        if (button["save"] is JsonObject save)
                        {
                            if (save["var"]?.GetValueKind() == JsonValueKind.String)
                            {
                                AddWriter(writers, save["var"]!.GetValue<string>(), node, "save.var", diags);
                            }
                            else if (save["var"] is not null)
                            {
                                diags.Add(Err("E313", scenarioId, node.Id, "save.var", "menu button save.var must be a string", null));
                            }

                            if (save["value"] is JsonNode value && value is JsonObject or JsonArray)
                            {
                                diags.Add(Err("E313", scenarioId, node.Id, "save.value", "menu button save.value must be a scalar", null));
                            }
                        }
                    }

                    // Variables the built-in booking provider contract writes before transition (§7.4).
                    if (node.Raw["source"]?["provider"]?.GetValueKind() == JsonValueKind.String
                        && node.Raw["source"]!["provider"]!.GetValue<string>() == "booking")
                    {
                        writers.Add("date");
                        writers.Add("time");
                        writers.Add("slotUnix");
                    }

                    break;

                case ScenarioNodeType.Capture:
                    if (node.Raw["saveTo"] is JsonObject captureSave)
                    {
                        foreach (var pair in captureSave)
                        {
                            if (pair.Value?.GetValueKind() == JsonValueKind.String)
                            {
                                AddWriter(writers, pair.Value.GetValue<string>(), node, "saveTo", diags);
                            }
                            else
                            {
                                diags.Add(Err("E021", scenarioId, node.Id, $"saveTo.{pair.Key}",
                                    "capture saveTo must map contact field → variable name (string)", null));
                            }
                        }
                    }

                    break;

                case ScenarioNodeType.Record:
                    if (node.Str("saveAs") is { } saveAs)
                    {
                        AddWriter(writers, saveAs, node, "saveAs", diags);
                        if (node.Str("target") == "booking")
                        {
                            writers.Add(saveAs + ".remindAtUnix");
                        }
                    }

                    break;
            }
        }

        return writers;
    }

    private static void AddWriter(HashSet<string> writers, string name, ScenarioNode node, string field, List<ScenarioDiagnostic> diags)
    {
        if (!ScenarioParser.IsSafeVarName(name))
        {
            diags.Add(Err("E313", null, node.Id, field,
                $"variable name \"{name}\" must be 1..64 chars of [a-zA-Z][a-zA-Z0-9_-]* (optional one dotted suffix)", "use a readable slug, e.g. customerName"));
            return;
        }

        writers.Add(name);
    }

    // ---------------------------------------------------------------- references

    private static void ValidateReferences(ScenarioNode node, string scenarioId, Dictionary<string, ScenarioNode> nodesById, List<ScenarioDiagnostic> diags)
    {
        if (node.Type == ScenarioNodeType.End)
        {
            foreach (var field in LinkFields)
            {
                if (node.Raw[field] is not null)
                {
                    diags.Add(Err("E161", scenarioId, node.Id, field,
                        $"the \"end\" node must have no outgoing links, found \"{field}\"", "remove the field or use a message node"));
                }
            }

            return;
        }

        foreach (var field in LinkFields)
        {
            if (node.Raw[field] is not JsonNode link)
            {
                continue;
            }

            if (link.GetValueKind() != JsonValueKind.String)
            {
                continue; // `then: null` is legal; other non-strings flagged by type checks below.
            }

            var target = link.GetValue<string>();
            if (!nodesById.ContainsKey(target))
            {
                diags.Add(Err("E111", scenarioId, node.Id, $"nodes[{node.Index}].{field}",
                    $"link \"{field}\" → \"{target}\" points to a node that does not exist",
                    SuggestNode(target, nodesById)));
            }
        }
    }

    private static string? SuggestNode(string target, Dictionary<string, ScenarioNode> nodesById)
    {
        var best = nodesById.Keys
            .Select(id => (id, distance: Levenshtein(id.ToLowerInvariant(), target.ToLowerInvariant())))
            .OrderBy(x => x.distance)
            .FirstOrDefault();

        return best.id is not null && best.distance <= 3 ? $"closest node id: \"{best.id}\"" : null;
    }

    private static int Levenshtein(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            previous = current;
        }

        return previous[b.Length];
    }

    // ---------------------------------------------------------------- templates / vars

    private static readonly Regex Interpolation = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);

    private static void ValidateTemplates(
        ScenarioNode node,
        string scenarioId,
        Dictionary<string, string> varValues,
        HashSet<string> writers,
        List<ScenarioDiagnostic> diags)
    {
        foreach (var field in TemplateFields)
        {
            if (node.Str(field) is { } template)
            {
                CheckTemplate(node, scenarioId, field, template, varValues, writers, diags);
            }
        }

        // record fields are runtime templates.
        if (node.Type == ScenarioNodeType.Record && node.Raw["fields"] is JsonObject fields)
        {
            foreach (var (key, value) in fields)
            {
                if (value?.GetValueKind() == JsonValueKind.String)
                {
                    CheckTemplate(node, scenarioId, $"fields.{key}", value.GetValue<string>(), varValues, writers, diags);
                }
            }
        }

        // condition when.value may be a "{{var}}" comparison operand (§7.5).
        if (node.Type == ScenarioNodeType.Condition && node.Raw["branches"] is JsonArray branches)
        {
            for (var i = 0; i < branches.Count; i++)
            {
                if (branches[i] is JsonObject branch
                    && branch["when"]?["value"]?.GetValueKind() == JsonValueKind.String)
                {
                    var operand = branch["when"]!["value"]!.GetValue<string>();
                    foreach (var name in Interpolation.Matches(operand).Select(m => m.Groups[1].Value))
                    {
                        if (!varValues.ContainsKey(name) && !writers.Contains(name) && !name.StartsWith("sys.", StringComparison.Ordinal))
                        {
                            diags.Add(Err("E312", scenarioId, node.Id, $"branches[{i}].when.value",
                                $"operand references \"{{{{{name}}}}}\" which is never written by any saveTo/save/record", null));
                        }
                    }
                }
            }
        }
    }

    private static void CheckTemplate(
        ScenarioNode node,
        string scenarioId,
        string field,
        string template,
        Dictionary<string, string> varValues,
        HashSet<string> writers,
        List<ScenarioDiagnostic> diags)
    {
        var renderedMax = Interpolation.Replace(template, match =>
        {
            var name = match.Groups[1].Value;
            if (name.StartsWith("sys.", StringComparison.Ordinal))
            {
                if (!SysVars.Contains(name))
                {
                    diags.Add(Err("E311", scenarioId, node.Id, $"nodes[{node.Index}].{field}",
                        $"unknown system variable \"{{{{{name}}}}}\"", $"sys vars: {string.Join(", ", SysVars)}"));
                }

                return string.Empty;
            }

            if (varValues.TryGetValue(name, out var value))
            {
                // Constant parts count towards the maximum possible length (§8.3/E321).
                return value;
            }

            if (writers.Contains(name))
            {
                // Session variables render as empty at their worst case (null → "" per §4).
                return string.Empty;
            }

            diags.Add(Err("E311", scenarioId, node.Id, $"nodes[{node.Index}].{field}",
                $"variable \"{{{{{name}}}}}\" is neither a scenario var nor created by any saveTo/save/record",
                "add a question/capture/menu node writing this variable or fix the name"));
            return string.Empty;
        });

        if (renderedMax.Length > ScenarioLimits.MaxTextChars)
        {
            diags.Add(Err("E321", scenarioId, node.Id, $"nodes[{node.Index}].{field}",
                $"text is {renderedMax.Length} chars after substitution, MAX allows {ScenarioLimits.MaxTextChars}",
                "shorten the text or split it across nodes"));
        }
    }

    // ---------------------------------------------------------------- per-type rules

    private static void ValidateByType(
        ScenarioNode node,
        string scenarioId,
        IReadOnlySet<string> knownRecordTargets,
        HashSet<string> writers,
        List<ScenarioDiagnostic> diags)
    {
        switch (node.Type)
        {
            case ScenarioNodeType.Message:
            case ScenarioNodeType.Start:
                RequireLink(node, "next", scenarioId, diags);
                if (node.Type == ScenarioNodeType.Message && node.Str("text") is null)
                {
                    diags.Add(Err("E021", scenarioId, node.Id, "text", "message nodes require non-empty \"text\"", null));
                }

                break;

            case ScenarioNodeType.Question:
                RequireLink(node, "next", scenarioId, diags);
                if (node.Str("text") is null && node.Str("question") is null)
                {
                    diags.Add(Err("E021", scenarioId, node.Id, "text", "question nodes require \"text\" or \"question\"", null));
                }

                if (node.Str("saveTo") is null)
                {
                    diags.Add(Err("E021", scenarioId, node.Id, "saveTo", "question nodes require \"saveTo\" (variable name)", null));
                }

                if (node.Raw["validate"] is JsonObject validate)
                {
                    ValidateQuestionRules(node, validate, scenarioId, diags);
                }

                if (node.Raw["maxRetries"] is JsonNode maxRetries)
                {
                    if (maxRetries.GetValueKind() != JsonValueKind.Number || (int)maxRetries.GetValue<double>() is < 0 or > 10)
                    {
                        diags.Add(Err("E021", scenarioId, node.Id, "maxRetries", "maxRetries must be an integer 0..10", null));
                    }
                }

                break;

            case ScenarioNodeType.Menu:
                ValidateMenu(node, scenarioId, diags);
                break;

            case ScenarioNodeType.Condition:
                ValidateCondition(node, scenarioId, diags);
                break;

            case ScenarioNodeType.Capture:
                ValidateCapture(node, scenarioId, diags);
                break;

            case ScenarioNodeType.Record:
                ValidateRecord(node, scenarioId, knownRecordTargets, diags);
                break;

            case ScenarioNodeType.Reminder:
                ValidateReminder(node, scenarioId, writers, diags);
                break;

            case ScenarioNodeType.End:
                break; // outgoing links covered by ValidateReferences (E161).
        }
    }

    private static void RequireLink(ScenarioNode node, string field, string scenarioId, List<ScenarioDiagnostic> diags)
    {
        if (node.Str(field) is null)
        {
            diags.Add(Err("E021", scenarioId, node.Id, $"nodes[{node.Index}].{field}",
                $"\"{field}\" is required for {node.Type.ToString().ToLowerInvariant()} nodes", null));
        }
    }

    private static void ValidateQuestionRules(ScenarioNode node, JsonObject validate, string scenarioId, List<ScenarioDiagnostic> diags)
    {
        var type = validate["type"]?.GetValueKind() == JsonValueKind.String ? validate["type"]!.GetValue<string>() : null;
        if (type is not ("text" or "number" or "phone"))
        {
            diags.Add(Err("E021", scenarioId, node.Id, "validate.type",
                "validate.type must be one of: text, number, phone", null));
        }

        if (validate["pattern"]?.GetValueKind() == JsonValueKind.String)
        {
            var pattern = validate["pattern"]!.GetValue<string>();
            if (pattern.Length > 200)
            {
                diags.Add(Err("E021", scenarioId, node.Id, "validate.pattern", "pattern must be ≤ 200 characters", null));
            }
            else
            {
                try
                {
                    _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
                }
                catch (ArgumentException ex)
                {
                    diags.Add(Err("E021", scenarioId, node.Id, "validate.pattern", $"pattern does not compile: {ex.Message}", null));
                }
            }
        }
    }

    private static IEnumerable<JsonObject> EnumerateButtons(ScenarioNode node, string field)
    {
        if (node.Raw[field] is not JsonArray rows)
        {
            yield break;
        }

        foreach (var row in rows.OfType<JsonArray>())
        {
            foreach (var button in row.OfType<JsonObject>())
            {
                yield return button;
            }
        }
    }

    private static void ValidateMenu(ScenarioNode node, string scenarioId, List<ScenarioDiagnostic> diags)
    {
        var hasRows = node.Raw["rows"] is JsonArray;
        var hasSource = node.Raw["source"] is JsonObject;

        if (!hasRows && !hasSource)
        {
            diags.Add(Err("E021", scenarioId, node.Id, "rows", "menu nodes need \"rows\" or \"source\"", null));
            return;
        }

        if (hasRows && hasSource && node.Raw["onSelect"] is null)
        {
            diags.Add(Err("E171", scenarioId, node.Id, "onSelect",
                "menu with \"source\" needs \"onSelect\" — where dynamic buttons without goto go", null));
        }

        if (hasSource)
        {
            var source = (JsonObject)node.Raw["source"]!;
            if (source["provider"]?.GetValueKind() != JsonValueKind.String)
            {
                diags.Add(Err("E021", scenarioId, node.Id, "source.provider", "source.provider must be a non-empty string", null));
            }

            if (node.Str("onSelect") is null)
            {
                diags.Add(Err("E171", scenarioId, node.Id, "onSelect",
                    "menu with \"source\" requires \"onSelect\" (§7.4/E171)", "add onSelect → a node to run on button press"));
            }
        }

        ValidateKeyboardRows(node, "rows", hasRows ? (JsonArray)node.Raw["rows"]! : null, scenarioId, diags, required: hasSource != true);
        ValidateKeyboardRows(node, "rowsTail", node.Raw["rowsTail"] as JsonArray, scenarioId, diags, required: false);

        if (hasRows)
        {
            foreach (var button in EnumerateButtons(node, "rows").Concat(EnumerateButtons(node, "rowsTail")))
            {
                if (button["text"]?.GetValueKind() != JsonValueKind.String)
                {
                    diags.Add(Err("E021", scenarioId, node.Id, "rows", "every menu button needs a string \"text\"", null));
                }

                if (button["goto"]?.GetValueKind() != JsonValueKind.String
                    && !hasSource)
                {
                    diags.Add(Err("E021", scenarioId, node.Id, "rows",
                        "static menu buttons require \"goto\" in v1 (link/geo buttons are deferred)", null));
                }
            }
        }
    }

    private static void ValidateKeyboardRows(
        ScenarioNode node, string field, JsonArray? rows, string scenarioId, List<ScenarioDiagnostic> diags, bool required)
    {
        if (rows is null)
        {
            if (required)
            {
                diags.Add(Err("E021", scenarioId, node.Id, field, $"\"{field}\" must be a non-empty array", null));
            }

            return;
        }

        if (rows.Count == 0 && required)
        {
            diags.Add(Err("E021", scenarioId, node.Id, field, $"\"{field}\" must be a non-empty array", null));
        }

        if (rows.Count > ScenarioLimits.MaxKeyboardRows)
        {
            diags.Add(Err("E331", scenarioId, node.Id, $"nodes[{node.Index}].{field}",
                $"{rows.Count} rows exceed the MAX limit of {ScenarioLimits.MaxKeyboardRows}", "merge rows or use pages"));
        }

        for (var r = 0; r < rows.Count; r++)
        {
            if (rows[r] is not JsonArray row)
            {
                diags.Add(Err("E021", scenarioId, node.Id, $"{field}[{r}]", "keyboard rows must be arrays of buttons", null));
                continue;
            }

            if (row.Count is 0 or > ScenarioLimits.MaxButtonsPerRow)
            {
                diags.Add(Err("E331", scenarioId, node.Id, $"{field}[{r}]",
                    $"row {r} has {row.Count} buttons; MAX allows 1..{ScenarioLimits.MaxButtonsPerRow} per row", null));
            }
        }
    }

    private static void ValidateCondition(ScenarioNode node, string scenarioId, List<ScenarioDiagnostic> diags)
    {
        if (node.Raw["branches"] is not JsonArray branches || branches.Count == 0)
        {
            diags.Add(Err("E131", scenarioId, node.Id, "branches", "condition requires a non-empty \"branches\" array (§7.5/E131)", null));
        }
        else
        {
            if (branches.Count > ScenarioLimits.MaxConditionBranches)
            {
                diags.Add(Err("E131", scenarioId, node.Id, "branches",
                    $"{branches.Count} branches exceed the cap of {ScenarioLimits.MaxConditionBranches}", null));
            }

            for (var i = 0; i < branches.Count; i++)
            {
                if (branches[i] is not JsonObject branch || branch["when"] is not JsonObject when)
                {
                    diags.Add(Err("E131", scenarioId, node.Id, $"branches[{i}].when", "every branch needs a \"when\" object", null));
                    continue;
                }

                var op = when["op"]?.GetValueKind() == JsonValueKind.String ? when["op"]!.GetValue<string>() : null;
                if (op is null || !Operators.Contains(op))
                {
                    diags.Add(Err("E132", scenarioId, node.Id, $"branches[{i}].when.op",
                        $"unknown operator \"{op ?? "<missing>"}\"", $"v1 ops: {string.Join(", ", Operators.Order())}"));
                }
                else if (op != "exists" && op != "notExists" && when["value"] is null)
                {
                    diags.Add(Err("E132", scenarioId, node.Id, $"branches[{i}].when.value",
                        $"operator \"{op}\" requires a \"value\"", null));
                }
                else if (op == "in" && when["value"] is not JsonArray)
                {
                    diags.Add(Err("E132", scenarioId, node.Id, $"branches[{i}].when.value", "\"in\" requires an array value", null));
                }

                if (when["var"]?.GetValueKind() != JsonValueKind.String)
                {
                    diags.Add(Err("E131", scenarioId, node.Id, $"branches[{i}].when.var", "when.var must be a string variable name", null));
                }
            }
        }

        if (node.Str("else") is null)
        {
            diags.Add(Err("E132", scenarioId, node.Id, "else",
                "condition requires \"else\" — deterministic fallback branch (§7.5/E132)", "add else → a node id"));
        }
    }

    private static void ValidateCapture(ScenarioNode node, string scenarioId, List<ScenarioDiagnostic> diags)
    {
        if (node.Str("kind") != "contact")
        {
            diags.Add(Err("E021", scenarioId, node.Id, "kind",
                "v1 capture supports only kind \"contact\"", null));
        }

        if (node.Str("text") is null)
        {
            diags.Add(Err("E021", scenarioId, node.Id, "text", "capture nodes require \"text\"", null));
        }

        if (node.Str("buttonText") is null)
        {
            diags.Add(Err("E021", scenarioId, node.Id, "buttonText", "capture nodes require \"buttonText\"", null));
        }

        if (node.Raw["saveTo"] is not JsonObject || ((JsonObject)node.Raw["saveTo"]!).Count == 0)
        {
            diags.Add(Err("E021", scenarioId, node.Id, "saveTo", "capture requires a non-empty \"saveTo\" map", null));
        }

        if (node.Raw["timeoutMinutes"] is JsonNode timeout)
        {
            if (timeout.GetValueKind() != JsonValueKind.Number || timeout.GetValue<double>() <= 0)
            {
                diags.Add(Err("E021", scenarioId, node.Id, "timeoutMinutes", "timeoutMinutes must be a positive number", null));
            }
            else if (node.Str("onTimeout") is null)
            {
                diags.Add(ScenarioWarning("W531", scenarioId, node.Id, "timeoutMinutes",
                    "timeoutMinutes set without \"onTimeout\" — the session will just close on timeout", null));
            }
        }
    }

    private static void ValidateRecord(ScenarioNode node, string scenarioId, IReadOnlySet<string> knownRecordTargets, List<ScenarioDiagnostic> diags)
    {
        var target = node.Str("target");
        if (target is null)
        {
            diags.Add(Err("E021", scenarioId, node.Id, "target", "record nodes require \"target\"", null));
            return;
        }

        if (!knownRecordTargets.Contains(target))
        {
            diags.Add(Err("E141", scenarioId, node.Id, "target",
                $"record target \"{target}\" is not registered", $"available targets: {string.Join(", ", knownRecordTargets.Order())}"));
        }

        if (node.Raw["fields"] is not JsonObject)
        {
            diags.Add(Err("E021", scenarioId, node.Id, "fields", "record nodes require a \"fields\" object", null));
        }
    }

    private static void ValidateReminder(ScenarioNode node, string scenarioId, HashSet<string> writers, List<ScenarioDiagnostic> diags)
    {
        var hasDelay = node.Str("delay") is not null;
        var hasAt = node.Raw["at"] is JsonObject;

        if (hasDelay && hasAt)
        {
            diags.Add(Err("E151", scenarioId, node.Id, "delay",
                "reminder must set exactly one of \"delay\"/\"at\", not both (§7.8/E151)", null));
        }
        else if (!hasDelay && !hasAt)
        {
            diags.Add(Err("E151", scenarioId, node.Id, "delay",
                "reminder must set one of \"delay\"/\"at\" (§7.8/E151)", null));
        }

        if (hasDelay)
        {
            var parsed = TryParseIso8601Duration(node.Str("delay")!);
            if (parsed is null)
            {
                diags.Add(Err("E152", scenarioId, node.Id, "delay",
                    "unable to parse ISO-8601 duration \"" + node.Str("delay") + "\"", "examples: PT10M, PT24H, P1D"));
            }
            else if (parsed.Value < TimeSpan.FromMinutes(1) || parsed.Value > TimeSpan.FromDays(30))
            {
                diags.Add(Err("E152", scenarioId, node.Id, "delay",
                    $"delay {parsed} is outside [1 minute .. 30 days] (§7.8/E152)", null));
            }
        }

        if (hasAt)
        {
            var atVar = ((JsonObject)node.Raw["at"]!)["var"]?.GetValueKind() == JsonValueKind.String
                ? ((JsonObject)node.Raw["at"]!)["var"]!.GetValue<string>()
                : null;
            if (atVar is null)
            {
                diags.Add(Err("E021", scenarioId, node.Id, "at.var", "reminder at must be { \"var\": \"<name>\" }", null));
            }
            else if (!writers.Contains(atVar) && !atVar.StartsWith("sys.", StringComparison.Ordinal))
            {
                diags.Add(Err("E312", scenarioId, node.Id, "at.var",
                    $"reminder at.var \"{atVar}\" is not created by any saveTo/record saveAs",
                    "a record node with saveAs \"recordId\" (booking sink) provides recordId.remindAtUnix"));
            }
        }

        if (node.Str("text") is null)
        {
            diags.Add(Err("E021", scenarioId, node.Id, "text", "reminder nodes require \"text\"", null));
        }

        RequireLink(node, "next", scenarioId, diags);
    }

    // ---------------------------------------------------------------- payload / graph

    private static void ValidatePayloadBudget(ScenarioRawParse raw, string scenarioId, List<ScenarioDiagnostic> diags)
    {
        foreach (var node in raw.Nodes.Where(n => n.Type == ScenarioNodeType.Menu))
        {
            var sample = $"sb1:{scenarioId}:01234567:{node.Id}:r29c6";
            if (System.Text.Encoding.UTF8.GetByteCount(sample) > ScenarioLimits.MaxPayloadBytes)
            {
                diags.Add(Err("E341", scenarioId, node.Id, "id",
                    "scenario/node ids would push the callback payload over 1024 bytes (§6.1/E341)",
                    "shorten the scenario or node id"));
            }
        }
    }

    private static void ValidateReachability(
        ScenarioRawParse raw,
        string scenarioId,
        Dictionary<string, ScenarioNode> nodesById,
        bool strict,
        List<ScenarioDiagnostic> diags)
    {
        var entry = raw.Nodes.FirstOrDefault(n => n.Type == ScenarioNodeType.Start);
        if (entry is null)
        {
            return;
        }

        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(entry.Id);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!reachable.Add(id) || !nodesById.TryGetValue(id, out var node))
            {
                continue;
            }

            foreach (var field in LinkFields.Concat(["onSelect", "onEmpty"]))
            {
                if (node.Str(field) is { } target && !reachable.Contains(target))
                {
                    queue.Enqueue(target);
                }
            }

            foreach (var button in EnumerateButtons(node, "rows").Concat(EnumerateButtons(node, "rowsTail")))
            {
                if (button["goto"]?.GetValueKind() == JsonValueKind.String)
                {
                    queue.Enqueue(button["goto"]!.GetValue<string>());
                }
            }
        }

        foreach (var node in raw.Nodes.Where(n => !reachable.Contains(n.Id)))
        {
            diags.Add(strict
                ? Err("E121", scenarioId, node.Id, $"nodes[{node.Index}].id",
                    $"node \"{node.Id}\" is unreachable from start (§8.3/E121)", "draw an incoming link or delete the node")
                : ScenarioWarning("W121", scenarioId, node.Id, $"nodes[{node.Index}].id",
                    $"node \"{node.Id}\" is unreachable from start — draw an incoming link or delete it", null));
        }
    }

    private static void ValidateDeadEndCycles(ScenarioRawParse raw, string scenarioId, Dictionary<string, ScenarioNode> nodesById, List<ScenarioDiagnostic> diags)
    {
        // Subgraph of automatic transitions only: start/message next, condition branches/else,
        // record next, reminder next. A cycle here spins without any user input (E122).
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 unvisited, 1 in-stack, 2 done

        bool Visit(string id)
        {
            if (!nodesById.TryGetValue(id, out var node))
            {
                return false;
            }

            if (state.TryGetValue(id, out var marker))
            {
                return marker == 1;
            }

            state[id] = 1;
            var autoTargets = node.Type switch
            {
                ScenarioNodeType.Start or ScenarioNodeType.Message or ScenarioNodeType.Record or ScenarioNodeType.Reminder =>
                    node.Str("next") is null ? Array.Empty<string>() : new[] { node.Str("next")! },
                ScenarioNodeType.Condition when node.Raw["branches"] is JsonArray branches =>
                    branches.OfType<JsonObject>().Where(b => b["goto"]?.GetValueKind() == JsonValueKind.String)
                        .Select(b => b["goto"]!.GetValue<string>())
                        .Concat(node.Str("else") is null ? Array.Empty<string>() : new[] { node.Str("else")! })
                        .ToArray(),
                _ => Array.Empty<string>(),
            };

            foreach (var target in autoTargets)
            {
                if (Visit(target))
                {
                    return true;
                }
            }

            state[id] = 2;
            return false;
        }

        foreach (var node in raw.Nodes)
        {
            if (!state.ContainsKey(node.Id) && Visit(node.Id))
            {
                diags.Add(Err("E122", scenarioId, node.Id, "next",
                    $"a cycle of automatic nodes (message/condition/record/reminder) passes through \"{node.Id}\" — it would spin without user input (§8.3/E122)",
                    "put a menu/question/capture inside the cycle, or add an exit branch"));
                return; // one report is enough; the DFS already found the witness node
            }
        }
    }

    // ---------------------------------------------------------------- helpers

    internal static TimeSpan? TryParseIso8601Duration(string value)
    {
        // Supports the common ISO-8601 forms used in scenarios: PnDTnHnMnS (no weeks/years in v1).
        var match = Regex.Match(value, @"^P(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+(?:\.\d+)?)S)?)?$",
            RegexOptions.None, TimeSpan.FromMilliseconds(100));
        if (!match.Success || (match.Groups[1].Success == false && match.Groups[2].Success == false
            && match.Groups[3].Success == false && match.Groups[4].Success == false))
        {
            return null;
        }

        var days = match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 0;
        var hours = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
        var minutes = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0;
        var seconds = match.Groups[4].Success ? double.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        return TimeSpan.FromDays(days) + TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
    }

    private static ScenarioDiagnostic Err(string code, string? scenario, string? nodeId, string fieldPath, string message, string? hint) =>
        new(code, ScenarioDiagnosticSeverity.Error, scenario, nodeId, fieldPath, message, hint);

    private static ScenarioDiagnostic ScenarioWarning(string code, string scenario, string? nodeId, string fieldPath, string message, string? hint) =>
        new(code, ScenarioDiagnosticSeverity.Warning, scenario, nodeId, fieldPath, message, hint);
}
