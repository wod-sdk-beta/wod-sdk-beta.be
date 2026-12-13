using WoD.Sdk.Beta.Be.Foundation.Errors;

namespace WoD.Sdk.Beta.Be.Web.ProblemDetails;

/// <summary>Holds the one vocabulary of problem <c>code</c> values: the <see cref="AppErrorType"/> names plus the transport codes no error type owns.</summary>
public static class ProblemCodes
{
    /// <summary>The code of a 405 answer; no <see cref="AppErrorType"/> owns that status.</summary>
    public const string MethodNotAllowed = "MethodNotAllowed";

    /// <summary>The code of a 410 answer; the name of <see cref="AppErrorType.Gone"/>.</summary>
    public const string Gone = nameof(AppErrorType.Gone);

    /// <summary>The code of a 413 answer; the name of <see cref="AppErrorType.PayloadTooLarge"/>.</summary>
    public const string PayloadTooLarge = nameof(AppErrorType.PayloadTooLarge);

    /// <summary>The code of a 415 answer; the name of <see cref="AppErrorType.UnsupportedMediaType"/>.</summary>
    public const string UnsupportedMediaType = nameof(AppErrorType.UnsupportedMediaType);

    /// <summary>The code of any other client-error status no <see cref="AppErrorType"/> owns.</summary>
    public const string HttpError = "HttpError";

    /// <summary>The code of the 400 answer to a cookie-bearing request that lacks a valid antiforgery token; written by the SPA antiforgery middleware, which no <see cref="AppErrorType"/> owns.</summary>
    public const string AntiforgeryValidationFailed = "AntiforgeryValidationFailed";

    /// <summary>Gets every code a problem can carry: the <see cref="AppErrorType"/> names and the transport codes.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(
        [.. Enum.GetNames<AppErrorType>(), MethodNotAllowed, Gone, PayloadTooLarge, UnsupportedMediaType, HttpError, AntiforgeryValidationFailed],
        StringComparer.Ordinal);

    /// <summary>Returns the code of a status the framework answered without an application error: the name of the <see cref="AppErrorType"/> that owns it, else a transport code.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <remarks>Statuses several error types share answer with the general one (<c>Unauthorized</c>, <c>NotFound</c>, <c>OperationTimeout</c>, <c>Unexpected</c>).</remarks>
    public static string ForStatus(int status) => status switch
    {
        400 => nameof(AppErrorType.Validation),
        401 => nameof(AppErrorType.Unauthorized),
        402 => nameof(AppErrorType.PaymentRequired),
        403 => nameof(AppErrorType.Forbidden),
        404 => nameof(AppErrorType.NotFound),
        405 => MethodNotAllowed,
        409 => nameof(AppErrorType.Conflict),
        410 => Gone,
        413 => PayloadTooLarge,
        415 => UnsupportedMediaType,
        422 => nameof(AppErrorType.BusinessRule),
        429 => nameof(AppErrorType.TooManyRequests),
        499 => nameof(AppErrorType.Canceled),
        502 => nameof(AppErrorType.ExternalRejected),
        503 => nameof(AppErrorType.ExternalUnavailable),
        504 => nameof(AppErrorType.OperationTimeout),
        >= 500 => nameof(AppErrorType.Unexpected),
        _ => HttpError,
    };
}
