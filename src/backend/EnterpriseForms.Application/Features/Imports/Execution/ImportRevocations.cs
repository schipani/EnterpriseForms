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
    /// <summary>
    /// The revocation request of <paramref name="job"/> in <paramref name="organizationId"/>, by job, with <paramref name="reasonCode"/>: one of
    /// this class's fixed code-path reasons (C-226, C13 R10), never a value read from BusinessDb. Any other value is a programming error.
    /// </summary>
    public static AuthorityRevokeImportRequest ForJob(Guid organizationId, ImportJob job, string reasonCode)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (reasonCode is not (Cancelled or Completed or ApprovalNotBound or Stopped or Expired))
        {
            throw new ArgumentOutOfRangeException(nameof(reasonCode), reasonCode, "not a fixed import revocation reason");
        }

        return new AuthorityRevokeImportRequest(organizationId, null, job.ImportJobId, reasonCode);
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
    /// Whether an Authority refusal is the Authority's own "no authorization of this job" answer: exactly
    /// <see cref="AuthorityImportErrorCodes.AuthorizationNotAvailable"/> (its <c>AuthorizationNotFound</c>, 404). Seventh AI review F1: no
    /// other refusal qualifies, in particular not 403 <c>ACTOR_NOT_BOUND</c> (the importer's identity binding is disabled) nor the client's
    /// unbodied <c>FORBIDDEN</c>/<c>NOT_FOUND</c> (a proxy or workload misconfiguration): those leave the revocation unconfirmed and are
    /// retried. Only the sweeper's workload revocation and evidence read (by job, which needs no identity binding) treat it as an integrity
    /// failure of a job the business shows approved; a user's call may also get it when the user is not the requester, so user paths treat
    /// every refusal as "not confirmed" and leave the decision to the sweeper.
    /// </summary>
    public static bool IsNoAuthorizationRefusal(AuthorityClientException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex.ErrorCode == AuthorityImportErrorCodes.AuthorizationNotAvailable;
    }

    /// <summary>
    /// Seventh AI review F6: whether the job may hold an Authority import authorization, so that every revocation path must revoke it (by job,
    /// which does not need the business-held id): it has a bound authorization id, an approval time, or a state only an approval leads to. A
    /// BusinessDb rewrite that clears the id alone no longer makes the paths skip the revocation.
    /// </summary>
    public static bool MayHoldAuthorization(ImportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.AuthorityImportAuthorizationId is not null || job.ApprovedOn is not null || ImportJobStates.IsExecutable(job.ImportJobState);
    }

    /// <summary>
    /// Seventh AI review F5: whether a revocation answer says the authorization had already been revoked by the job's own completing step
    /// (the Authority keeps the first reason): the job's records are all committed and it is to end as completed.
    /// </summary>
    public static bool RevokedByCompletion(AuthorityImportRevocation revocation)
    {
        ArgumentNullException.ThrowIfNull(revocation);
        return revocation.AlreadyRevoked && revocation.ReasonCode == Completed;
    }

    // C-226 (C13 R10): the fixed revocation reasons, one per trusted code path. The Authority accepts only the reasons permitted for the revoker
    // (the user's own calls: Cancelled, Completed, ApprovalNotBound, Stopped; the sweeper's workload calls: Expired, Stopped) and records
    // Expired and ApprovalNotBound only when its own facts support them. No reason is ever derived from a BusinessDb value (the job's state
    // reason stays non-authoritative presentation metadata). Sixth AI review m3: Completed is the completion's own reason (it lets a step that
    // meets the revocation finish the job as completed), so no other path sends it.

    /// <summary>The importer's cancel request.</summary>
    public const string Cancelled = "CANCELLED";

    /// <summary>The completion's revocation reason (sent only by the completion path).</summary>
    public const string Completed = "COMPLETED";

    /// <summary>An approval the business refused to bind (integrity failure at approval or a stale dry run).</summary>
    public const string ApprovalNotBound = "APPROVAL_NOT_BOUND";

    /// <summary>Every stop before completion (a step's failure, quarantine or stale stop; the sweeper's reconciliation of an ended job).</summary>
    public const string Stopped = "STOPPED";

    /// <summary>The sweeper's expiry path.</summary>
    public const string Expired = "EXPIRED";
}

/// <summary>
/// Sixth AI review m1: a step met the revocation its job's own completing step made and completed the job from the Authority's evidence
/// (<c>ImportExecutionService</c>); it ends the step without an error. Never surfaced to a caller.
/// </summary>
public sealed class ImportCompletedByRevocationException() : Exception("the import completed from the Authority-held completion revocation");
