namespace MaxBotKit;

/// <summary>
/// Configuration for the MAX Bot API client. Bound from the <c>MaxBot</c> configuration
/// section (appsettings.json or environment variables such as <c>MaxBot__BotToken</c>).
/// The environment variable <c>MAX_BOT_TOKEN</c> takes precedence when set.
/// </summary>
public sealed class MaxBotOptions
{
    /// <summary>Default configuration section name.</summary>
    public const string SectionName = "MaxBot";

    /// <summary>Name of the environment variable that overrides <see cref="BotToken"/>.</summary>
    public const string TokenEnvironmentVariable = "MAX_BOT_TOKEN";

    /// <summary>Default API endpoint recommended by the official documentation.</summary>
    public const string DefaultBaseUrl = "https://platform-api2.max.ru";

    /// <summary>Bot access token issued by the MAX business platform.</summary>
    public string BotToken { get; set; } = string.Empty;

    /// <summary>API base URL. Defaults to <see cref="DefaultBaseUrl"/>.</summary>
    public string BaseUrl { get; set; } = DefaultBaseUrl;

    /// <summary>Long polling settings.</summary>
    public LongPollingOptions LongPolling { get; set; } = new();

    /// <summary>HTTP retry settings.</summary>
    public RetryOptions Retry { get; set; } = new();

    /// <summary>Outgoing message throttle settings (the API allows 2 messages/second per chat).</summary>
    public ThrottleOptions Throttle { get; set; } = new();

    /// <summary>
    /// Optional bundle of user CA roots. Required for hosts signed by a root that is
    /// missing from the system trust store — in particular <c>platform-api2.max.ru</c>,
    /// which is signed by the "Russian Trusted Root CA" (Минцифры) root absent from
    /// stock Ubuntu/Debian/container stores. Bound from <c>MaxBot:CaCertificates:Path</c>
    /// (a single string or an array of paths). When unconfigured, behavior is unchanged.
    /// </summary>
    public CaCertificatesOptions CaCertificates { get; set; } = new();

    /// <summary>Throws when the configuration is not usable.</summary>
    /// <exception cref="MaxBotConfigurationException">The bot token is missing, the base URL is invalid, or a configured CA bundle file does not exist.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(BotToken))
        {
            throw new MaxBotConfigurationException(
                $"Bot token is not configured. Set the '{SectionName}:BotToken' key in appsettings.json, " +
                $"the '{SectionName}__BotToken' environment variable, or the '{TokenEnvironmentVariable}' environment variable. " +
                "You can find the token on the MAX business platform: Chat-bots → your bot → Settings.");
        }

        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new MaxBotConfigurationException($"'{BaseUrl}' is not a valid absolute http(s) base URL for {SectionName}:BaseUrl.");
        }

        foreach (var bundlePath in CaCertificates.Paths)
        {
            if (string.IsNullOrWhiteSpace(bundlePath))
            {
                continue;
            }

            if (!File.Exists(bundlePath))
            {
                throw new MaxBotConfigurationException(
                    $"CA bundle '{bundlePath}' ({SectionName}:CaCertificates:Path) does not exist. " +
                    "Point it at a PEM/PKCS#7 file containing the CA root (for hosts in the Russian Federation " +
                    "see the README section 'TLS в РФ: корень Минцифры').");
            }
        }
    }
}

/// <summary>Long polling settings for <c>GET /updates</c>.</summary>
public sealed class LongPollingOptions
{
    /// <summary>Long polling timeout in seconds (server side, 0–90).</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Maximum number of updates per request (1–1000).</summary>
    public int Limit { get; set; } = 100;

    /// <summary>
    /// Comma-separated raw update types to subscribe to (e.g. <c>"message_created,message_callback"</c>).
    /// When <c>null</c>, the server delivers all types the bot is entitled to.
    /// </summary>
    public string? Types { get; set; }

    /// <summary>
    /// Extra time added to the HTTP request deadline on top of <see cref="TimeoutSeconds"/>
    /// so that slow server responses are detected before the transport kills the socket.
    /// </summary>
    public int HttpSlackSeconds { get; set; } = 15;

    /// <summary>Delay before reconnecting after a failed polling cycle.</summary>
    public TimeSpan ErrorBackoff { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Ceiling for the growing reconnect delay.</summary>
    public TimeSpan MaxErrorBackoff { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>Retry policy for transient HTTP failures.</summary>
public sealed class RetryOptions
{
    /// <summary>Maximum total attempts per request (1 disables retries).</summary>
    public int MaxAttempts { get; set; } = 4;

    /// <summary>Base delay for exponential backoff.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Ceiling for a single backoff delay.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Maximum acceptable <c>Retry-After</c> value; larger values fall back to the computed backoff.</summary>
    public TimeSpan MaxRetryAfter { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Whether to add random jitter (±20%) to backoff delays. Disable in tests.</summary>
    public bool UseJitter { get; set; } = true;

    /// <summary>Deadline for regular (non long-poll) HTTP requests.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>Settings for the per-target outgoing message throttle.</summary>
public sealed class ThrottleOptions
{
    /// <summary>Minimum interval between two sends to the same target. The API allows 2 msg/sec.</summary>
    public TimeSpan MinSendInterval { get; set; } = TimeSpan.FromMilliseconds(510);

    /// <summary>Disables throttling entirely (use only when the sending rate is controlled elsewhere).</summary>
    public bool Disabled { get; set; }
}

/// <summary>
/// Optional user CA bundle settings. When at least one path is configured, the kit's
/// HTTP handler validates server certificate chains against the bundled certificates
/// instead of the system trust store — needed for hosts signed by a non-system root
/// (e.g. "Russian Trusted Root CA" / Минцифры for <c>platform-api2.max.ru</c>).
/// </summary>
public sealed class CaCertificatesOptions
{
    /// <summary>
    /// Paths to one or more certificate bundle files (PEM or PKCS#7), each containing a CA
    /// root and, if the server does not send them, the required intermediate certificates.
    /// Bound from <c>MaxBot:CaCertificates:Path</c>, which accepts a single string or an array.
    /// </summary>
    public IReadOnlyList<string> Paths { get; set; } = Array.Empty<string>();

    /// <summary><c>true</c> when at least one non-empty path is configured.</summary>
    public bool IsConfigured => Paths.Any(path => !string.IsNullOrWhiteSpace(path));
}
