using MaxBotKit.Scenarios;
using Xunit;

namespace MaxBotKit.Tests;

/// <summary>Parser/loader contract (§2.3, §8.3): file-level codes, canonical snapshot hash.</summary>
public class ScenarioParsingTests
{
    private const string Minimal = """
        { "schemaVersion": 1, "id": "min", "entry": "start",
          "nodes": [ { "id": "start", "type": "start", "next": "hi" },
                     { "id": "hi", "type": "message", "text": "привет", "next": "bye" },
                     { "id": "bye", "type": "end" } ] }
        """;

    [Fact]
    public void Minimal_scenario_loads_without_findings()
    {
        var outcome = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(Minimal));

        Assert.True(outcome.Success, outcome.DiagnosticsText);
        Assert.NotNull(outcome.Scenario);
        Assert.Equal("min", outcome.Scenario!.Id);
        Assert.Equal("start", outcome.Scenario.EntryNodeId);
    }

    [Fact]
    public void Dollar_schema_field_is_accepted()
    {
        var json = Minimal.Replace("\"schemaVersion\"", "\"$schema\": \"https://x/schema.json\", \"schemaVersion\"");

        var outcome = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));

        Assert.True(outcome.Success, outcome.DiagnosticsText);
    }

    [Fact]
    public void Malformed_json_reports_E002_without_throwing()
    {
        var outcome = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes("{ \"id\": \"x\", broken"));

        Assert.False(outcome.Success);
        Assert.Contains(outcome.Errors, d => d.Code == "E002");
    }

    [Fact]
    public void Oversized_file_reports_E002()
    {
        var json = Minimal.Replace("привет", new string('х', ScenarioLimits.MaxFileBytes));

        var outcome = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));

        Assert.Contains(outcome.Errors, d => d.Code == "E002");
    }

    [Fact]
    public void Newer_schema_version_reports_E001()
    {
        var json = Minimal.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2");

        var outcome = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));

        Assert.Contains(outcome.Errors, d => d.Code == "E001");
    }

    [Fact]
    public void Unknown_top_level_field_reports_E010()
    {
        var json = Minimal.Replace("\"entry\": \"start\",", "\"entry\": \"start\", \"extra\": 1,");

        var outcome = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));

        Assert.Contains(outcome.Errors, d => d.Code == "E010");
    }

    [Fact]
    public void Invalid_scenario_id_reports_E020()
    {
        var json = Minimal.Replace("\"id\": \"min\"", "\"id\": \"Мин Сценарий!!\"");

        var outcome = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));

        Assert.Contains(outcome.Errors, d => d.Code == "E020");
    }

    [Fact]
    public void Object_valued_var_reports_E313()
    {
        var json = Minimal.Replace(
            "\"entry\": \"start\",",
            """ "entry": "start", "vars": { "o": { "a": 1 } }, """);

        var outcome = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));

        Assert.Contains(outcome.Errors, d => d.Code == "E313");
    }

    [Fact]
    public void Snapshot_hash_is_order_insensitive_and_stable()
    {
        var a = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(Minimal)).Scenario!;
        var reordered = """
            { "nodes": [ { "type": "message", "next": "bye", "text": "привет", "id": "hi" },
                         { "next": "hi", "type": "start", "id": "start" },
                         { "type": "end", "id": "bye" } ],
              "entry": "start", "id": "min", "schemaVersion": 1 }
            """;
        var b = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(reordered)).Scenario!;

        Assert.Equal(a.SnapshotHash, b.SnapshotHash);
        Assert.Equal(8, a.SnapshotHash8.Length);
    }

    [Fact]
    public void Whitespace_perturbation_changes_snapshot_hash()
    {
        var a = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(Minimal)).Scenario!;
        var b = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(Minimal.Replace("привет", "привет!"))).Scenario!;

        Assert.NotEqual(a.SnapshotHash, b.SnapshotHash);
    }
}

