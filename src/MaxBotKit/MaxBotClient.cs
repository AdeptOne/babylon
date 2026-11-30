using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MaxBotKit.Internal;
using MaxBotKit.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MaxBotKit;

/// <summary>
/// Abstraction over the MAX Bot API REST surface. Implemented by <see cref="MaxBotClient"/>;
/// fake this interface in unit tests to avoid any network access.
/// </summary>
public interface IMaxBotApi
{
    /// <summary>Returns information about the bot behind the configured token (<c>GET /me</c>).</summary>
    Task<BotInfo> GetMeAsync(CancellationToken cancellationToken = default);

    /// <summary>Fetches a page of updates (<c>GET /updates</c>).</summary>
    Task<UpdateList> GetUpdatesAsync(GetUpdatesRequest request, CancellationToken cancellationToken = default);

    /// <summary>Sends a message (<c>POST /messages</c>).</summary>
    Task<SendMessageResult> SendMessageAsync(SendMessageRequest request, NewMessageBody body, CancellationToken cancellationToken = default);

    /// <summary>Edits a message (<c>PUT /messages</c>).</summary>
    Task<OperationResult> EditMessageAsync(string messageId, NewMessageBody body, CancellationToken cancellationToken = default);

    /// <summary>Deletes a message (<c>DELETE /messages</c>).</summary>
    Task<OperationResult> DeleteMessageAsync(string messageId, CancellationToken cancellationToken = default);

    /// <summary>Acknowledges a button press (<c>POST /answers</c>).</summary>
    Task<OperationResult> AnswerCallbackAsync(string callbackId, CallbackAnswer answer, CancellationToken cancellationToken = default);
}

/// <summary>Parameters for <c>GET /updates</c>.</summary>
public sealed record GetUpdatesRequest
{
    /// <summary>Resume marker from the previous page; commits all earlier updates.</summary>
    public long? Marker { get; init; }

    /// <summary>Maximum number of updates (1–1000). Defaults to the options value.</summary>
    public int? Limit { get; init; }

    /// <summary>Long polling timeout in seconds. Defaults to the options value.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>Update types to subscribe to (comma separated on the wire).</summary>
    public IReadOnlyList<string>? Types { get; init; }
}

/// <summary>Target and options for <c>POST /messages</c>.</summary>
public sealed record SendMessageRequest
{
    /// <summary>Target dialog/chat/channel identifier.</summary>
    public required long TargetId { get; init; }

    /// <summary><c>true</c> when <see cref="TargetId"/> is a user id (dialog); <c>false</c> for chat_id.</summary>
    public required bool IsUserTarget { get; init; }

    /// <summary>Suppress link previews when <c>true</c>.</summary>
    public bool? DisableLinkPreview { get; init; }

    /// <summary>Sends to a dialog with the given user.</summary>
    public static SendMessageRequest ToUser(long userId, bool? disableLinkPreview = null) =>
        new() { TargetId = userId, IsUserTarget = true, DisableLinkPreview = disableLinkPreview };

    /// <summary>Sends to a chat or channel.</summary>
    public static SendMessageRequest ToChat(long chatId, bool? disableLinkPreview = null) =>
        new() { TargetId = chatId, IsUserTarget = false, DisableLinkPreview = disableLinkPreview };
}

/// <summary>
/// Thin, strongly-typed client over the MAX Bot API (see https://dev.max.ru/docs-api).
/// Requests carry the bot token in the <c>Authorization</c> header; transient failures
/// (network errors, 429, 5xx) are retried with exponential backoff and <c>Retry-After</c> support.
/// </summary>
public sealed class MaxBotClient : IMaxBotApi
{
    private readonly HttpClient _httpClient;
    private readonly MaxBotOptions _options;
    private readonly ILogger _logger;
    private readonly SendThrottle _throttle;

