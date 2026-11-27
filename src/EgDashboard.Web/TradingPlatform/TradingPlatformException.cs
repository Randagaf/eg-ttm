using System.Net;

namespace EgDashboard.Web.TradingPlatform;

public sealed class TradingPlatformException : Exception
{
    public TradingPlatformException(
        HttpStatusCode statusCode,
        string message,
        string? errorCode = null,
        string? requestId = null,
        IReadOnlyList<TradingPlatformErrorDetail>? details = null,
        Exception? innerException = null,
        string? retryAfter = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        RequestId = requestId;
        Details = details;
        RetryAfter = retryAfter;
    }

    public HttpStatusCode StatusCode { get; }

    public string? ErrorCode { get; }

    public string? RequestId { get; }

    public IReadOnlyList<TradingPlatformErrorDetail>? Details { get; }

    public string? RetryAfter { get; }
}
