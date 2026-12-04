using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Retention;

namespace AuthorizationAuthority.Application.Features.Retention;

/// <summary>
/// Phase C16 (OD-AI-9, G16, DR-C7-4): the Authority side of the retention purge workflow.
/// <list type="bullet">
/// <item><b>Two-person rule</b>: a user with <c>manage_configuration</c> (Organization Owner) or <c>administer_security</c> (Security
/// Administrator) proposes; a <i>different</i> such user approves with step-up (also a database CHECK). Reject needs the same permission;
/// only the proposer withdraws. A Proposed authorization expires undecided after <see cref="AuthorizationLifetime"/>; an Approved one can
/// start dispositions only until the same deadline.</item>
/// <item><b>Dispositions</b> (business workload only, the retention worker): <c>PurgeRecordContent</c> marks the record's head purged,
/// deletes its search index entry and journals <c>RecordContentPurged</c> on the content stream; <c>DisposeFieldHistory</c> records that the
/// field's values of every accepted revision before the current head may be absent and journals <c>RecordFieldHistoryDisposed</c>. Both
/// are idempotent and never touch manifests, leaves or the journal (immutable evidence is never purged). A quarantined record is refused
/// (manual review). Verification afterwards reports <c>RECORD_PURGED</c> or the disposed items, never an integrity failure.</item>
/// </list>
/// <item><b>Organization offboarding</b> (C17 integration, OD-AI-17): an offboarding case of the same organization whose AuthorizeDisposition
/// stage two distinct platform operators completed (state Revoked, disposition authorized, not yet reported, the case holding the write
/// fence) is accepted as the Approved <c>OrganizationOffboarding</c> authorization under the case id; the two-operator ceremony is the
/// two-person rule. It is materialized as an authorization row on its first disposition (the disposition rows reference it): proposed by the
/// requesting Organization Owner, decided by the platform operator who completed the stage. It is valid only while the case awaits its
/// disposition report (no time expiry, no other basis), and an ordinary proposal can never take a case id. While the organization is
/// frozen only that authorization disposes content, and no purge is proposed or decided.</item>
/// Legal holds and the selection of eligible items are business-held: they protect against application-level purge; a business DBA can
/// destroy business rows regardless (PRIVILEGED_POSTGRESQL_ACCESS.md §1), which the Authority detects as before.
/// </summary>
public sealed partial class RetentionPurgeService(IAuthorityStore store, PermissionCheckService permissions, HumanCommandStepUpGate stepUp, ContentRevisionCoordinator revisions, TimeProvider clock)
{
    public static readonly TimeSpan AuthorizationLifetime = TimeSpan.FromDays(30);

    public const string RecordContentPurgedKind = "RecordContentPurged";
    public const string RecordFieldHistoryDisposedKind = "RecordFieldHistoryDisposed";

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex DigestHex();