    /// <summary>Creates a client over an externally supplied <see cref="HttpClient"/>.</summary>
    /// <param name="httpClient">Configured HTTP client (BaseAddress may be overridden by options).</param>
    /// <param name="options">Client options; must pass <see cref="MaxBotOptions.Validate"/>.</param>
    /// <param name="loggerFactory">Optional logger factory.</param>
    /// <param name="throttle">Optional outgoing throttle; a shared instance serializes sends per target.</param>
    /// <exception cref="MaxBotConfigurationException">Options are invalid.</exception>
    public MaxBotClient(HttpClient httpClient, MaxBotOptions options, ILoggerFactory? loggerFactory = null, SendThrottle? throttle = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _httpClient = httpClient;
        _options = options;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<MaxBotClient>();
        _throttle = throttle ?? new SendThrottle(options.Throttle);

        if (_httpClient.BaseAddress is null)
        {
            _httpClient.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        }

        if (!_httpClient.DefaultRequestHeaders.Contains("Authorization"))
        {
            // The MAX Bot API expects the raw token in the Authorization header (no Bearer prefix).
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", options.BotToken);
        }

        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
    }

    /// <inheritdoc />
    public Task<BotInfo> GetMeAsync(CancellationToken cancellationToken = default) =>
        SendAsync<BotInfo>(HttpMethod.Get, "me", query: null, content: null, longPoll: false, cancellationToken: cancellationToken);

    /// <inheritdoc />
    public async Task<UpdateList> GetUpdatesAsync(GetUpdatesRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var timeout = request.TimeoutSeconds ?? _options.LongPolling.TimeoutSeconds;
        var limit = request.Limit ?? _options.LongPolling.Limit;
        var types = request.Types;
        var typesParam = types is { Count: > 0 } ? string.Join(",", types) : _options.LongPolling.Types;

        var query = new QueryBuilder()
            .Add("limit", limit)
            .Add("timeout", timeout)
            .Add("marker", request.Marker)
            .Add("types", typesParam);

        try
        {
            return await SendAsync<UpdateList>(HttpMethod.Get, "updates", query, content: null, longPoll: true, longPollTimeoutSeconds: timeout, cancellationToken);
        }
        catch (LongPollTimeoutException)
        {
            // The server did not answer within timeout + slack: the connection stalled.
            // Treat as an empty page and let the poller reconnect.
            _logger.LogDebug("Long polling request timed out after {Timeout}s; reconnecting.", timeout);
            return new UpdateList { Updates = Array.Empty<Update>(), Marker = null };
        }
    }

