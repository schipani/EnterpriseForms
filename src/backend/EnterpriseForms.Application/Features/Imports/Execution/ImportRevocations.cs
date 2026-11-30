using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Execution;

/// <summary>
/// Sixth AI review M1: the rules every RevokeImport call of the business follows. A revocation names the <b>job</b> (the Authority finds the
/// job's single authorization in the organization), never the business-held <c>import_jobs.authority_import_authorization_id</c>, which a
/// BusinessDb rewrite could point at a nonexistent authorization, at another organization's, or at another live import of the same
/// organization (which would then be revoked instead). The Authority's answer must name the job and the authorization bound to it; anything
/// else is an integrity failure (<see cref="ImportErrorCodes.AuthorizationRepointed"/>), never a confirmation and never an outage.
/// </summary>
public static class ImportRevocations
{
    /// <summary>The revocation request of <paramref name="job"/> in <paramref name="organizationId"/>, by job, with a sanitized reason.</summary>
    public static AuthorityRevokeImportRequest ForJob(Guid organizationId, ImportJob job, string? reasonCode)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new AuthorityRevokeImportRequest(organizationId, null, job.ImportJobId, Reason(reasonCode));
    }

    /// <summary>
    /// The Authority's revocation must be of <paramref name="job"/> and of <paramref name="expectedAuthorizationId"/> (the authorization the
    /// caller holds as the job's: the business binding, or the one the Authority just approved for it); otherwise an integrity failure.
    /// </summary>
    public static void RequireOwn(ImportJob job, AuthorityImportRevocation revocation, Guid? expectedAuthorizationId)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(revocation);
        if (revocation.ImportJobId != job.ImportJobId || expectedAuthorizationId is not { } expected || revocation.ImportAuthorizationId != expected)
        {
            throw new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false);
        }
    }

    /// <summary>
    /// Whether an Authority refusal says that it holds no authorization of the job the caller may revoke or read (a non-retryable 403 or 404,
    /// for example <c>IMPORT_AUTHORIZATION_NOT_AVAILABLE</c>). For a job the business shows approved this is an integrity failure (the binding
    /// was rewritten), never a confirmation of a revocation and never an outage to retry.
    /// </summary>
    public static bool IsNoAuthorizationRefusal(AuthorityClientException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return !ex.Retryable && ex.HttpStatusCode is 403 or 404;
    }

    /// <summary>
    /// The Authority accepts upper-case reason codes (^[A-Z][A-Z0-9_]{0,63}$); anything else is reported as STOPPED. Sixth AI review m3:
    /// <c>COMPLETED</c> is the completion's own reason (it lets a step that meets the revocation finish the job as completed), so no other
    /// path may send it.
    /// </summary>
    public static string Reason(string? code) =>
        code is { Length: > 0 and <= 64 } && code[0] is >= 'A' and <= 'Z' && code.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_') && code != Completed ? code : Stopped;

    /// <summary>The completion's revocation reason (sent only by the completion path).</summary>
    public const string Completed = "COMPLETED";

    /// <summary>The reason sent when a job's own reason is not a valid Authority reason code.</summary>
    public const string Stopped = "STOPPED";
}

/// <summary>
/// Sixth AI review m1: a step met the revocation its job's own completing step made and completed the job from the Authority's evidence
/// (<c>ImportExecutionService</c>); it ends the step without an error. Never surfaced to a caller.
/// </summary>
public sealed class ImportCompletedByRevocationException() : Exception("the import completed from the Authority-held completion revocation");
