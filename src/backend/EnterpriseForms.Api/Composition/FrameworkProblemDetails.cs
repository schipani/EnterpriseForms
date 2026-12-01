using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.WebUtilities;

namespace EnterpriseForms.Api.Composition;

/// <summary>
/// C14 (OD-C14-12 B, design §3.3): stable codes for every Problem Details response the framework produces — model binding and
/// JSON errors, antiforgery failure, 401, 403, 404, 405, 413, 415, 429 and unhandled 500 — written through
/// <see cref="IProblemDetailsService"/> (status code pages, the exception handler's fallback, bodiless results).
/// <para>
/// The code goes into <c>title</c>, as for business errors (the client classifies by it); <c>detail</c> is a fixed generic
/// English diagnostic. An unhandled exception's message, type and stack trace never reach the response: the detail is the
/// fixed sentence and every extension but <c>traceId</c> and <c>correlation_id</c> is removed. Problems an endpoint authors
/// itself (a title that is not the framework's default for its status) are left as they are. Business failures are written by
/// <see cref="BusinessProblemHandler"/> and never pass through here.
/// </para>
/// </summary>
public static class FrameworkProblemDetails
{
    public const string TypeBase = "https://enterpriseforms.invalid/problems/";

    /// <summary>The code of an unhandled exception (500).</summary>
    public const string UnhandledCode = "INTERNAL_ERROR";

    /// <summary>Antiforgery failure of a form-bound endpoint (400); the same code as the session double-submit check (403).</summary>
    public const string AntiforgeryCode = "CSRF_TOKEN_INVALID";

    /// <summary>Any other 4xx status the framework produces without a body.</summary>
    public const string OtherClientErrorCode = "REQUEST_REFUSED";

    private const string CorrelationExtension = "correlation_id";
    private const string TraceExtension = "traceId";

    /// <summary>Status → (code, generic English diagnostic). The client renders the code from its catalogs.</summary>
    public static IReadOnlyDictionary<int, (string Code, string Detail)> StatusCodes { get; } = new Dictionary<int, (string, string)>
    {
        [400] = ("INVALID_REQUEST", "the request is not valid"),
        [401] = ("UNAUTHORIZED", "authentication is required"),
        [403] = ("FORBIDDEN", "the request is not permitted"),
        [404] = ("NOT_FOUND", "the resource was not found"),
        [405] = ("METHOD_NOT_ALLOWED", "the method is not allowed for this resource"),
        [406] = ("NOT_ACCEPTABLE", "the requested response format is not available"),
        [408] = ("REQUEST_TIMEOUT", "the request took too long to arrive"),
        [409] = ("CONFLICT", "the request conflicts with the current state"),
        [412] = ("PRECONDITION_FAILED", "the resource changed since it was read"),
        [413] = ("REQUEST_TOO_LARGE", "the request is larger than the service accepts"),
        [415] = ("UNSUPPORTED_MEDIA_TYPE", "the request content type is not supported"),
        [422] = ("INVALID_REQUEST", "the request is not valid"),
        [428] = ("PRECONDITION_REQUIRED", "the request must be conditional"),
        [429] = ("RATE_LIMITED", "too many requests; wait a moment and try again"),
        [500] = (UnhandledCode, "the request could not be processed"),
        [503] = ("SERVICE_UNAVAILABLE", "the service cannot process this request at the moment"),
    };

    /// <summary>Every code this mapping can produce (for the C14 coverage scan).</summary>
    public static IReadOnlyCollection<string> AllCodes { get; } =
        StatusCodes.Values.Select(v => v.Code).Append(AntiforgeryCode).Append(OtherClientErrorCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    // Default titles of ASP.NET Core's ProblemDetailsDefaults and reason phrases (both RFC 7231 and RFC 9110 wordings).
    private static readonly HashSet<string> FrameworkTitles = new(StringComparer.Ordinal)
    {
        "An error occurred while processing your request.",
        "Bad Request", "Unauthorized", "Forbidden", "Not Found", "Method Not Allowed", "Not Acceptable", "Request Timeout", "Conflict",
        "Precondition Failed", "Payload Too Large", "Content Too Large", "Request Entity Too Large", "Unsupported Media Type",
        "Unprocessable Entity", "Unprocessable Content", "Upgrade Required", "Precondition Required", "Too Many Requests",
        "Internal Server Error", "Service Unavailable",
    };

    public static void Configure(ProblemDetailsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.CustomizeProblemDetails = Customize;
    }

    /// <summary>(code, detail) for a framework response with this status.</summary>
    public static (string Code, string Detail) For(int status) =>
        StatusCodes.TryGetValue(status, out var mapped) ? mapped
        : status >= 500 ? StatusCodes[500]
        : (OtherClientErrorCode, "the request was refused");

    public static void Customize(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problem = context.ProblemDetails;
        var http = context.HttpContext;
        var status = problem.Status ?? http.Response.StatusCode;
        string code;
        string detail;
        if (context.Exception is not null)
        {
            // Unhandled exception: nothing of the exception reaches the response.
            (code, detail) = For(status >= 400 ? status : 500);
        }
        else if (problem.Title is null || FrameworkTitles.Contains(problem.Title) || string.Equals(problem.Title, ReasonPhrases.GetReasonPhrase(status), StringComparison.Ordinal))
        {
            (code, detail) = status == 400 && http.Features.Get<IAntiforgeryValidationFeature>() is { IsValid: false }
                ? (AntiforgeryCode, "the antiforgery token is missing or invalid")
                : For(status);
        }
        else
        {
            return; // authored by the endpoint (its own title); left as written
        }

        problem.Status = status;
        problem.Title = code;
        problem.Type = TypeOf(code);
        problem.Detail = detail;
        problem.Instance = null;
        foreach (var key in problem.Extensions.Keys.Where(k => !string.Equals(k, TraceExtension, StringComparison.Ordinal)).ToList())
        {
            problem.Extensions.Remove(key);
        }

        var correlation = Guid.TryParse(http.Request.Headers[BusinessAuthentication.CorrelationHeader].ToString(), out var id) ? id : Guid.CreateVersion7();
        problem.Extensions[CorrelationExtension] = correlation;
        if (!http.Response.HasStarted)
        {
            http.Response.Headers[BusinessAuthentication.CorrelationHeader] = correlation.ToString();
        }
    }

    /// <summary>The problem <c>type</c> URI of a code, as <see cref="BusinessProblemHandler"/> builds it.</summary>
    public static string TypeOf(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return TypeBase + code.ToLowerInvariant().Replace('_', '-');
    }
}