    /// <inheritdoc />
    public async Task<SendMessageResult> SendMessageAsync(SendMessageRequest request, NewMessageBody body, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(body);

        if (string.IsNullOrWhiteSpace(body.Text) && body.Attachments is not { Count: > 0 })
        {
            throw new ArgumentException("A message must contain text and/or at least one attachment.", nameof(body));
        }

        await _throttle.WaitAsync(
            request.IsUserTarget ? $"u:{request.TargetId}" : $"c:{request.TargetId}",
            cancellationToken);

        var query = new QueryBuilder()
            .Add(request.IsUserTarget ? "user_id" : "chat_id", request.TargetId)
            .Add("disable_link_preview", request.DisableLinkPreview);

        return await SendAsync<SendMessageResult>(HttpMethod.Post, "messages", query, JsonContent(body), longPoll: false, cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public Task<OperationResult> EditMessageAsync(string messageId, NewMessageBody body, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messageId);
        ArgumentNullException.ThrowIfNull(body);

        var query = new QueryBuilder().Add("message_id", messageId);
        return SendAsync<OperationResult>(HttpMethod.Put, "messages", query, JsonContent(body), longPoll: false, cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public Task<OperationResult> DeleteMessageAsync(string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        var query = new QueryBuilder().Add("message_id", messageId);
        return SendAsync<OperationResult>(HttpMethod.Delete, "messages", query, content: null, longPoll: false, cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public Task<OperationResult> AnswerCallbackAsync(string callbackId, CallbackAnswer answer, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callbackId);
        ArgumentNullException.ThrowIfNull(answer);

        var query = new QueryBuilder().Add("callback_id", callbackId);
        return SendAsync<OperationResult>(HttpMethod.Post, "answers", query, JsonContent(answer), longPoll: false, cancellationToken: cancellationToken);
    }

    // ---- transport -----------------------------------------------------------------------

    private StringContent JsonContent<T>(T payload) =>
        new(JsonSerializer.Serialize(payload, MaxJson.Options), System.Text.Encoding.UTF8, "application/json");

    private async Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string path,
        QueryBuilder? query,
        HttpContent? content,
        bool longPoll,
        int longPollTimeoutSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        var url = query is null ? path : $"{path}?{query}";
        var retry = _options.Retry;
        var attempt = 0;

        while (true)
        {
            attempt++;
            using var timeoutCts = CreateTimeoutSource(longPoll, longPollTimeoutSeconds, cancellationToken, out var linkedCts);

            HttpResponseMessage? response = null;
            Exception? transportError = null;

            try
            {
                using var requestMessage = new HttpRequestMessage(method, url);
                if (content is not null)
                {
                    // Clone per attempt: a consumed content cannot be resent.
                    requestMessage.Content = await CloneAsync(content);
                }

                response = await _httpClient.SendAsync(requestMessage, linkedCts.Token);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                if (longPoll)
                {
                    response?.Dispose();
                    throw new LongPollTimeoutException();
                }

                transportError = ex;
            }
            catch (HttpRequestException ex)
            {
                transportError = ex;
            }

            if (response is not null)
            {
                // Capture everything needed before disposing the response.
                var statusCode = response.StatusCode;
                var retryAfter = response.Headers.RetryAfter;
                var bodyText = await SafeReadBodyAsync(response, cancellationToken);
                response.Dispose();

                if ((int)statusCode is >= 200 and <= 299)
                {
                    if (TryGetBodyError(bodyText, out var bodyErrorCode, out _))
                    {
                        // HTTP 200 with success:false is a business error and is never retried.
                        throw new MaxApiException(
                            $"MAX API {method} /{path} returned a business error.",
                            statusCode, bodyErrorCode, bodyText, isTransient: false);
                    }

                    return await DeserializeAsync<TResponse>(bodyText);
                }

                var (code, _) = ParseError(bodyText);
                var transient = IsTransientStatus(statusCode);

                if (transient && attempt < retry.MaxAttempts)
                {
                    var delay = GetBackoff(retry, attempt, retryAfter);
                    LogRetry(method, path, attempt, delay, $"HTTP {(int)statusCode}", statusCode);
                    await Task.Delay(delay, cancellationToken);
                    continue;
                }

                throw new MaxApiException(
                    $"MAX API {method} /{path} failed.",
                    statusCode, code, bodyText, isTransient: transient);
            }

            // Transport-level failure (network error or request timeout).
            if (attempt < retry.MaxAttempts)
            {
                var delay = GetBackoff(retry, attempt, retryAfter: null);
                LogRetry(method, path, attempt, delay, transportError?.GetType().Name ?? "error", null);
                await Task.Delay(delay, cancellationToken);
                continue;
            }

            throw new MaxApiException(
                $"MAX API {method} /{path} failed with a network error after {attempt} attempt(s).",
                statusCode: null, errorCode: null, responseBody: null,
                isTransient: true, innerException: transportError);
        }
    }

    private CancellationTokenSource CreateTimeoutSource(bool longPoll, int longPollTimeoutSeconds, CancellationToken outer, out CancellationTokenSource linked)
    {
        var deadline = longPoll
            ? TimeSpan.FromSeconds(longPollTimeoutSeconds + Math.Max(1, _options.LongPolling.HttpSlackSeconds))
            : _options.Retry.RequestTimeout;

        var timeoutCts = new CancellationTokenSource(deadline);
        linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, outer);
        return timeoutCts;
    }

    private static async Task<HttpContent> CloneAsync(HttpContent content)
    {
        var bytes = await content.ReadAsByteArrayAsync();
        var clone = new ByteArrayContent(bytes);
        foreach (var header in content.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return clone;
    }

    private static async Task<string?> SafeReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        (int)statusCode >= 500 || statusCode == HttpStatusCode.TooManyRequests || statusCode == HttpStatusCode.ServiceUnavailable;

    private static TimeSpan GetBackoff(RetryOptions retry, int attempt, System.Net.Http.Headers.RetryConditionHeaderValue? retryAfter)
    {
        var delay = ComputeBackoff(retry, attempt);
        if (retryAfter is not null)
        {
            TimeSpan? serverHint = retryAfter.Delta
                ?? (retryAfter.Date > DateTimeOffset.UtcNow ? retryAfter.Date - DateTimeOffset.UtcNow : null);
            if (serverHint is { } hint && hint > TimeSpan.Zero && hint <= retry.MaxRetryAfter)
            {
                delay = hint;
            }
        }

        return delay > retry.MaxDelay ? retry.MaxDelay : delay;
    }

    private static TimeSpan ComputeBackoff(RetryOptions retry, int attempt)
    {
        var exponent = Math.Min(attempt - 1, 20);
        var delayMs = retry.BaseDelay.TotalMilliseconds * Math.Pow(2, exponent);
        if (delayMs > retry.MaxDelay.TotalMilliseconds)
        {
            delayMs = retry.MaxDelay.TotalMilliseconds;
        }

        if (retry.UseJitter)
        {
            delayMs *= 0.8 + (Random.Shared.NextDouble() * 0.4);
        }

        return TimeSpan.FromMilliseconds(delayMs);
    }

    private void LogRetry(HttpMethod method, string path, int attempt, TimeSpan delay, string reason, HttpStatusCode? statusCode)
    {
        _logger.LogWarning(
            "Retrying {Method} /{Path} (attempt {Attempt} failed: {Reason}{Status}); next try in {Delay}ms.",
            method.Method, path, attempt, reason,
            statusCode.HasValue ? $" HTTP {(int)statusCode}" : string.Empty,
            delay.TotalMilliseconds);
    }

    private static bool TryGetBodyError(string? bodyText, out string? code, out string? message)
    {
        code = null;
        message = null;
        if (string.IsNullOrWhiteSpace(bodyText))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(bodyText);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("success", out var success) &&
                success.ValueKind == JsonValueKind.False)
            {
                code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;
                message = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;
                return true;
            }
        }
        catch (JsonException)
        {
            // Not JSON — nothing to interpret.
        }

        return false;
    }

    private static (string? Code, string? Message) ParseError(string? bodyText)
    {
        if (string.IsNullOrWhiteSpace(bodyText))
        {
            return (null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(bodyText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, bodyText);
            }

            var code = root.TryGetProperty("code", out var c) ? c.GetString() : null;
            var message = root.TryGetProperty("message", out var m) ? m.GetString() : null;
            return (code, message);
        }
        catch (JsonException)
        {
            return (null, bodyText);
        }
    }

    private static async Task<T> DeserializeAsync<T>(string? bodyText)
    {
        if (string.IsNullOrWhiteSpace(bodyText))
        {
            return await Task.FromException<T>(new MaxApiException("Server returned an empty body."));
        }

        try
        {
            var result = JsonSerializer.Deserialize<T>(bodyText, MaxJson.Options);
            return result ?? await Task.FromException<T>(new MaxApiException("Server returned an empty JSON payload."));
        }
        catch (JsonException ex)
        {
            throw new MaxApiException("Server returned a malformed JSON payload.", responseBody: bodyText, innerException: ex);
        }
    }
}

/// <summary>Internal signal: the long polling request did not complete within deadline + slack.</summary>
internal sealed class LongPollTimeoutException : Exception;