    public async Task<RetentionPurgeAuthorizationState> ProposeAsync(VerifiedActor actor, ProposeRetentionPurgeRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        if (request.RetentionPurgeAuthorizationId == Guid.Empty || request.DispositionBasis is not (RetentionDispositionBasisNames.RetentionPolicy or RetentionDispositionBasisNames.OrganizationOffboarding)
            || request.AuthorizationScopeDigestHex is null || !DigestHex().IsMatch(request.AuthorizationScopeDigestHex))
        {
            throw AuthorityException.Invalid("retention_purge_authorization_id, disposition_basis (RetentionPolicy|OrganizationOffboarding) and a lower-case SHA-256 authorization_scope_digest_hex are required");
        }

        await RequirePermissionAsync(actor, request.OrganizationId, correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        OrganizationOffboarding.OrganizationWriteFence.Require(state); // C17: no purge is proposed in a frozen organization
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        if (await scope.OrganizationOffboarding.FindCaseAsync(request.RetentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw Conflict("a different purge authorization exists under this id"); // an offboarding case id is never an ordinary proposal
        }

        var existing = await scope.Retention.FindAuthorizationAsync(state.OrganizationId, request.RetentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            // Replay of the same proposal returns its current state; anything else under the same id is a conflict.
            if (existing.ProposedByAuthorityUserId == bound.AuthorityUserId && existing.AuthorizationScopeDigestHex == request.AuthorizationScopeDigestHex && existing.DispositionBasisName == request.DispositionBasis)
            {
                return ToState(existing);
            }

            throw Conflict("a different purge authorization exists under this id");
        }

        var now = clock.GetUtcNow();
        var authorization = new RetentionPurgeAuthorization
        {
            RetentionPurgeAuthorizationId = request.RetentionPurgeAuthorizationId,
            OrganizationId = state.OrganizationId,
            DispositionBasisName = request.DispositionBasis,
            AuthorizationStatusName = RetentionPurgeAuthorizationStates.Proposed,
            AuthorizationScopeDigestHex = request.AuthorizationScopeDigestHex,
            ProposedByAuthorityUserId = bound.AuthorityUserId,
            AuthorizationProposedOn = now,
            AuthorizationExpiresOn = now.Add(AuthorizationLifetime),
            AuthorizationModifiedOn = now,
        };
        scope.Retention.AddAuthorization(authorization);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(authorization);
    }

    public async Task<RetentionPurgeAuthorizationState> DecideAsync(VerifiedActor actor, Guid retentionPurgeAuthorizationId, DecideRetentionPurgeRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Decision is not (RetentionPurgeDecisions.Approve or RetentionPurgeDecisions.Reject))
        {
            throw AuthorityException.Invalid("decision must be Approve or Reject");
        }

        await RequirePermissionAsync(actor, request.OrganizationId, correlationId, cancellationToken).ConfigureAwait(false);
        if (request.Decision == RetentionPurgeDecisions.Approve)
        {
            stepUp.RequireStepUp(request.StepUpEvidence);
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        OrganizationOffboarding.OrganizationWriteFence.Require(state); // C17: no purge is decided in a frozen organization
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var authorization = await scope.Retention.FindAuthorizationAsync(state.OrganizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false)
                            ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        if (authorization.ProposedByAuthorityUserId == bound.AuthorityUserId)
        {
            throw new AuthorityException(RetentionErrorCodes.SelfApprovalRefused, 403, false, "the proposer cannot decide their own purge proposal");
        }

        var target = request.Decision == RetentionPurgeDecisions.Approve ? RetentionPurgeAuthorizationStates.Approved : RetentionPurgeAuthorizationStates.Rejected;
        if (authorization.AuthorizationStatusName == target && authorization.DecidedByAuthorityUserId == bound.AuthorityUserId)
        {
            return ToState(authorization); // replay of the same decision
        }

        var now = clock.GetUtcNow();
        if (authorization.AuthorizationStatusName != RetentionPurgeAuthorizationStates.Proposed || authorization.AuthorizationExpiresOn <= now)
        {
            throw Conflict("the purge authorization is not awaiting a decision");
        }

        authorization.AuthorizationStatusName = target;
        authorization.DecidedByAuthorityUserId = bound.AuthorityUserId;
        authorization.AuthorizationDecidedOn = now;
        authorization.AuthorizationModifiedOn = now;
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(authorization);
    }

    public async Task<RetentionPurgeAuthorizationState> WithdrawAsync(VerifiedActor actor, Guid retentionPurgeAuthorizationId, WithdrawRetentionPurgeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var authorization = await scope.Retention.FindAuthorizationAsync(state.OrganizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.ProposedByAuthorityUserId != bound.AuthorityUserId)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (authorization.AuthorizationStatusName == RetentionPurgeAuthorizationStates.Withdrawn)
        {
            return ToState(authorization);
        }

        if (authorization.AuthorizationStatusName != RetentionPurgeAuthorizationStates.Proposed)
        {
            throw Conflict("only a proposed purge can be withdrawn");
        }

        var now = clock.GetUtcNow();
        authorization.AuthorizationStatusName = RetentionPurgeAuthorizationStates.Withdrawn;
        authorization.AuthorizationDecidedOn = now;
        authorization.AuthorizationModifiedOn = now;
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(authorization);
    }

    /// <summary>Workload read of an authorization (the worker checks it before a run).</summary>
    public async Task<RetentionPurgeAuthorizationState> GetAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var authorization = await scope.Retention.FindAuthorizationAsync(organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false)
                            ?? await OffboardingAuthorizationAsync(scope, organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false)
                            ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        return ToState(authorization);
    }

    public async Task<PurgeRecordContentResult> PurgeRecordContentAsync(Guid retentionPurgeAuthorizationId, PurgeRecordContentRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var (authorization, head) = await RequireDisposableAsync(scope, state, retentionPurgeAuthorizationId, request.FormRecordId, cancellationToken).ConfigureAwait(false);
        if (head.ContentHeadPurgedOn is { } purgedOn)
        {
            return new PurgeRecordContentResult(request.FormRecordId, true, head.CommittedContentRevision, purgedOn);
        }

        var now = clock.GetUtcNow();
        head.ContentHeadPurgedOn = now;
        head.ContentHeadModifiedOn = now;
        scope.Retention.AddDisposition(new RecordContentDisposition
        {
            RecordContentDispositionId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            FormRecordId = request.FormRecordId,
            DispositionKindName = RecordContentDispositionKinds.RecordPurged,
            DisposedBeforeContentRevision = head.CommittedContentRevision + 1,
            RetentionPurgeAuthorizationId = authorization.RetentionPurgeAuthorizationId,
            ContentDisposedOn = now,
        });
        await revisions.AdvanceForRecordPurgeAsync(scope, state, request.FormRecordId, cancellationToken).ConfigureAwait(false);
        var body = new RecordContentPurgedBody(request.FormRecordId, head.CommittedContentRevision, head.CommittedOperationId, authorization.RetentionPurgeAuthorizationId,
            authorization.DispositionBasisName, authorization.ProposedByAuthorityUserId, authorization.DecidedByAuthorityUserId, now, correlationId);
        scope.AddJournalEntry(JournalChain.Append(state, JournalStreamNames.Content, state.ContentIntegrityRevision, RecordContentPurgedKind, body, null, head.CommittedOperationId, clock));
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PurgeRecordContentResult(request.FormRecordId, false, head.CommittedContentRevision, now);
    }

    public async Task<DisposeFieldHistoryResult> DisposeFieldHistoryAsync(Guid retentionPurgeAuthorizationId, DisposeFieldHistoryRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FieldDefinitionId == Guid.Empty)
        {
            throw AuthorityException.Invalid("field_definition_id is required");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var (authorization, head) = await RequireDisposableAsync(scope, state, retentionPurgeAuthorizationId, request.FormRecordId, cancellationToken).ConfigureAwait(false);
        if (head.ContentHeadPurgedOn is not null)
        {
            throw new AuthorityException(RetentionErrorCodes.RecordPurged, 410, false, "the record's content was purged");
        }

        var dispositions = await scope.Retention.GetDispositionsAsync(state.OrganizationId, request.FormRecordId, cancellationToken).ConfigureAwait(false);
        var previous = dispositions.FirstOrDefault(d => d.RetentionPurgeAuthorizationId == authorization.RetentionPurgeAuthorizationId
            && d.DispositionKindName == RecordContentDispositionKinds.FieldHistoryDisposed && d.DisposedFieldDefinitionId == request.FieldDefinitionId);
        if (previous is not null)
        {
            return new DisposeFieldHistoryResult(request.FormRecordId, request.FieldDefinitionId, previous.DisposedBeforeContentRevision, head.CommittedOperationId, true);
        }

        var now = clock.GetUtcNow();
        scope.Retention.AddDisposition(new RecordContentDisposition
        {
            RecordContentDispositionId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            FormRecordId = request.FormRecordId,
            DispositionKindName = RecordContentDispositionKinds.FieldHistoryDisposed,
            DisposedFieldDefinitionId = request.FieldDefinitionId,
            DisposedBeforeContentRevision = head.CommittedContentRevision,
            RetentionPurgeAuthorizationId = authorization.RetentionPurgeAuthorizationId,
            ContentDisposedOn = now,
        });
        await revisions.AdvanceWithoutIndexChangeAsync(scope, state, cancellationToken).ConfigureAwait(false); // history is never indexed
        var body = new RecordFieldHistoryDisposedBody(request.FormRecordId, request.FieldDefinitionId, head.CommittedContentRevision, head.CommittedOperationId, authorization.RetentionPurgeAuthorizationId,
            authorization.DispositionBasisName, authorization.ProposedByAuthorityUserId, authorization.DecidedByAuthorityUserId, now, correlationId);
        scope.AddJournalEntry(JournalChain.Append(state, JournalStreamNames.Content, state.ContentIntegrityRevision, RecordFieldHistoryDisposedKind, body, null, head.CommittedOperationId, clock));
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DisposeFieldHistoryResult(request.FormRecordId, request.FieldDefinitionId, head.CommittedContentRevision, head.CommittedOperationId, false);
    }

    /// <summary>
    /// The item keys of a historic manifest whose absence is an accepted disposition: field value and selection leaves of a field whose
    /// history was disposed at or after <paramref name="verifiedRevision"/>+1 (the current head is never covered). Empty for the head.
    /// </summary>
    public static async Task<HashSet<Guid>> DisposedFieldsAtAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, long verifiedRevision, CancellationToken cancellationToken)
    {
        var dispositions = await scope.Retention.GetDispositionsAsync(organizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        return dispositions.Where(d => d.DispositionKindName == RecordContentDispositionKinds.FieldHistoryDisposed && d.DisposedFieldDefinitionId is not null && verifiedRevision < d.DisposedBeforeContentRevision)
            .Select(d => d.DisposedFieldDefinitionId!.Value).ToHashSet();
    }

    private async Task<(RetentionPurgeAuthorization Authorization, Domain.Features.Content.RecordContentHead Head)> RequireDisposableAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid retentionPurgeAuthorizationId, Guid formRecordId, CancellationToken cancellationToken)
    {
        var authorization = await scope.Retention.FindAuthorizationAsync(state.OrganizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        var caseBacked = offboardingCase is not null && offboardingCase.OrganizationId == state.OrganizationId;
        if (caseBacked)
        {
            // C17: valid only while the case awaits its disposition report and holds this organization's write fence.
            if (!AwaitsDisposition(offboardingCase!, state.OrganizationId) || state.OrganizationOffboardingCaseId != offboardingCase!.OrganizationOffboardingCaseId)
            {
                throw Conflict("the offboarding case does not await its disposition");
            }

            if (authorization is null)
            {
                authorization = await OffboardingAuthorizationAsync(scope, state.OrganizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false)
                                ?? throw Conflict("the purge authorization is not approved");
                scope.Retention.AddAuthorization(authorization);
            }
            else if (authorization.DispositionBasisName != RetentionDispositionBasisNames.OrganizationOffboarding)
            {
                throw Conflict("the purge authorization is not approved");
            }
        }
        else
        {
            OrganizationOffboarding.OrganizationWriteFence.Require(state); // only the offboarding case disposes content of a frozen organization
            if (authorization is null)
            {
                throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            }
        }

        if (authorization.AuthorizationStatusName != RetentionPurgeAuthorizationStates.Approved || authorization.DecidedByAuthorityUserId is null
            || authorization.DecidedByAuthorityUserId == authorization.ProposedByAuthorityUserId)
        {
            throw Conflict("the purge authorization is not approved");
        }

        var resource = await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormRecord, formRecordId, cancellationToken).ConfigureAwait(false);
        var head = await scope.FindContentHeadAsync(state.OrganizationId, formRecordId, lockForUpdate: true, cancellationToken).ConfigureAwait(false);
        if (resource is null || head is null)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (!caseBacked && head.ContentHeadPurgedOn is null && authorization.AuthorizationExpiresOn <= clock.GetUtcNow())
        {
            throw Conflict("the purge authorization expired");
        }

        if (head.ContentHeadQuarantined)
        {
            throw new AuthorityException(RetentionErrorCodes.RecordQuarantined, 409, false, "a quarantined record is never disposed automatically");
        }

        return (authorization, head);
    }

