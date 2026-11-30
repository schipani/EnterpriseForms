using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace EnterpriseForms.Api.Composition;

/// <summary>RFC 9457 Problem Details with stable, non-leaking error codes (PB-06). Authority failures surface as fail-closed 503/403/423, never as allow.</summary>
public sealed class BusinessProblemHandler : IExceptionHandler
{
    private const string TypeBase = "https://enterpriseforms.invalid/problems/";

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
                if (ex.FieldKeys.Count > 0)
                {
                    // Field keys of the caller's own submission (never values): lets the form mark the exact fields (C-31).
                    problem.Extensions["field_keys"] = ex.FieldKeys;
                }

                if (ex is Application.Features.FormRecords.Values.OptionUnavailableException unavailable)
                {
                    // OPT-4G1 (C-222), CLAUDE.md §4G: field path, historical option id and reason for each stored selection that is no
                    // longer available. Built only for fields in the caller's effective editable scope, which the caller can read.
                    problem.Extensions["unavailable_options"] = unavailable.UnavailableOptions
                        .Select(o => new Dictionary<string, string>(StringComparer.Ordinal) { ["field_key"] = o.FieldPath, ["field_option_id"] = o.FieldOptionId.ToString("D"), ["reason"] = unavailable.ErrorCode })
                        .ToList();
                }

                break;
            case AuthorityClientException ex when EnvelopeCapabilityRefusal.Is(ex):
                // E3-M2f-2 (CAP-E3): a service-unavailable condition without the Authority's code or detail; not retryable.
                problem = Build(StatusCodes.Status503ServiceUnavailable, "SERVICE_UNAVAILABLE", "the service cannot process this request at the moment");
                problem.Extensions["retryable"] = false;
                break;
            case AuthorityClientException ex:
                problem = Build(ex.HttpStatusCode, ex.ErrorCode, ex.Message);
                problem.Extensions["retryable"] = ex.Retryable;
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
            case BadHttpRequestException:
            case System.Text.Json.JsonException:
                problem = Build(StatusCodes.Status422UnprocessableEntity, "INVALID_REQUEST", "request body invalid");
                break;
            case Npgsql.NpgsqlException:
            case Microsoft.EntityFrameworkCore.DbUpdateException:
                problem = Build(StatusCodes.Status503ServiceUnavailable, "STORE_UNAVAILABLE", "business store unavailable");
                break;
            default:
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
        Type = TypeBase + code.ToLowerInvariant().Replace('_', '-'),
        Detail = detail,
    };
}
