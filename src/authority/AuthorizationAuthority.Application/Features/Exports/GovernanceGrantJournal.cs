using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.PlatformOperators;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// C17 review C17-M1: every data-governance grant transition is also a platform-journal event carrying the grant row, so the archived
/// events replay it after an AuthorityDb restore (an executed or revoked grant can never return to Approved). Call inside the transition's
/// transaction, after the organization lock (lock order: organization row, platform journal head) and before any change is staged; a
/// platform journal behind the archive refuses the transition (fail closed).
/// </summary>
internal static class GovernanceGrantJournal
{
    public static async Task<PlatformJournalHead?> LockAsync(IAuthorityScope scope, PlatformJournal? journal, TimeProvider clock, Guid correlationId, CancellationToken cancellationToken)
    {
        if (journal is null)
        {
            return null; // composed without the platform journal (unit fixtures of unrelated features)
        }

        var head = await PlatformJournal.LockHeadAsync(scope, clock, cancellationToken).ConfigureAwait(false);
        await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
        return head;
    }

    public static void Append(IAuthorityScope scope, PlatformJournalHead? head, DataGovernanceGrant grant, string kind, Guid correlationId, DateTimeOffset now)
    {
        if (head is null)
        {
            return;
        }

        PlatformJournal.Append(scope, head, kind, new
        {
            data_governance_grant_id = grant.DataGovernanceGrantId,
            organization_id = grant.OrganizationId,
            grant_status = grant.GrantStatusName,
            grant_revision = grant.GrantRevision,
            correlation_id = correlationId,
        }, PlatformStateDelta.Governance([grant]), now);
    }
}