/// <summary>Semantic validator: every E-code must point at a node and a field ("node → cause", §8.2).</summary>
public class ScenarioValidatorTests
{
    private static ScenarioLoadOutcome Load(string json) =>
        ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));

    private const string SkeletonFormat =
        """{ "schemaVersion": 1, "id": "v", "entry": "start", "nodes": [ $NODES$ ] }""";

    private static string Wrap(string nodes) => SkeletonFormat.Replace("$NODES$", nodes, StringComparison.Ordinal);

    private static readonly string HealthyPair =
        """
        { "id": "start", "type": "start", "next": "bye" }, { "id": "bye", "type": "end" }
        """;

    [Fact]
    public void Healthy_minimal_graph_passes()
    {
        var outcome = Load(Wrap(HealthyPair));

        Assert.True(outcome.Success, outcome.DiagnosticsText);
    }

    [Fact]
    public void Unknown_node_type_reports_E101_on_node()
    {
        var outcome = Load(Wrap("""{ "id": "x", "type": "telepathy" }, """ + HealthyPair));

        var finding = Assert.Single(outcome.Errors, d => d.Code == "E101");
        Assert.Equal("x", finding.NodeId);
        Assert.Contains("nodes[0].type", finding.FieldPath);
    }

    [Fact]
    public void Duplicate_node_id_reports_E021()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "bye" }, { "id": "bye", "type": "end" }, { "id": "bye", "type": "end" }
            """));

        Assert.Contains(outcome.Errors, d => d.Code == "E021");
    }

    [Fact]
    public void Missing_start_reports_E113()
    {
        var outcome = Load(Wrap("""{ "id": "bye", "type": "end" }"""));

        Assert.Contains(outcome.Errors, d => d.Code == "E113");
    }

    [Fact]
    public void Entry_not_start_reports_E112()
    {
        var outcome = Load(Wrap(HealthyPair).Replace("\"entry\": \"start\"", "\"entry\": \"bye\""));

        Assert.Contains(outcome.Errors, d => d.Code == "E112");
    }

    [Fact]
    public void Dangling_link_reports_E111_with_candidate_hint()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "godbye" }, { "id": "bye", "type": "end" }
            """));

        var finding = Assert.Single(outcome.Errors, d => d.Code == "E111");
        Assert.Equal("start", finding.NodeId);
        Assert.Contains("nodes[0].next", finding.FieldPath);
        Assert.Contains("bye", finding.Hint);
    }

    [Fact]
    public void Unreachable_node_is_W121_and_error_only_in_strict_mode()
    {
        var json = Wrap(
            """
            { "id": "start", "type": "start", "next": "bye" }, { "id": "bye", "type": "end" },
            { "id": "ghost", "type": "end", "text": "?" }
            """);

        var lenient = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));
        Assert.True(lenient.Success);
        Assert.Contains(lenient.Warnings, d => d.Code == "W121" && d.NodeId == "ghost");

        var strict = ScenarioLoader.Load(System.Text.Encoding.UTF8.GetBytes(json), strictReachability: true);
        Assert.Contains(strict.Errors, d => d.Code == "E121" && d.NodeId == "ghost");
    }

    [Fact]
    public void Auto_cycle_without_user_input_reports_E122()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "a" },
            { "id": "a", "type": "message", "text": "1", "next": "b" },
            { "id": "b", "type": "condition", "branches": [ { "when": { "var": "x", "op": "exists" }, "goto": "a" } ], "else": "a" },
            { "id": "bye", "type": "end" }
            """));

        Assert.Contains(outcome.Errors, d => d.Code == "E122");
    }

    [Fact]
    public void Cycle_through_menu_is_allowed()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "m" },
            { "id": "m", "type": "menu", "text": "?", "rows": [ [ { "text": "ещё", "goto": "m" }, { "text": "x", "goto": "bye" } ] ] },
            { "id": "bye", "type": "end" }
            """));

        Assert.True(outcome.Success, outcome.DiagnosticsText);
    }

    [Fact]
    public void Condition_requires_branches_and_else_E131_E132()
    {
        var noBranches = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "c" },
            { "id": "c", "type": "condition", "branches": [], "else": "bye" },
            { "id": "bye", "type": "end" }
            """));
        Assert.Contains(noBranches.Errors, d => d.Code == "E131");

        var noElse = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "c" },
            { "id": "c", "type": "condition", "branches": [ { "when": { "var": "x", "op": "exists" }, "goto": "bye" } ] },
            { "id": "bye", "type": "end" }
            """));
        Assert.Contains(noElse.Errors, d => d.Code == "E132");
    }

    [Fact]
    public void Unknown_condition_operator_reports_E132()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "c" },
            { "id": "c", "type": "condition", "branches": [ { "when": { "var": "x", "op": "regex", "value": "y" }, "goto": "bye" } ], "else": "bye" },
            { "id": "bye", "type": "end" }
            """));

        var finding = Assert.Single(outcome.Errors, d => d.Code == "E132");
        Assert.Contains("branches[0].when.op", finding.FieldPath);
    }

    [Fact]
    public void Unknown_record_target_reports_E141_listing_available()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "r" },
            { "id": "r", "type": "record", "target": "crm", "fields": { "a": "b" }, "next": "bye" },
            { "id": "bye", "type": "end" }
            """));

        var finding = Assert.Single(outcome.Errors, d => d.Code == "E141");
        Assert.Contains("booking", finding.Hint);
    }

    [Fact]
    public void Reminder_with_both_time_sources_reports_E151_and_bad_delay_E152()
    {
        var both = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "r" },
            { "id": "r", "type": "reminder", "delay": "PT10M", "at": { "var": "t" }, "text": "!", "next": "bye" },
            { "id": "bye", "type": "end" }
            """));
        Assert.Contains(both.Errors, d => d.Code == "E151");

        var outOfRange = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "r" },
            { "id": "r", "type": "reminder", "delay": "P90D", "text": "!", "next": "bye" },
            { "id": "bye", "type": "end" }
            """));
        Assert.Contains(outOfRange.Errors, d => d.Code == "E152");
    }

    [Fact]
    public void Reminder_at_var_must_be_written_by_a_sink_E312()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "r" },
            { "id": "r", "type": "reminder", "at": { "var": "recordId.remindAtUnix" }, "text": "!", "next": "bye" },
            { "id": "bye", "type": "end" }
            """));

        Assert.Contains(outcome.Errors, d => d.Code == "E312" && d.NodeId == "r");
    }

    [Fact]
    public void End_with_outgoing_link_reports_E161()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "bye" }, { "id": "bye", "type": "end", "next": "start" }
            """));

        Assert.Contains(outcome.Errors, d => d.Code == "E161");
    }

    [Fact]
    public void Dynamic_menu_without_onSelect_reports_E171()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "m" },
            { "id": "m", "type": "menu", "text": "?", "source": { "provider": "booking", "action": "dates" } },
            { "id": "bye", "type": "end" }
            """));

        Assert.Contains(outcome.Errors, d => d.Code == "E171" && d.NodeId == "m");
    }

    [Fact]
    public void Unknown_variable_in_text_reports_E311()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "m" },
            { "id": "m", "type": "message", "text": "Привет, {{nobody}}", "next": "bye" },
            { "id": "bye", "type": "end" }
            """));

        var finding = Assert.Single(outcome.Errors, d => d.Code == "E311");
        Assert.Equal("m", finding.NodeId);
        Assert.Contains("text", finding.FieldPath);
    }

    [Fact]
    public void Overlong_text_reports_E321()
    {
        var outcome = Load(Wrap(
            string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                """
                {{ "id": "start", "type": "start", "next": "m" }},
                {{ "id": "m", "type": "message", "text": "{0}", "next": "bye" }},
                {{ "id": "bye", "type": "end" }}
                """,
                new string('д', 4001))));

        Assert.Contains(outcome.Errors, d => d.Code == "E321");
    }

    [Fact]
    public void Keyboard_limit_violations_report_E331()
    {
        var rows = string.Join(",", Enumerable.Range(0, 31).Select(_ => """[ { "text": "к", "goto": "bye" } ]"""));
        var outcome = Load(Wrap(
            string.Format(
                """
                {{ "id": "start", "type": "start", "next": "m" }},
                {{ "id": "m", "type": "menu", "text": "?", "rows": [ {0} ] }},
                {{ "id": "bye", "type": "end" }}
                """,
                rows)));

        Assert.Contains(outcome.Errors, d => d.Code == "E331");
    }

    [Fact]
    public void Diagnostic_shape_carries_node_field_and_hint()
    {
        var outcome = Load(Wrap(
            """
            { "id": "start", "type": "start", "next": "godbye" }, { "id": "bye", "type": "end" }
            """));

        var finding = outcome.Errors.First();
        Assert.NotNull(finding.Message);
        Assert.Equal("v", finding.Scenario);
        Assert.Equal(ScenarioDiagnosticSeverity.Error, finding.Severity);
    }
}
