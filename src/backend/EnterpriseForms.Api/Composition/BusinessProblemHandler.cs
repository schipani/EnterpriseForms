using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace EnterpriseForms.Api.Composition;

/// <summary>
/// RFC 9457 Problem Details with stable, non-leaking error codes (PB-06). Authority failures surface as fail-closed 503/403/423, never as allow.
/// C14: a business failure's <see cref="BusinessException.Reason"/> adds the <c>reason</c> and <c>reason_parameters</c> extensions;
/// framework-produced problems and unhandled exceptions are coded by <see cref="FrameworkProblemDetails"/>.
/// </summary>
public sealed class BusinessProblemHandler : IExceptionHandler
{
    /// <summary>C14: problem extension carrying the stable reason sub-code.</summary>
    public const string ReasonExtension = "reason";

    /// <summary>C14: problem extension carrying the reason's typed safe parameters (name → string, integer or boolean).</summary>
    public const string ReasonParametersExtension = "reason_parameters";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);
        var correlation = Guid.TryParse(httpContext.Request.Headers[BusinessAuthentication.CorrelationHeader].ToString(), out var id) ? id : Guid.CreateVersion7();
        await RecordDecryptionFailureAsync(httpContext, exception, correlation).ConfigureAwait(false);
        ProblemDetails problem;
        switch (exception)
        {
            case Application.Features.Search.FieldSearch.SearchException ex:
                // ADR-PB-004 typed search failure: retry guidance and the reason, never a predicate value or field existence.
                problem = Build(ex.HttpStatusCode, ex.ErrorCode, ex.Message);
                AddReason(problem, ex.Reason);
                problem.Extensions["retryable"] = ex.Retryable;
                if (ex.UnavailableReason is not null)
                {
                    problem.Extensions["unavailable_reason"] = ex.UnavailableReason;
                }

                if (ex.LimitKind is not null)
                {
                    problem.Extensions["limit_kind"] = ex.LimitKind;
                }

                break;
            case BusinessException ex:
                problem = Build(ex.HttpStatusCode, ex.ErrorCode, ex.Message);
                AddReason(problem, ex.Reason);
                if (ex.FieldKeys.Count > 0)
                {
                    // Field keys of the caller's own submission (never values): lets the form mark the exact fields (C-31).
                    problem.Extensions["field_keys"] = ex.FieldKeys;
                }

                if (ex is Application.Features.FormRecords.Values.OptionUnavailableException unavailable)
                {
                    // OPT-4G1 (C-222), CLAUDE.md §4G: field path, historical option id and reason for each stored selection that is no
                    // longer available. Built only for fields in the caller's effective editable scope, which the caller can read.
                    // Phase C14b (m2): `reason` stays literally ORGANIZATION_OPTION_DISABLED; the additive `cause` says why
                    // (DISABLED_BY_ORGANIZATION, DESIGNER_DEACTIVATED or INCOMPATIBLE_WITH_PARENT).
                    problem.Extensions["unavailable_options"] = unavailable.UnavailableOptions
                        .Select(o => new Dictionary<string, string>(StringComparer.Ordinal) { ["field_key"] = o.FieldPath, ["field_option_id"] = o.FieldOptionId.ToString("D"), ["reason"] = unavailable.ErrorCode, ["cause"] = o.Cause })
                        .ToList();
                }

                if (Application.Features.FormRecords.Values.CatalogPolicyCodes.IsRetryable(ex.ErrorCode))
                {
                    // Phase C14b (OD-C14b-4 A, §3.7): a catalogue head the write validated against advanced or is still being applied:
                    // nothing was committed; the client revalidates and retries.
                    problem.Extensions["retryable"] = true;
                }

                break;
            case AuthorityClientException ex when EnvelopeCapabilityRefusal.Is(ex):
                // E3-M2f-2 (CAP-E3): a service-unavailable condition without the Authority's code or detail; not retryable.
                problem = Build(StatusCodes.Status503ServiceUnavailable, "SERVICE_UNAVAILABLE", "the service cannot process this request at the moment");
                problem.Extensions["retryable"] = false;
                break;
            case AuthorityClientException ex when RecordChallengeDenial.IsChallengeRequired(ex):
                // Phase C15: the Authority's content gate refused because the record is locked; always the 403 the client unlocks from,
                // whatever status a content route of the Authority used (the single business mapping of this denial).
                // Phase C15 outstanding (OD-AI-2): a required passphrase nobody set up yet is its own 403 code (unlocking cannot help).
                problem = ex.ErrorCode == RecordChallengeErrorCodes.SetupRequired
                    ? Build(StatusCodes.Status403Forbidden, RecordChallengeErrorCodes.SetupRequired, "this record must be protected by a passphrase that its owner has not set up yet")
                    : Build(StatusCodes.Status403Forbidden, RecordChallengeErrorCodes.Required, "this record is protected by an access challenge; unlock it to continue");
                problem.Extensions["retryable"] = false;
                break;
            case AuthorityClientException ex when ex.ErrorCode == OrganizationOffboardingErrorCodes.WriteFrozen:
                // C17 (PB13-20): the Authority's organization write fence refused a content or security change of an organization being
                // offboarded; one fixed answer on every write path (never retryable: the fence is only released if the case is cancelled).
                problem = Build(StatusCodes.Status423Locked, OrganizationOffboardingErrorCodes.WriteFrozen, "the organization is being offboarded; no changes are accepted");
                problem.Extensions["retryable"] = false;
                break;
            case AuthorityClientException ex:
                // A refusal passes the Authority's code and its authored detail through; an unavailable Authority (5xx) gets a
                // fixed detail, because the client's own message may carry transport exception text (C14 §3.3).
                problem = Build(ex.HttpStatusCode, ex.ErrorCode, ex.HttpStatusCode >= 500 ? "the authorization authority is unavailable; try again shortly" : ex.Message);
                problem.Extensions["retryable"] = ex.Retryable;
                // C-235: the refusal's typed fields as its C14 reason (the owned-record count of OWNS_RECORDS; the not-ready reason of
                // AUTHORITY_NOT_READY). Never from the detail text; the 5xx detail above stays fixed.
                var answeredOn = DateTimeOffset.UtcNow;
                AddReason(problem, AuthorityRefusalReasons.For(ex, answeredOn));
                if (ex.HttpStatusCode == StatusCodes.Status429TooManyRequests)
                {
                    // Phase C15: a lockout says when to try again: Retry-After for HTTP clients, and the reason parameter lockedOutUntil
                    // (ISO 8601 UTC) for the web client (the Authority's time, else the documented 15-minute challenge lockout).
                    var until = ex.LockedOutUntil ?? answeredOn.Add(ex.ErrorCode == RecordChallengeErrorCodes.Locked ? RecordChallengeLockout.DefaultDuration : TimeSpan.FromMinutes(1));
                    var seconds = Math.Max(1L, (long)Math.Ceiling((until - answeredOn).TotalSeconds));
                    httpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    problem.Extensions["retry_after_seconds"] = seconds;
                }

                break;
            case PendingCommandException ex:
                problem = Build(StatusCodes.Status202Accepted, "COMMAND_PENDING", "security command committed but not yet effective; poll the command");
                problem.Extensions["command_id"] = ex.Outcome.CommandId;
                problem.Extensions["command_status"] = ex.Outcome.CommandStatus;
                break;
            case Application.Features.Documents.Ports.EncryptionUnavailableException:
                // Fail closed, generic: no key material, provider detail or value reaches the client.
                problem = Build(StatusCodes.Status503ServiceUnavailable, "ENCRYPTION_UNAVAILABLE", "encryption keys are unavailable; protected values cannot be written or read right now");
                break;
            case System.Security.Cryptography.CryptographicException:
                problem = Build(StatusCodes.Status423Locked, "FIELD_DECRYPTION_FAILED", "a protected value failed authenticated decryption; nothing was released");
                break;
            case Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException:
            case BadHttpRequestException when httpContext.Features.Get<Microsoft.AspNetCore.Antiforgery.IAntiforgeryValidationFeature>() is { IsValid: false }:
                // C14: antiforgery failure of a form-bound endpoint (the session double-submit check answers 403 with the same code).
                problem = Build(StatusCodes.Status400BadRequest, FrameworkProblemDetails.AntiforgeryCode, "the antiforgery token is missing or invalid");
                break;
            case BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge or StatusCodes.Status415UnsupportedMediaType } ex:
                // C14: the server's size and media-type refusals keep their status and get the framework codes.
                var (code, detail) = FrameworkProblemDetails.For(ex.StatusCode);
                problem = Build(ex.StatusCode, code, detail);
                break;
            case BadHttpRequestException:
            case System.Text.Json.JsonException:
                problem = Build(StatusCodes.Status422UnprocessableEntity, "INVALID_REQUEST", "request body invalid");
                break;
            case Npgsql.NpgsqlException:
            case Microsoft.EntityFrameworkCore.DbUpdateException:
                problem = Build(StatusCodes.Status503ServiceUnavailable, "STORE_UNAVAILABLE", "business store unavailable");
                break;
            default:
                // Unhandled: the framework logs it and writes a 500 through the problem details service, where
                // FrameworkProblemDetails gives it the INTERNAL_ERROR code and a fixed detail (never the exception's text).
                return false;
        }

        problem.Extensions["correlation_id"] = correlation;
        httpContext.Response.StatusCode = problem.Status ?? 500;
        httpContext.Response.Headers[BusinessAuthentication.CorrelationHeader] = correlation.ToString();
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken: cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// E0-4: a field-value or document decryption failure that reached the API boundary (directly, or carried onto a typed
    /// refusal) is recorded once as a Security audit event. The response below is unchanged; recording never throws.
    /// </summary>
    private static async Task RecordDecryptionFailureAsync(HttpContext httpContext, Exception exception, Guid correlation)
    {
        if (Application.Features.FormRecords.Encryption.DecryptionFailure.Find(exception) is null
            || httpContext.RequestServices?.GetService(typeof(Application.Features.Audit.IDecryptionFailureRecorder)) is not Application.Features.Audit.IDecryptionFailureRecorder recorder)
        {
            return;
        }

        RequestContext context;
        try
        {
            context = BusinessAuthentication.RequireContext(httpContext) with { CorrelationId = correlation };
        }
        catch (BusinessException)
        {
            return; // decryption happens only for authenticated requests; without a context there is no tenant to record under
        }

        await recorder.RecordOnceAsync(context, exception).ConfigureAwait(false);
    }

    private static ProblemDetails Build(int status, string code, string detail) => new()
    {
        Status = status,
        Title = code,
        Type = FrameworkProblemDetails.TypeOf(code),
        Detail = detail,
    };

    /// <summary>C14 (OD-C14-12 B): the stable sub-code and its typed safe parameters, as additive extensions.</summary>
    private static void AddReason(ProblemDetails problem, ErrorReason? reason)
    {
        if (reason is null)
        {
            return;
        }

        problem.Extensions[ReasonExtension] = reason.ReasonCode;
        if (reason.Parameters.Count > 0)
        {
            problem.Extensions[ReasonParametersExtension] = reason.ToExtensionValue();
        }
    }
}
