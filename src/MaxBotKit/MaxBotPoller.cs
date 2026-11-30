using MaxBotKit.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MaxBotKit;

/// <summary>
/// Long polling loop over <c>GET /updates</c>. The loop survives transient API failures
/// with a growing backoff and advances the resume <c>marker</c> only after the current
/// page was dispatched, so updates are never skipped on reconnect.
/// </summary>
/// <remarks>
/// Delivery semantics: handler exceptions are logged and the marker still advances
/// (at-most-once per update). If the process crashes mid-page, the marker was not
/// committed, so MAX redelivers the page on the next start (at-least-once overall).
/// </remarks>
public sealed class MaxBotPoller
{
    private readonly IMaxBotApi _api;
    private readonly UpdateRouter _router;
    private readonly MaxBotOptions _options;
    private readonly ILogger _logger;

    /// <summary>Creates the poller.</summary>
    public MaxBotPoller(IMaxBotApi api, UpdateRouter router, MaxBotOptions options, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(options);
        _api = api;
        _router = router;
        _options = options;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<MaxBotPoller>();
    }

    /// <summary>
    /// Runs the polling loop until <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        long? marker = null;
        var consecutiveErrors = 0;

        _logger.LogInformation(
            "MaxBotKit polling loop started (timeout={Timeout}s, limit={Limit}).",
            _options.LongPolling.TimeoutSeconds,
            _options.LongPolling.Limit);

        while (!cancellationToken.IsCancellationRequested)
        {
            UpdateList page;
            try
            {
                page = await _api.GetUpdatesAsync(
                    new GetUpdatesRequest { Marker = marker },
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (MaxApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                // A bad token will not fix itself: fail fast with a clear message.
                _logger.LogCritical(ex, "Authentication failed; stopping the polling loop. Check MaxBot:BotToken.");
                throw;
            }
            catch (Exception ex)
            {
                consecutiveErrors++;
                var backoff = NextBackoff(consecutiveErrors);
                _logger.LogWarning(ex, "Polling cycle failed (error #{Errors}); reconnecting in {Delay}s.", consecutiveErrors, backoff.TotalSeconds);
                try
                {
                    await Task.Delay(backoff, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            consecutiveErrors = 0;

            foreach (var update in page.Updates)
            {
                try
                {
                    await _router.RouteAsync(update, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Router already logs; keep the loop alive for the remaining updates.
                    _logger.LogError(ex, "Unhandled error while routing update at marker {Marker}.", page.Marker);
                }
            }

            if (page.Marker.HasValue)
            {
                marker = page.Marker;
            }
        }

        _logger.LogInformation("MaxBotKit polling loop stopped.");
    }

    private TimeSpan NextBackoff(int consecutiveErrors)
    {
        var seconds = _options.LongPolling.ErrorBackoff.TotalSeconds * Math.Pow(2, Math.Min(consecutiveErrors - 1, 6));
        var capped = Math.Min(seconds, _options.LongPolling.MaxErrorBackoff.TotalSeconds);
        return TimeSpan.FromSeconds(capped);
    }
}

/// <summary>
/// <see cref="BackgroundService"/> wrapper that runs <see cref="MaxBotPoller"/> inside a
/// generic host (registered automatically by <c>AddMaxBotKit</c>).
/// </summary>
public sealed class MaxBotPollingHostedService : BackgroundService
{
    private readonly MaxBotPoller _poller;

    /// <summary>Wraps the poller for the host.</summary>
    public MaxBotPollingHostedService(MaxBotPoller poller)
    {
        _poller = poller;
    }

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => _poller.RunAsync(stoppingToken);
}
