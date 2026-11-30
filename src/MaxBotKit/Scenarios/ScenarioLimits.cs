namespace MaxBotKit.Scenarios;

/// <summary>
/// Hard limits of the scenario DSL v1 (<c>docs/scenario-dsl.md</c> §2.2). Some are set by the
/// MAX platform (text length, keyboard size, callback payload), others protect the engine and
/// the editor from pathological scenarios. Per-scenario overrides live in the <c>limits</c>
/// section and may only lower the hard caps.
/// </summary>
public static class ScenarioLimits
{
    /// <summary>Schema version understood by this engine. A higher file version fails with <c>E001</c>.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Maximum UTF-8 size of a scenario file (hard cap, <c>E002</c>).</summary>
    public const int MaxFileBytes = 512 * 1024;

    /// <summary>Maximum number of nodes per scenario (hard cap, <c>E004</c>).</summary>
    public const int MaxNodes = 300;

    /// <summary>Maximum number of branches of one <c>condition</c> node (hard cap <c>E131</c>).</summary>
    public const int MaxConditionBranches = 30;

    /// <summary>Maximum number of keyboard rows (MAX platform limit, <c>E331</c>).</summary>
    public const int MaxKeyboardRows = 30;

    /// <summary>Maximum number of buttons in one keyboard row (MAX platform limit, <c>E331</c>).</summary>
    public const int MaxButtonsPerRow = 7;

    /// <summary>Maximum rendered text length in characters (MAX platform limit, <c>E321</c>).</summary>
    public const int MaxTextChars = 4000;

    /// <summary>Maximum length of a node id.</summary>
    public const int MaxNodeIdLength = 64;

    /// <summary>Maximum length of a scenario id.</summary>
    public const int MaxScenarioIdLength = 64;

    /// <summary>Maximum callback payload length in UTF-8 bytes (MAX platform limit, <c>E341</c>).</summary>
    public const int MaxPayloadBytes = 1024;

    /// <summary>Default per-scenario node budget for one session (<c>limits.maxSteps</c>).</summary>
    public const int DefaultMaxSteps = 40;

    /// <summary>Default per-scenario node-execution budget for a single update (<c>limits.maxHopsPerUpdate</c>).</summary>
    public const int DefaultMaxHopsPerUpdate = 10;

    /// <summary>Default session TTL in minutes after which the session is considered dead (<c>limits.sessionTtlMinutes</c>).</summary>
    public const int DefaultSessionTtlMinutes = 60;

    /// <summary>Maximum nodes of one scenario after which the editor warns (SHOULD; not enforced by the engine).</summary>
    public const int RecommendedMaxNodes = 200;

    internal const int MaxQuestionRetries = 3;
    internal const int MaxCaptureTextRetries = 2;
}