    private static bool AwaitsDisposition(OrganizationOffboardingCase offboardingCase, Guid organizationId) =>
        offboardingCase.OrganizationId == organizationId && offboardingCase.OffboardingStateName == OffboardingStates.Revoked && offboardingCase.DispositionAuthorizedOn is not null
        && offboardingCase.DispositionReportJson is null && offboardingCase.CaseClosedOn is null;

    /// <summary>
    /// C17: the Approved OrganizationOffboarding authorization an offboarding case confers (not persisted here), or null when the case is not
    /// of this organization, does not await its disposition, or fewer than two distinct platform operators completed AuthorizeDisposition.
    /// </summary>
    private static async Task<RetentionPurgeAuthorization?> OffboardingAuthorizationAsync(IAuthorityScope scope, Guid organizationId, Guid caseId, CancellationToken cancellationToken)
    {
        var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(caseId, cancellationToken).ConfigureAwait(false);
        if (offboardingCase is null || !AwaitsDisposition(offboardingCase, organizationId))
        {
            return null;
        }

        var approvals = (await scope.OrganizationOffboarding.GetApprovalsAsync(caseId, cancellationToken).ConfigureAwait(false))
            .Where(a => a.OffboardingStageName == OffboardingStages.AuthorizeDisposition && a.ApprovalStateName == OnboardingApprovalStates.Consumed)
            .OrderBy(a => a.ApprovalRecordedOn).ToList();
        if (approvals.Select(a => a.PlatformOperatorId).Distinct().Count() < 2)
        {
            return null; // the two-operator ceremony is the two-person rule
        }

        var authorizedOn = offboardingCase.DispositionAuthorizedOn!.Value;
        return new RetentionPurgeAuthorization
        {
            RetentionPurgeAuthorizationId = caseId,
            OrganizationId = organizationId,
            DispositionBasisName = RetentionDispositionBasisNames.OrganizationOffboarding,
            AuthorizationStatusName = RetentionPurgeAuthorizationStates.Approved,
            AuthorizationScopeDigestHex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("OrganizationOffboarding:" + organizationId.ToString("D") + ":" + caseId.ToString("D")))),
            ProposedByAuthorityUserId = offboardingCase.RequestedByAuthorityUserId,
            AuthorizationProposedOn = offboardingCase.OffboardingRequestedOn,
            DecidedByAuthorityUserId = approvals[^1].PlatformOperatorId, // platform operator id: the operator who completed the stage
            AuthorizationDecidedOn = authorizedOn,
            AuthorizationExpiresOn = authorizedOn.Add(AuthorizationLifetime), // nominal: a case-backed authorization is bounded by the case state
            AuthorizationModifiedOn = authorizedOn,
        };
    }

    private async Task RequirePermissionAsync(VerifiedActor actor, Guid organizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        var organization = new ResourceRef(ResourceKind.Organization, organizationId);
        var decisions = await permissions.CheckBatchAsync(actor,
        [
            new PermissionCheckRequest(organizationId, organization, RequestedAction.ManageOrganization),
            new PermissionCheckRequest(organizationId, organization, RequestedAction.AdministerSecurity),
        ], correlationId, cancellationToken).ConfigureAwait(false);
        if (!decisions.Any(d => d.Allowed))
        {
            throw new AuthorityException(RetentionErrorCodes.PermissionRequired, 403, false, "retention purges require an Organization Owner or a Security Administrator");
        }
    }

    private static AuthorityException Conflict(string detail) => new(RetentionErrorCodes.AuthorizationConflict, 409, false, detail);

    private static RetentionPurgeAuthorizationState ToState(RetentionPurgeAuthorization a) => new(
        a.RetentionPurgeAuthorizationId, a.OrganizationId, a.DispositionBasisName, a.AuthorizationStatusName, a.AuthorizationScopeDigestHex, a.ProposedByAuthorityUserId,
        a.AuthorizationProposedOn, a.DecidedByAuthorityUserId, a.AuthorizationDecidedOn, a.AuthorizationExpiresOn);

    // Content-stream journal bodies (snake_case canonical JSON; form_record_id is read by the search-access replay).
    private sealed record RecordContentPurgedBody(Guid FormRecordId, long PurgedContentRevision, Guid? PurgedOperationId, Guid RetentionPurgeAuthorizationId, string DispositionBasis,
        Guid ProposedByAuthorityUserId, Guid? ApprovedByAuthorityUserId, DateTimeOffset ContentPurgedOn, Guid CorrelationId);

    private sealed record RecordFieldHistoryDisposedBody(Guid FormRecordId, Guid FieldDefinitionId, long DisposedBeforeContentRevision, Guid? CurrentOperationId, Guid RetentionPurgeAuthorizationId,
        string DispositionBasis, Guid ProposedByAuthorityUserId, Guid? ApprovedByAuthorityUserId, DateTimeOffset ContentDisposedOn, Guid CorrelationId);
}
