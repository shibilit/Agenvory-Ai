namespace Agenvory.Application.Exceptions;

/// <summary>
/// A model call failed at the transport or API level. A refusal is NOT one of these:
/// the API answers a refusal with a normal response, surfaced as
/// <see cref="Interfaces.AIResponse.IsRefusal"/>.
/// </summary>
public sealed class AIProviderException : Exception
{
    public AIProviderException(
        string message,
        bool isRetryable,
        int? statusCode = null,
        string? errorType = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        IsRetryable = isRetryable;
        StatusCode = statusCode;
        ErrorType = errorType;
    }

    /// <summary>
    /// True for rate limits, overloads, 5xx and network faults — the orchestrator may
    /// retry the step. False for bad requests, auth failures and unknown models, where
    /// retrying the identical call cannot help.
    /// </summary>
    public bool IsRetryable { get; }

    public int? StatusCode { get; }

    /// <summary>The API's own error type, e.g. <c>rate_limit_error</c>.</summary>
    public string? ErrorType { get; }
}
