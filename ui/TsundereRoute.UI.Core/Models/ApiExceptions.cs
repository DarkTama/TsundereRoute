using System.Net;
using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed class ApiErrorResponse
{
    [JsonPropertyName("error")]
    public string? Error { get; init; }
}

public class ApiException : Exception
{
    public HttpStatusCode StatusCode { get; }
    public string ErrorMessage { get; }
    public string? RawBody { get; }

    public ApiException(HttpStatusCode statusCode, string errorMessage, string? rawBody = null, Exception? innerException = null)
        : base($"API error {(int)statusCode} ({statusCode}): {errorMessage}", innerException)
    {
        StatusCode = statusCode;
        ErrorMessage = errorMessage;
        RawBody = rawBody;
    }
}

public sealed class ApiUnauthorizedException : ApiException
{
    public ApiUnauthorizedException(string errorMessage = "unauthorized", string? rawBody = null)
        : base(HttpStatusCode.Unauthorized, errorMessage, rawBody)
    {
    }
}

public sealed class BackendNotRunningException : Exception
{
    public BackendNotRunningException(string message = "TsundereRoute backend is not running.", Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
