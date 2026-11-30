using System.Net;

namespace MaxBotKit;

/// <summary>
/// Thrown when the MAX Bot API returns an error (HTTP 4xx/5xx or a body-level
/// <c>success = false</c> response), including machine-readable error codes such as
/// <c>not.found</c> or <c>chat.denied</c>.
/// </summary>
public class MaxApiException : Exception
{
    /// <summary>HTTP status code of the response, when available.</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>Machine-readable error code from the API body (<c>code</c> field), when available.</summary>
    public string? ErrorCode { get; }

    /// <summary>Raw response body for diagnostics.</summary>
    public string? ResponseBody { get; }

    /// <summary><c>true</c> when the failure is transient and retrying may succeed.</summary>
    public bool IsTransient { get; }

    /// <summary>Creates the exception.</summary>
    public MaxApiException(
        string message,
        HttpStatusCode? statusCode = null,
        string? errorCode = null,
        string? responseBody = null,
        bool isTransient = false,
        Exception? innerException = null)
        : base(BuildMessage(message, statusCode, errorCode), innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        ResponseBody = responseBody;
        IsTransient = isTransient;
    }

    private static string BuildMessage(string message, HttpStatusCode? statusCode, string? errorCode)
    {
        var parts = new List<string> { message };
        if (statusCode.HasValue)
        {
            parts.Add($"HTTP {(int)statusCode}");
        }

        if (!string.IsNullOrEmpty(errorCode))
        {
            parts.Add($"code: {errorCode}");
        }

        return string.Join(" | ", parts);
    }
}

/// <summary>Thrown when the MaxBotKit configuration is missing or invalid.</summary>
public sealed class MaxBotConfigurationException : Exception
{
    /// <summary>Creates the exception with a human-readable remediation message.</summary>
    public MaxBotConfigurationException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
