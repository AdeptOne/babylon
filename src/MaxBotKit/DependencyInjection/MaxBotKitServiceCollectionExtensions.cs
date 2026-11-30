using MaxBotKit.Dialogs;
using MaxBotKit.Internal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MaxBotKit;

/// <summary>
/// DI wiring for MaxBotKit: <see cref="IMaxBotApi"/>, <see cref="UpdateRouter"/>,
/// <see cref="MaxBotPoller"/> and an automatically started polling hosted service.
/// </summary>
public static class MaxBotKitServiceCollectionExtensions
{
    /// <summary>Named HttpClient used by the kit.</summary>
    public const string HttpClientName = "maxbotkit";

    /// <summary>
    /// Registers the MAX Bot API client and (optionally) long polling.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">
    /// Configuration root; the <c>MaxBot</c> section is bound to <see cref="MaxBotOptions"/>.
    /// The <c>MAX_BOT_TOKEN</c> environment variable overrides <c>BotToken</c>.
    /// </param>
    /// <param name="configure">Extra programmatic configuration applied after binding.</param>
    /// <param name="useLongPolling">
    /// When <c>true</c> (default) a background polling service is registered.
    /// Set to <c>false</c> for webhook-based bots or manual <see cref="MaxBotPoller.RunAsync"/>.
    /// </param>
    public static IServiceCollection AddMaxBotKit(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<MaxBotOptions>? configure = null,
        bool useLongPolling = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<MaxBotOptions>(configuration.GetSection(MaxBotOptions.SectionName));

        // MaxBot:CaCertificates:Path accepts a single string or a JSON array; the standard
        // binder cannot express "string or array" on one key, so the bundle paths are
        // bound explicitly (registered before the user delegate, which still wins).
        services.Configure<MaxBotOptions>(options => options.CaCertificates = BindCaCertificates(configuration));

        // MAX_BOT_TOKEN overrides everything: it is the safest place for a secret in dev/prod.
        var envToken = configuration[MaxBotOptions.TokenEnvironmentVariable];
        if (!string.IsNullOrWhiteSpace(envToken))
        {
            services.Configure<MaxBotOptions>(options => options.BotToken = envToken);
        }

        if (configure is not null)
        {
            services.Configure(configure);
        }

        return AddCore(services, useLongPolling);
    }

    /// <summary>Registers the kit without any configuration source (options via <paramref name="configure"/> only).</summary>
    public static IServiceCollection AddMaxBotKit(
        this IServiceCollection services,
        Action<MaxBotOptions> configure,
        bool useLongPolling = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.Configure(configure);
        return AddCore(services, useLongPolling);
    }

    private static IServiceCollection AddCore(IServiceCollection services, bool useLongPolling)
    {
        // Validate eagerly and with the kit's own exception type: resolving IOptions<MaxBotOptions>
        // without a token throws MaxBotConfigurationException with a remediation message.
        services.Configure<MaxBotOptions>(o => o.Validate());

        services.AddHttpClient(HttpClientName, (sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<MaxBotOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
            }
        })
        .ConfigurePrimaryHttpMessageHandler(sp =>
        {
            // Stock handler unless MaxBot:CaCertificates:Path is set, in which case the
            // server chain is validated against the bundle instead of the system store.
            var options = sp.GetRequiredService<IOptions<MaxBotOptions>>().Value;
            return MaxBotHttpClientHandler.Create(options);
        });

        services.TryAddSingleton<SendThrottle>(sp =>
            new SendThrottle(sp.GetRequiredService<IOptions<MaxBotOptions>>().Value.Throttle));

        services.TryAddSingleton<IMaxBotApi>(sp =>
        {
            var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = httpClientFactory.CreateClient(HttpClientName);
            var options = sp.GetRequiredService<IOptions<MaxBotOptions>>().Value;
            var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
            return new MaxBotClient(httpClient, options, loggerFactory, sp.GetRequiredService<SendThrottle>());
        });

        services.TryAddSingleton(sp => new UpdateRouter(sp.GetRequiredService<ILoggerFactory>()));
        services.TryAddSingleton(sp => new MaxBotPoller(
            sp.GetRequiredService<IMaxBotApi>(),
            sp.GetRequiredService<UpdateRouter>(),
            sp.GetRequiredService<IOptions<MaxBotOptions>>().Value,
            sp.GetRequiredService<ILoggerFactory>()));

        services.TryAddSingleton<DialogStateMachine>();
        services.TryAddSingleton<IDialogStateStorage, InMemoryDialogStateStorage>();

        if (useLongPolling)
        {
            services.AddHostedService<MaxBotPollingHostedService>();
        }

        return services;
    }

    /// <summary>
    /// Binds <c>MaxBot:CaCertificates:Path</c>, which accepts either a single string
    /// ("Path": "/ca-bundle.pem") or an array ("Path": ["/a.pem", "/b.pem"]).
    /// </summary>
    private static CaCertificatesOptions BindCaCertificates(IConfiguration configuration)
    {
        var pathSection = configuration.GetSection(
            $"{MaxBotOptions.SectionName}:{nameof(MaxBotOptions.CaCertificates)}:Path");

        var scalar = pathSection.Value;
        if (!string.IsNullOrWhiteSpace(scalar))
        {
            return new CaCertificatesOptions { Paths = new[] { scalar.Trim() } };
        }

        var paths = pathSection.GetChildren()
            .Select(entry => entry.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .ToList();

        return new CaCertificatesOptions { Paths = paths };
    }
}
