using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.SecurityOperations.Operations;

/// <summary>
/// Phase C16 (PG-059, OD-AI-13): read-only, count-only view of the organization's durable job queues (document processing, exports,
/// imports) for Security Administrators (the Authority's <c>administer_security</c>; 403 for everyone else, with no counts). One queue
/// per request so each card refreshes on its own. No retry, cancel or quarantine action exists here: operators act only through the
/// owning features' idempotent commands, never by bypassing their authorization or preconditions. No payload, file, record id or error
/// text is read. Authority journal archive lag and projection backlog are the Authority overview sections (<c>archive</c>, <c>commands</c>).
/// </summary>
public sealed class SecurityJobQueueHandlers(IBusinessStore store, IAuthorizationAuthorityClient authority, TimeProvider clock)
{
    /// <summary>The queue path value, or 404 for anything else (no queue name is reflected).</summary>
    public static string Normalize(string? queue) =>
        queue is not null && JobQueueNames.All.Contains(queue, StringComparer.Ordinal) ? queue : throw new BusinessException("NOT_FOUND", 404, "not found");

    public async Task<JobQueueResponse> ReadAsync(RequestContext context, string queue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        queue = Normalize(queue);
        var decision = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.AdministerSecurity), cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new BusinessException("SECURITY_ADMINISTRATION_FORBIDDEN", 403, "job and queue operations are available to Security Administrators");
        }

        List<JobQueueTally> tallies;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            tallies = await scope.GetJobQueueTalliesAsync(context.OrganizationId, queue, cancellationToken).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        var states = tallies.OrderBy(t => t.JobStateName, StringComparer.Ordinal)
            .Select(t => new JobQueueStateResponse(t.JobStateName, t.JobCount, t.OldestCreatedOn, Math.Max(0L, (long)Math.Floor((now - t.OldestCreatedOn).TotalSeconds)), t.RetriedJobCount))
            .ToList();
        return new JobQueueResponse(queue, states, states.Sum(s => s.JobCount), now);
    }
}
