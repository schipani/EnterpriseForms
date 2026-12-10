using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Retention;
using EnterpriseForms.Integrity.Canonical;

namespace AuthorizationAuthority.Application.Features.Retention;

/// <summary>
/// Phase C16 (OD-AI-9, G16, DR-C7-4; C16-AIR-01..03): the Authority side of the retention purge workflow. Every disposition is decided here
/// from Authority-held facts only; nothing the business database says can widen it.
/// <list type="bullet">
/// <item><b>Two-person rule</b>: a user with <c>manage_configuration</c> (Organization Owner) or <c>administer_security</c> (Security
/// Administrator) proposes; a <i>different</i> such user approves with step-up (also a database CHECK). The approved scope is held here as
/// structured, immutable fields (scope kind, form, categories, per-category cut-offs, basis).</item>
/// <item><b>Legal holds</b> are Authority-held (place and release with step-up, journaled on the audit stream). An Active hold on the
/// organization, the record's form or the record refuses every disposition, whenever it was placed.</item>
/// <item><b>Dispositions</b> (the retention worker's own workload identity only), each checked against the authorization's scope, the
/// registry (record → form), Active holds and Authority facts: <c>PurgeRecordContent</c> verifies the record's current content in the same call
/// (tampering quarantines instead of purging) and, under a retention policy, requires the signed header status Archived accepted before the
/// cut-off; <c>DisposeFieldHistory</c> requires the field's Authority-recorded protection upgrade before the cut-off and excuses only revisions
/// accepted before that upgrade; <c>DisposeAttachmentVersion</c> never applies to a version of the current head and requires the version to have
/// left the head before the cut-off.</item>
/// </list>
/// <item><b>Organization offboarding</b> (C17, OD-AI-17): the only source of an <c>OrganizationOffboarding</c> authorization is an offboarding
/// case of the same organization whose AuthorizeDisposition stage two distinct platform operators completed (state Revoked, disposition
/// authorized, not yet reported, the case holding the write fence). It is accepted under the case id as an Approved, Organization-scope
/// authorization of every category, materialized as an authorization row on its first use (the disposition rows reference it): proposed by
/// the requesting Organization Owner, decided by the platform operator who completed the stage. It is valid only while the case awaits its
/// disposition report, and only while the organization's Active legal holds still match the snapshot the case bound at EvaluateHolds.
/// An ordinary proposal can never name that basis or take a case id. While the organization is frozen only the case disposes content, no
/// purge is proposed or decided and no hold is released.</item>
/// Manifests, leaves and the journal are never touched (immutable evidence is never purged).
/// </summary>
public sealed partial class RetentionPurgeService(IAuthorityStore store, PermissionCheckService permissions, HumanCommandStepUpGate stepUp, ContentRevisionCoordinator revisions, ContentService content, TimeProvider clock,
    OrganizationOffboarding.IOffboardingExportEvidence exportEvidence)
{
    /// <summary>BL-DOCSEC-01 DS-2a (review minor 1, re-review N8): the injected export evidence port (the one the offboarding service uses); required, no static fallback.</summary>
    private readonly OrganizationOffboarding.IOffboardingExportEvidence offboardingEvidence = exportEvidence ?? throw new ArgumentNullException(nameof(exportEvidence));

    public static readonly TimeSpan AuthorizationLifetime = TimeSpan.FromDays(30);

    public const string RecordContentPurgedKind = "RecordContentPurged";
    public const string RecordFieldHistoryDisposedKind = "RecordFieldHistoryDisposed";
    public const string RecordAttachmentVersionDisposedKind = "RecordAttachmentVersionDisposed";
    public const string LegalHoldPlacedKind = "RetentionLegalHoldPlaced";
    public const string LegalHoldReleasedKind = "RetentionLegalHoldReleased";

    /// <summary>The workload name recorded on verifications made for a disposition.</summary>
    public const string WorkloadName = "business-retention-worker";

    // C16-AIR-R09: history is paged completely; a record with more accepted revisions than this is refused (never scanned partially).
    private const int HistoryScanLimit = 20000;
    private const int HistoryPageSize = 1000;

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex DigestHex();

    public async Task<RetentionPurgeAuthorizationState> ProposeAsync(VerifiedActor actor, ProposeRetentionPurgeRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        // Authorization first (CodeQL cs/user-controlled-bypass): no request field decides anything before the caller's permission is checked.
        await RequirePermissionAsync(actor, request.OrganizationId, correlationId, cancellationToken).ConfigureAwait(false);

        // C17: an ordinary proposal is a RetentionPolicy purge only; the OrganizationOffboarding basis is conferred solely by the organization's
        // offboarding case (two platform operators), so it is refused here like any other unsupported basis.
        if (request.RetentionPurgeAuthorizationId == Guid.Empty || request.DispositionBasis is not RetentionDispositionBasisNames.RetentionPolicy
            || request.AuthorizationScopeDigestHex is null || !DigestHex().IsMatch(request.AuthorizationScopeDigestHex))
        {
            throw AuthorityException.Invalid("retention_purge_authorization_id, disposition_basis RetentionPolicy (an offboarding disposition is authorized only by the offboarding case) and a lower-case SHA-256 authorization_scope_digest_hex are required");
        }

        var (scopeKind, formId, categories, cutoffs) = ValidateScope(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        OrganizationOffboarding.OrganizationWriteFence.Require(state); // C17: no purge is proposed in a frozen organization
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        if (await scope.OrganizationOffboarding.FindCaseAsync(request.RetentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw Conflict("a different purge authorization exists under this id"); // an offboarding case id is never an ordinary proposal
        }

        var cutoffsJson = SerializeCutoffs(cutoffs);
        var categoryNames = string.Join(',', categories);
        var existing = await scope.Retention.FindAuthorizationAsync(state.OrganizationId, request.RetentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            // Replay of the same proposal returns its current state; anything else under the same id is a conflict.
            if (existing.ProposedByAuthorityUserId == bound.AuthorityUserId && existing.AuthorizationScopeDigestHex == request.AuthorizationScopeDigestHex && existing.DispositionBasisName == request.DispositionBasis
                && existing.AuthorizedScopeKindName == scopeKind && existing.AuthorizedFormDefinitionId == formId && existing.AuthorizedCategoryNames == categoryNames && existing.AuthorizedCutoffsJson == cutoffsJson)
            {
                return ToState(existing);
            }

            throw Conflict("a different purge authorization exists under this id");
        }

        if (formId is { } form && await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormDefinition, form, cancellationToken).ConfigureAwait(false) is null)
        {
            throw AuthorityException.Invalid("the form is not registered in this organization");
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
            AuthorizedScopeKindName = scopeKind,
            AuthorizedFormDefinitionId = formId,
            AuthorizedCategoryNames = categoryNames,
            AuthorizedCutoffsJson = cutoffsJson,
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

        if (request.Decision == RetentionPurgeDecisions.Approve && (request.ExpectedScope is null || !ScopeMatches(authorization, request.ExpectedScope)))
        {
            // C16-AIR-R04: an approval is of the scope the approver saw; a different (for example wider) Authority-held scope is never approved.
            throw new AuthorityException(RetentionErrorCodes.ScopeMismatch, 409, false, "the approved scope is not the scope the Authority holds");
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

    /// <summary>Workload read of an authorization (the worker checks it, and takes its scope from it, before a run).</summary>
    /// <summary>C16-AIR-R04: the authorization and its Authority-held scope for an approver (Organization Owner or Security Administrator).</summary>
    public async Task<RetentionPurgeAuthorizationState> GetForActorAsync(VerifiedActor actor, Guid organizationId, Guid retentionPurgeAuthorizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await RequirePermissionAsync(actor, organizationId, correlationId, cancellationToken).ConfigureAwait(false);
        return await GetAsync(organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>C16-AIR-R04: exact equality of an approver's scope with the Authority-held structured scope (cut-offs to the millisecond).</summary>
    public static bool ScopeMatches(RetentionPurgeAuthorization authorization, RetentionApprovedScope expected)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(expected);
        var held = ParseCutoffs(authorization.AuthorizedCutoffsJson);
        var heldCategories = authorization.AuthorizedCategoryNames.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToList();
        var expectedCutoffs = (expected.Cutoffs ?? []).ToList();
        return string.Equals(authorization.AuthorizedScopeKindName, expected.ScopeKind, StringComparison.Ordinal)
               && authorization.AuthorizedFormDefinitionId == expected.FormDefinitionId
               && heldCategories.SequenceEqual((expected.CategoryNames ?? []).Order(StringComparer.Ordinal), StringComparer.Ordinal)
               && held.Count == expectedCutoffs.Count
               && expectedCutoffs.All(c => held.TryGetValue(c.CategoryName, out var on) && on.ToUnixTimeMilliseconds() == c.CutoffOn.ToUnixTimeMilliseconds());
    }

    public async Task<RetentionPurgeAuthorizationState> GetAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return ToState(await ReadableAuthorizationAsync(scope, organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255, review M1): the authorization the business worker reads (<see cref="GetAsync"/>, <see cref="GetActiveLegalHoldsAsync"/>).
    /// An offboarding case id resolves only while the case awaits its disposition and its disposition evidence still holds (the same
    /// revalidation as every disposition), and always to the case's own authorization, never to a persisted row stored under that id; any
    /// other id resolves to an ordinary authorization.
    /// </summary>
    private async Task<RetentionPurgeAuthorization> ReadableAuthorizationAsync(IAuthorityScope scope, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
    {
        var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (offboardingCase is not null && offboardingCase.OrganizationId == organizationId)
        {
            if (!AwaitsDisposition(offboardingCase, organizationId)
                || await OrganizationOffboarding.OffboardingDispositionEvidence.MismatchAsync(scope, offboardingCase, offboardingEvidence, cancellationToken).ConfigureAwait(false) is not null)
            {
                throw Conflict("the offboarding case does not await its disposition, or its disposition evidence does not hold");
            }

            return await OffboardingAuthorizationAsync(scope, organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false)
                   ?? throw Conflict("the purge authorization is not approved");
        }

        return await scope.Retention.FindAuthorizationAsync(organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false)
               ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
    }

    // ---- legal holds ----

    public async Task<RetentionLegalHoldState> PlaceLegalHoldAsync(VerifiedActor actor, PlaceRetentionLegalHoldRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var valid = request.RetentionLegalHoldId != Guid.Empty && request.HoldScopeName switch
        {
            RetentionLegalHoldScopes.Organization => request.FormDefinitionId is null && request.FormRecordId is null,
            RetentionLegalHoldScopes.Form => request.FormDefinitionId is not null && request.FormRecordId is null,
            RetentionLegalHoldScopes.Record => request.FormDefinitionId is null && request.FormRecordId is not null,
            _ => false,
        };
        if (!valid)
        {
            throw AuthorityException.Invalid("retention_legal_hold_id and a scope (Organization; Form with form_definition_id; Record with form_record_id) are required");
        }

        await RequirePermissionAsync(actor, request.OrganizationId, correlationId, cancellationToken).ConfigureAwait(false);
        stepUp.RequireStepUp(request.StepUpEvidence);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var holds = await scope.Retention.GetLegalHoldsAsync(state.OrganizationId, activeOnly: false, cancellationToken).ConfigureAwait(false);
        if (holds.FirstOrDefault(h => h.RetentionLegalHoldId == request.RetentionLegalHoldId) is { } replay)
        {
            return replay.HoldScopeName == request.HoldScopeName && replay.FormDefinitionId == request.FormDefinitionId && replay.FormRecordId == request.FormRecordId
                ? ToState(replay)
                : throw Conflict("a different legal hold exists under this id");
        }

        var target = request.FormDefinitionId is { } form
            ? await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormDefinition, form, cancellationToken).ConfigureAwait(false)
            : request.FormRecordId is { } record ? await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormRecord, record, cancellationToken).ConfigureAwait(false) : null;
        if (request.HoldScopeName != RetentionLegalHoldScopes.Organization && target is null)
        {
            throw AuthorityException.Invalid("the form or record is not registered in this organization");
        }

        var hold = new RetentionLegalHold
        {
            RetentionLegalHoldId = request.RetentionLegalHoldId,
            OrganizationId = state.OrganizationId,
            HoldScopeName = request.HoldScopeName,
            FormDefinitionId = request.FormDefinitionId,
            FormRecordId = request.FormRecordId,
            HoldStatusName = RetentionLegalHoldStates.Active,
            PlacedByAuthorityUserId = bound.AuthorityUserId,
            HoldPlacedOn = clock.GetUtcNow(),
        };
        scope.Retention.AddLegalHold(hold);
        AuditJournal.Append(scope, state, LegalHoldPlacedKind, HoldBody(hold, bound.AuthorityUserId, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(hold);
    }

    public async Task<RetentionLegalHoldState> ReleaseLegalHoldAsync(VerifiedActor actor, Guid retentionLegalHoldId, ReleaseRetentionLegalHoldRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        await RequirePermissionAsync(actor, request.OrganizationId, correlationId, cancellationToken).ConfigureAwait(false);
        stepUp.RequireStepUp(request.StepUpEvidence);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var hold = (await scope.Retention.GetLegalHoldsAsync(state.OrganizationId, activeOnly: false, cancellationToken).ConfigureAwait(false)).FirstOrDefault(h => h.RetentionLegalHoldId == retentionLegalHoldId)
                   ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        if (hold.HoldStatusName == RetentionLegalHoldStates.Released)
        {
            return ToState(hold);
        }

        // C17-M5: while an offboarding case holds the fence no hold is released (the case bound its hold snapshot at EvaluateHolds; a
        // released hold would let the disposition dispose what the evaluation retained). The case's own procedure never releases holds.
        OrganizationOffboarding.OrganizationWriteFence.Require(state);

        hold.HoldStatusName = RetentionLegalHoldStates.Released;
        hold.ReleasedByAuthorityUserId = bound.AuthorityUserId;
        hold.HoldReleasedOn = clock.GetUtcNow();
        AuditJournal.Append(scope, state, LegalHoldReleasedKind, HoldBody(hold, bound.AuthorityUserId, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(hold);
    }

    public async Task<IReadOnlyList<RetentionLegalHoldState>> GetLegalHoldsAsync(VerifiedActor actor, Guid organizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await RequirePermissionAsync(actor, organizationId, correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return (await scope.Retention.GetLegalHoldsAsync(organizationId, activeOnly: false, cancellationToken).ConfigureAwait(false)).Select(ToState).ToList();
    }

    /// <summary>Workload (retention worker): the Active legal holds of the organization covered by an authorization (metadata categories check them).</summary>
    public async Task<IReadOnlyList<RetentionLegalHoldState>> GetActiveLegalHoldsAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        _ = await ReadableAuthorizationAsync(scope, organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        return (await scope.Retention.GetLegalHoldsAsync(organizationId, activeOnly: true, cancellationToken).ConfigureAwait(false)).Select(ToState).ToList();
    }

    // ---- dispositions (retention worker workload) ----

    public async Task<PurgeRecordContentResult> PurgeRecordContentAsync(Guid retentionPurgeAuthorizationId, PurgeRecordContentRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CategoryName is not (RetentionAuthorizedCategories.ArchivedRecords or RetentionAuthorizedCategories.DeletedRecords))
        {
            throw OutOfScope("record purges are ArchivedRecords or DeletedRecords dispositions");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var (authorization, resource, head) = await RequireDisposableAsync(scope, state, retentionPurgeAuthorizationId, request.FormRecordId, request.CategoryName, cancellationToken).ConfigureAwait(false);
        if (head.ContentHeadPurgedOn is { } purgedOn)
        {
            var (keptKeys, keptUnverified) = await VerifiedAttachmentKeysAsync(scope, state.OrganizationId, request.FormRecordId, head.CommittedContentRevision, request.AttachmentVersionRowsBase64, cancellationToken).ConfigureAwait(false);
            return new PurgeRecordContentResult(request.FormRecordId, true, head.CommittedContentRevision, purgedOn, keptKeys, keptUnverified);
        }

        if (authorization.DispositionBasisName == RetentionDispositionBasisNames.RetentionPolicy && request.CategoryName != RetentionAuthorizedCategories.ArchivedRecords)
        {
            throw OutOfScope("a retention-policy purge disposes archived records only");
        }

        // The record's current content is verified in this call: tampering quarantines the head (journaled) instead of being disposed.
        var observed = request.ObservedItems ?? [];
        var verification = await content.VerifyWorkloadObservedContentAsync(scope, state, resource.ParentResourceEntityId ?? Guid.Empty, request.FormRecordId, request.ExpectedCommittedOperationId,
            observed, new ContentService.WorkloadVerificationContext(WorkloadName, null, correlationId), cancellationToken).ConfigureAwait(false);
        if (!verification.Verified)
        {
            if (verification.Quarantined)
            {
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw new AuthorityException(RetentionErrorCodes.RecordQuarantined, 409, false, "the record's content failed verification and was quarantined");
            }

            throw verification.Outcome == ContentService.HeadChanged
                ? new AuthorityException(RetentionErrorCodes.HeadChanged, 409, false, "the record changed since it was read")
                : NotEligible("the record's current content could not be verified: " + verification.Outcome);
        }

        if (authorization.DispositionBasisName == RetentionDispositionBasisNames.RetentionPolicy)
        {
            // Eligibility from the verified signed header and the Authority's own commit time of that head.
            var header = observed.Single(i => i.ItemKind == ManifestItemKind.RecordHeader);
            var status = RowCanonicalDecoder.Decode(Convert.FromBase64String(header.CanonicalBytesBase64)).Column("record_status") is { IsNull: false } column ? column.AsText() : null;
            if (status != "Archived")
            {
                throw NotEligible("only an archived record is eligible");
            }

            var commit = await scope.FindManifestCommitByOperationAsync(state.OrganizationId, request.FormRecordId, head.CommittedOperationId!.Value, cancellationToken).ConfigureAwait(false);
            if (commit is null || commit.ManifestCommittedOn >= Cutoff(authorization, RetentionAuthorizedCategories.ArchivedRecords))
            {
                throw NotEligible("the record was archived after the authorized cut-off");
            }
        }

        // C16-AIR-R01: the object keys the worker may delete, from attachment-version rows the Authority accepted for this record.
        var (keys, unverified) = await VerifiedAttachmentKeysAsync(scope, state.OrganizationId, request.FormRecordId, head.CommittedContentRevision, request.AttachmentVersionRowsBase64, cancellationToken).ConfigureAwait(false);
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
        // BL-DOCSEC-01 DS-2a: the record's PIN protections, unlocks, counters and open intents go with its content (scrubbed, never deleted).
        await ContentService.ScrubRecordPinProtectionAsync(scope, state, request.FormRecordId, now, correlationId, clock, cancellationToken).ConfigureAwait(false);
        var body = new RecordContentPurgedBody(request.FormRecordId, head.CommittedContentRevision, head.CommittedOperationId, authorization.RetentionPurgeAuthorizationId,
            authorization.DispositionBasisName, request.CategoryName, authorization.ProposedByAuthorityUserId, authorization.DecidedByAuthorityUserId, authorization.DecidedByPlatformOperatorId, now, correlationId);
        scope.AddJournalEntry(JournalChain.Append(state, JournalStreamNames.Content, state.ContentIntegrityRevision, RecordContentPurgedKind, body, null, head.CommittedOperationId, clock));
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PurgeRecordContentResult(request.FormRecordId, false, head.CommittedContentRevision, now, keys, unverified);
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
        var (authorization, resource, head) = await RequireDisposableAsync(scope, state, retentionPurgeAuthorizationId, request.FormRecordId, RetentionAuthorizedCategories.PreEncryptionPlaintextHistory, cancellationToken).ConfigureAwait(false);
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

        // The field belongs to the record's form (Authority binding) and has an Authority-recorded protection upgrade (the field's current,
        // Active protection requirement). Only revisions accepted before that upgrade can hold the field's plaintext (C16-AIR-03).
        var binding = await scope.FindFieldFormBindingAsync(state.OrganizationId, request.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        if (binding is null || binding.FormDefinitionId != resource.ParentResourceEntityId)
        {
            throw OutOfScope("the field does not belong to the record's form");
        }

        var requirement = await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FieldProtectionRequirement, request.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        if (requirement is null || requirement.ResourceLifecycleState != ResourceLifecycleStates.Active)
        {
            throw NotEligible("the field has no Authority-recorded protection upgrade");
        }

        // C16-AIR-R02: the bound is the write-once first upgrade, never the requirement's (re-publishable) registration time.
        var firstUpgrade = await scope.Retention.FindFirstProtectionUpgradeAsync(state.OrganizationId, request.FieldDefinitionId, cancellationToken).ConfigureAwait(false)
            ?? throw NotEligible("the field has no recorded first protection upgrade");
        var upgradedOn = firstUpgrade.FirstUpgradedOn;
        if (authorization.DispositionBasisName == RetentionDispositionBasisNames.RetentionPolicy && upgradedOn >= Cutoff(authorization, RetentionAuthorizedCategories.PreEncryptionPlaintextHistory))
        {
            throw NotEligible("the field was upgraded after the authorized cut-off");
        }

        var commits = await AllCommitsAsync(scope, state.OrganizationId, request.FormRecordId, head.CommittedContentRevision, cancellationToken).ConfigureAwait(false);
        var firstAfterUpgrade = commits.Where(c => c.ManifestCommittedOn >= upgradedOn).Select(c => (long?)c.CommittedContentRevision).Min();
        var disposedBefore = Math.Min(firstAfterUpgrade ?? head.CommittedContentRevision, head.CommittedContentRevision);
        if (disposedBefore <= 1)
        {
            throw NotEligible("the record has no revision accepted before the protection upgrade");
        }

        var now = clock.GetUtcNow();
        scope.Retention.AddDisposition(new RecordContentDisposition
        {
            RecordContentDispositionId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            FormRecordId = request.FormRecordId,
            DispositionKindName = RecordContentDispositionKinds.FieldHistoryDisposed,
            DisposedFieldDefinitionId = request.FieldDefinitionId,
            DisposedBeforeContentRevision = disposedBefore,
            RetentionPurgeAuthorizationId = authorization.RetentionPurgeAuthorizationId,
            ContentDisposedOn = now,
        });
        await revisions.AdvanceWithoutIndexChangeAsync(scope, state, cancellationToken).ConfigureAwait(false); // history is never indexed
        var body = new RecordFieldHistoryDisposedBody(request.FormRecordId, request.FieldDefinitionId, disposedBefore, head.CommittedOperationId, authorization.RetentionPurgeAuthorizationId,
            authorization.DispositionBasisName, authorization.ProposedByAuthorityUserId, authorization.DecidedByAuthorityUserId, authorization.DecidedByPlatformOperatorId, now, correlationId);
        scope.AddJournalEntry(JournalChain.Append(state, JournalStreamNames.Content, state.ContentIntegrityRevision, RecordFieldHistoryDisposedKind, body, null, head.CommittedOperationId, clock));
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DisposeFieldHistoryResult(request.FormRecordId, request.FieldDefinitionId, disposedBefore, head.CommittedOperationId, false);
    }

    public async Task<DisposeAttachmentVersionResult> DisposeAttachmentVersionAsync(Guid retentionPurgeAuthorizationId, DisposeAttachmentVersionRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FileAttachmentId == Guid.Empty || request.AttachmentVersionNumber < 1 || string.IsNullOrEmpty(request.AttachmentVersionCanonicalBytesBase64))
        {
            throw AuthorityException.Invalid("file_attachment_id, a positive attachment_version_number and the version row are required");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var (authorization, _, head) = await RequireDisposableAsync(scope, state, retentionPurgeAuthorizationId, request.FormRecordId, RetentionAuthorizedCategories.SoftDeletedAttachmentVersions, cancellationToken).ConfigureAwait(false);
        if (head.ContentHeadPurgedOn is not null)
        {
            throw new AuthorityException(RetentionErrorCodes.RecordPurged, 410, false, "the record's content was purged");
        }

        // C16-AIR-R01: the submitted version row must be the row the Authority accepted for this version; its signed storage key is the only
        // object the worker may delete (a business key pointing at another record's or organization's object is refused).
        var (versionKeys, versionUnverified) = await VerifiedAttachmentKeysAsync(scope, state.OrganizationId, request.FormRecordId, head.CommittedContentRevision, [request.AttachmentVersionCanonicalBytesBase64!],
            cancellationToken, (request.FileAttachmentId, request.AttachmentVersionNumber)).ConfigureAwait(false);
        if (versionUnverified > 0 || versionKeys.Count != 1)
        {
            throw NotEligible("the attachment version row is not the row the Authority accepted for this version");
        }

        // C16-AIR2-N03: the disposal is recorded only for an object the worker will delete: the accepted key must lie in this version's own key
        // space (documents/{organization}/{record}/{attachment}/v{version}-...); otherwise nothing is recorded and the object is kept.
        if (!IsVersionObjectKey(versionKeys[0], state.OrganizationId, request.FormRecordId, request.FileAttachmentId, request.AttachmentVersionNumber))
        {
            throw NotEligible("the accepted object key lies outside the version's own key space");
        }

        var dispositions = await scope.Retention.GetDispositionsAsync(state.OrganizationId, request.FormRecordId, cancellationToken).ConfigureAwait(false);
        if (dispositions.Any(d => d.DispositionKindName == RecordContentDispositionKinds.AttachmentVersionDisposed && d.DisposedFileAttachmentId == request.FileAttachmentId
                                  && d.DisposedAttachmentVersionNumber == request.AttachmentVersionNumber))
        {
            return new DisposeAttachmentVersionResult(request.FormRecordId, request.FileAttachmentId, request.AttachmentVersionNumber, true, versionKeys[0]);
        }

        // From the Authority's accepted manifests: the version was accepted at some revision, is not in the current head, and the first commit
        // without it after its last appearance (when it left the head) was accepted before the cut-off.
        var commits = (await AllCommitsAsync(scope, state.OrganizationId, request.FormRecordId, head.CommittedContentRevision, cancellationToken).ConfigureAwait(false)).OrderBy(c => c.CommittedContentRevision).ToList();
        DateTimeOffset? leftHeadOn = null;
        var seen = false;
        foreach (var commit in commits)
        {
            var leaves = await scope.GetManifestLeavesAsync(commit.RecordManifestCommitId, cancellationToken).ConfigureAwait(false);
            var present = leaves.Any(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == request.FileAttachmentId && l.AttachmentVersionNumber == request.AttachmentVersionNumber);
            if (present)
            {
                seen = true;
                leftHeadOn = null;
            }
            else if (seen && leftHeadOn is null)
            {
                leftHeadOn = commit.ManifestCommittedOn;
            }
        }

        if (!seen || leftHeadOn is null)
        {
            throw NotEligible(seen ? "the version is in the current head" : "the version was never accepted with a recorded version number");
        }

        if (authorization.DispositionBasisName == RetentionDispositionBasisNames.RetentionPolicy && leftHeadOn >= Cutoff(authorization, RetentionAuthorizedCategories.SoftDeletedAttachmentVersions))
        {
            throw NotEligible("the version left the record after the authorized cut-off");
        }

        var now = clock.GetUtcNow();
        scope.Retention.AddDisposition(new RecordContentDisposition
        {
            RecordContentDispositionId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            FormRecordId = request.FormRecordId,
            DispositionKindName = RecordContentDispositionKinds.AttachmentVersionDisposed,
            DisposedFileAttachmentId = request.FileAttachmentId,
            DisposedAttachmentVersionNumber = request.AttachmentVersionNumber,
            DisposedBeforeContentRevision = head.CommittedContentRevision,
            RetentionPurgeAuthorizationId = authorization.RetentionPurgeAuthorizationId,
            ContentDisposedOn = now,
        });
        await revisions.AdvanceWithoutIndexChangeAsync(scope, state, cancellationToken).ConfigureAwait(false); // attachment bytes are never indexed
        var body = new RecordAttachmentVersionDisposedBody(request.FormRecordId, request.FileAttachmentId, request.AttachmentVersionNumber, head.CommittedOperationId, authorization.RetentionPurgeAuthorizationId,
            authorization.DispositionBasisName, authorization.ProposedByAuthorityUserId, authorization.DecidedByAuthorityUserId, authorization.DecidedByPlatformOperatorId, now, correlationId);
        scope.AddJournalEntry(JournalChain.Append(state, JournalStreamNames.Content, state.ContentIntegrityRevision, RecordAttachmentVersionDisposedKind, body, null, head.CommittedOperationId, clock));
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DisposeAttachmentVersionResult(request.FormRecordId, request.FileAttachmentId, request.AttachmentVersionNumber, false, versionKeys[0]);
    }

    /// <summary>C16-AIR2-N03: whether an accepted object key lies in the version's own key space (the only objects a version disposal may delete).</summary>
    public static bool IsVersionObjectKey(string key, Guid organizationId, Guid formRecordId, Guid fileAttachmentId, int versionNumber) =>
        key is not null && !key.Contains("..", StringComparison.Ordinal)
        && key.StartsWith(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"documents/{organizationId:N}/{formRecordId:N}/{fileAttachmentId:N}/v{versionNumber}-"), StringComparison.Ordinal);

    /// <summary>
    /// C16-AIR-R01: the storage object keys of the submitted attachment-version rows that the Authority accepted for this record: the SHA-256 of
    /// each row's canonical bytes must equal the digest of an accepted Attachment leaf of the same attachment and version (at any revision), and
    /// its signed organization, record, attachment and version columns must match. A row that does not is counted, never trusted.
    /// </summary>
    private static async Task<(List<string> Keys, int Unverified)> VerifiedAttachmentKeysAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, long headRevision,
        IReadOnlyList<string>? rowsBase64, CancellationToken cancellationToken, (Guid FileAttachmentId, int VersionNumber)? only = null)
    {
        var keys = new List<string>();
        if (rowsBase64 is not { Count: > 0 })
        {
            return (keys, 0);
        }

        var accepted = new HashSet<(Guid, int, string)>();
        foreach (var commit in await AllCommitsAsync(scope, organizationId, formRecordId, headRevision, cancellationToken).ConfigureAwait(false))
        {
            foreach (var leaf in await scope.GetManifestLeavesAsync(commit.RecordManifestCommitId, cancellationToken).ConfigureAwait(false))
            {
                if (leaf.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && leaf.AttachmentVersionNumber is { } version)
                {
                    accepted.Add((leaf.ManifestItemId, version, Convert.ToHexStringLower(leaf.CanonicalPayloadDigest)));
                }
            }
        }

        var unverified = 0;
        foreach (var rowBase64 in rowsBase64)
        {
            string? key = null;
            try
            {
                var bytes = Convert.FromBase64String(rowBase64);
                var document = RowCanonicalDecoder.Decode(bytes);
                var attachment = document.Column("file_attachment_id")?.AsUuid();
                var version = document.Column("version_number")?.AsInt32();
                if (document.Header.OrganizationId == organizationId && document.Column("tenant_id")?.AsUuid() == organizationId
                    && document.Column("form_record_id")?.AsUuid() == formRecordId && attachment is { } a && version is { } v
                    && (only is null || only == (a, v))
                    && accepted.Contains((a, v, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)))))
                {
                    key = document.Column("storage_object_key")?.AsText();
                }
            }
            catch (FormatException)
            {
            }
            catch (EnterpriseForms.Integrity.IntegrityFormatException)
            {
            }

            if (string.IsNullOrEmpty(key))
            {
                unverified++;
            }
            else if (!keys.Contains(key, StringComparer.Ordinal))
            {
                keys.Add(key);
            }
        }

        return (keys, unverified);
    }

    /// <summary>
    /// C16-AIR-R09: every accepted commit of the record (revisions 1..head, paged in order). Fails closed (NotEligible) when the history is
    /// longer than the scan limit or is not the complete contiguous sequence up to the head, so a decision never rests on a truncated history.
    /// </summary>
    private static async Task<List<RecordManifestCommit>> AllCommitsAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, long headRevision, CancellationToken cancellationToken)
    {
        if (headRevision > HistoryScanLimit)
        {
            throw NotEligible("the record has more accepted revisions than a disposition may scan");
        }

        var commits = new List<RecordManifestCommit>();
        var after = 0L;
        while (true)
        {
            var page = await scope.GetManifestCommitsAsync(organizationId, formRecordId, after, HistoryPageSize, cancellationToken).ConfigureAwait(false);
            commits.AddRange(page);
            if (page.Count < HistoryPageSize)
            {
                break;
            }

            after = page.Max(c => c.CommittedContentRevision);
        }

        var revisions = commits.Select(c => c.CommittedContentRevision).Order().ToList();
        if (revisions.Count != headRevision || (revisions.Count > 0 && (revisions[0] != 1 || revisions[^1] != headRevision)))
        {
            throw NotEligible("the record's accepted history is not complete");
        }

        return commits;
    }

    /// <summary>
    /// The fields whose values may be absent in an accepted revision: a field whose history was disposed with <paramref name="verifiedRevision"/>
    /// below the disposition's bound (the field's Authority-recorded protection upgrade; the current head is never covered).
    /// </summary>
    public static async Task<HashSet<Guid>> DisposedFieldsAtAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, long verifiedRevision, CancellationToken cancellationToken)
    {
        var dispositions = await scope.Retention.GetDispositionsAsync(organizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        return dispositions.Where(d => d.DispositionKindName == RecordContentDispositionKinds.FieldHistoryDisposed && d.DisposedFieldDefinitionId is not null && verifiedRevision < d.DisposedBeforeContentRevision)
            .Select(d => d.DisposedFieldDefinitionId!.Value).ToHashSet();
    }

    /// <summary>C16-AIR-02: the record's attachment versions whose ciphertext an approved purge disposed (Authority-recorded).</summary>
    public static async Task<List<DisposedAttachmentVersion>> DisposedAttachmentVersionsAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        (await scope.Retention.GetDispositionsAsync(organizationId, formRecordId, cancellationToken).ConfigureAwait(false))
            .Where(d => d.DispositionKindName == RecordContentDispositionKinds.AttachmentVersionDisposed && d.DisposedFileAttachmentId is not null && d.DisposedAttachmentVersionNumber is not null)
            .Select(d => new DisposedAttachmentVersion(d.DisposedFileAttachmentId!.Value, d.DisposedAttachmentVersionNumber!.Value)).ToList();

    private async Task<(RetentionPurgeAuthorization Authorization, AuthorityResource Resource, RecordContentHead Head)> RequireDisposableAsync(IAuthorityScope scope, OrganizationAuthorizationState state,
        Guid retentionPurgeAuthorizationId, Guid formRecordId, string category, CancellationToken cancellationToken)
    {
        var authorization = await RequireAuthorizationForDispositionAsync(scope, state, retentionPurgeAuthorizationId, offboardingEvidence, cancellationToken).ConfigureAwait(false);
        // Two different people (an ordinary authorization), or the operators' ceremony recorded by its completing operator (a case's; m10).
        var decided = authorization.DecidedByAuthorityUserId is { } decider ? decider != authorization.ProposedByAuthorityUserId
            : authorization.DispositionBasisName == RetentionDispositionBasisNames.OrganizationOffboarding && authorization.DecidedByPlatformOperatorId is not null;
        if (authorization.AuthorizationStatusName != RetentionPurgeAuthorizationStates.Approved || !decided)
        {
            throw Conflict("the purge authorization is not approved");
        }

        if (!authorization.AuthorizedCategoryNames.Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(category, StringComparer.Ordinal))
        {
            throw OutOfScope("the category is not part of the approved purge");
        }

        var resource = await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormRecord, formRecordId, cancellationToken).ConfigureAwait(false);
        var head = await scope.FindContentHeadAsync(state.OrganizationId, formRecordId, lockForUpdate: true, cancellationToken).ConfigureAwait(false);
        if (resource is null || head is null)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (head.ContentHeadPurgedOn is not null)
        {
            return (authorization, resource, head); // an accepted purge replays idempotently (a later hold cannot undo a completed disposition)
        }

        if (authorization.AuthorizedScopeKindName == RetentionScopeKinds.Form && resource.ParentResourceEntityId != authorization.AuthorizedFormDefinitionId)
        {
            throw OutOfScope("the record's form is not the approved purge's form");
        }

        // Holds are re-read in this transaction (under the organization lock): a hold placed at any time before this call blocks it.
        var holds = await scope.Retention.GetLegalHoldsAsync(state.OrganizationId, activeOnly: true, cancellationToken).ConfigureAwait(false);
        if (holds.Any(h => h.HoldScopeName == RetentionLegalHoldScopes.Organization
                           || (h.HoldScopeName == RetentionLegalHoldScopes.Form && h.FormDefinitionId == resource.ParentResourceEntityId)
                           || (h.HoldScopeName == RetentionLegalHoldScopes.Record && h.FormRecordId == formRecordId)))
        {
            throw new AuthorityException(RetentionErrorCodes.LegalHoldActive, 409, false, "an active legal hold covers the record");
        }

        if (head.ContentHeadPurgedOn is null && authorization.DispositionBasisName != RetentionDispositionBasisNames.OrganizationOffboarding && authorization.AuthorizationExpiresOn <= clock.GetUtcNow())
        {
            throw Conflict("the purge authorization expired"); // a case-backed authorization is bounded by the case state instead
        }

        if (head.ContentHeadQuarantined)
        {
            throw new AuthorityException(RetentionErrorCodes.RecordQuarantined, 409, false, "a quarantined record is never disposed automatically");
        }

        return (authorization, resource, head);
    }

    /// <summary>
    /// The authorization a disposition (or a metadata-category run) may use: an offboarding case id resolves only to the case's own
    /// authorization, valid while the case awaits its disposition, holds this organization's fence and its hold snapshot still matches; any
    /// other id resolves to an ordinary authorization, which a frozen organization never uses.
    /// </summary>
    public static async Task<RetentionPurgeAuthorization> RequireAuthorizationForDispositionAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid retentionPurgeAuthorizationId,
        OrganizationOffboarding.IOffboardingExportEvidence exportEvidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(exportEvidence);
        var authorization = await scope.Retention.FindAuthorizationAsync(state.OrganizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (offboardingCase is not null && offboardingCase.OrganizationId == state.OrganizationId)
        {
            if (!AwaitsDisposition(offboardingCase, state.OrganizationId) || state.OrganizationOffboardingCaseId != offboardingCase.OrganizationOffboardingCaseId)
            {
                throw Conflict("the offboarding case does not await its disposition");
            }

            // C17-M5: the Active holds must still be the snapshot the case bound at EvaluateHolds (a hold placed since must be evaluated).
            var holds = await scope.Retention.GetLegalHoldsAsync(state.OrganizationId, activeOnly: true, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(LegalHoldSnapshotDigest(holds), offboardingCase.LegalHoldSnapshotDigestHex, StringComparison.Ordinal))
            {
                // Not LEGAL_HOLD_ACTIVE: the business engine would record every item as held; the case needs manual review instead.
                throw Conflict("the organization's legal holds changed since the offboarding case evaluated them");
            }

            // BL-DOCSEC-01 DS-2a (C-255): before every case-backed disposition the Authority revalidates the disposition evidence two operators
            // bound (export, exclusion inventory, acknowledgements, revocation, holds) against its own state; an authorization from before C-255
            // or any difference refuses (the case's evidence is then invalidated and two operators authorize again).
            if (await OrganizationOffboarding.OffboardingDispositionEvidence.MismatchAsync(scope, offboardingCase, exportEvidence, cancellationToken).ConfigureAwait(false) is { } mismatch)
            {
                throw Conflict("the offboarding case's disposition evidence does not hold (" + mismatch + "); two operators authorize the disposition again");
            }

            // BL-DOCSEC-01 DS-2a (re-review N7): the case's authorization is always the one computed from the case now (its current bound
            // approvals and completing operator), never the row materialized at an earlier first use (two operators may since have authorized
            // again). The row exists only so disposition rows can reference the id; a row of another basis under the case id refuses.
            var computed = await OffboardingAuthorizationAsync(scope, state.OrganizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false)
                           ?? throw Conflict("the purge authorization is not approved");
            if (authorization is null)
            {
                scope.Retention.AddAuthorization(computed);
            }
            else if (authorization.DispositionBasisName != RetentionDispositionBasisNames.OrganizationOffboarding)
            {
                throw Conflict("the purge authorization is not approved");
            }

            return computed;
        }

        OrganizationOffboarding.OrganizationWriteFence.Require(state); // only the offboarding case disposes content of a frozen organization
        if (authorization is null)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (authorization.DispositionBasisName == RetentionDispositionBasisNames.OrganizationOffboarding)
        {
            throw Conflict("an OrganizationOffboarding disposition is authorized only by the organization's offboarding case");
        }

        return authorization;
    }

    /// <summary>
    /// C17-M5: the canonical digest of an organization's Active legal holds (id, scope, form, record; sorted by id). The offboarding case binds
    /// it at EvaluateHolds; every case-backed disposition and the disposition report compare it again.
    /// </summary>
    public static string LegalHoldSnapshotDigest(IEnumerable<RetentionLegalHold> activeHolds)
    {
        ArgumentNullException.ThrowIfNull(activeHolds);
        var lines = activeHolds.Where(h => h.HoldStatusName == RetentionLegalHoldStates.Active).OrderBy(h => h.RetentionLegalHoldId)
            .Select(h => string.Join('|', h.RetentionLegalHoldId.ToString("D"), h.HoldScopeName, h.FormDefinitionId?.ToString("D") ?? "-", h.FormRecordId?.ToString("D") ?? "-"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("RetentionLegalHoldSnapshot/v1\n" + string.Join('\n', lines))));
    }

    private static bool AwaitsDisposition(OrganizationOffboardingCase offboardingCase, Guid organizationId) =>
        offboardingCase.OrganizationId == organizationId && offboardingCase.OffboardingStateName == OffboardingStates.Revoked && OffboardingStages.DispositionAuthorized(offboardingCase)
        && offboardingCase.DispositionReportJson is null && offboardingCase.CaseClosedOn is null;

    /// <summary>
    /// C17: the Approved OrganizationOffboarding authorization an offboarding case confers (not persisted here), or null when the case is not
    /// of this organization, does not await its disposition, or fewer than two distinct platform operators completed AuthorizeDisposition.
    /// Organization scope, every category, no cut-off (offboarding disposes regardless of age; legal holds still refuse).
    /// </summary>
    private static async Task<RetentionPurgeAuthorization?> OffboardingAuthorizationAsync(IAuthorityScope scope, Guid organizationId, Guid caseId, CancellationToken cancellationToken)
    {
        var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(caseId, cancellationToken).ConfigureAwait(false);
        if (offboardingCase is null || !AwaitsDisposition(offboardingCase, organizationId))
        {
            return null;
        }

        // BL-DOCSEC-01 DS-2a (C-255): only the consumed approvals bound to the case's current disposition evidence count (a pre-C-255 approval never does).
        var approvals = await OrganizationOffboarding.OffboardingDispositionEvidence.BoundApprovalsAsync(scope, offboardingCase, cancellationToken).ConfigureAwait(false);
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
            DecidedByPlatformOperatorId = approvals[^1].PlatformOperatorId, // C17 re-review m10: the operator who completed the stage, in its own column
            AuthorizationDecidedOn = authorizedOn,
            AuthorizationExpiresOn = authorizedOn.Add(AuthorizationLifetime), // nominal: a case-backed authorization is bounded by the case state
            AuthorizationModifiedOn = authorizedOn,
            AuthorizedScopeKindName = RetentionScopeKinds.Organization,
            AuthorizedCategoryNames = string.Join(',', RetentionAuthorizedCategories.All.Order(StringComparer.Ordinal)),
            AuthorizedCutoffsJson = "{}",
        };
    }

    private static DateTimeOffset Cutoff(RetentionPurgeAuthorization authorization, string category) =>
        ParseCutoffs(authorization.AuthorizedCutoffsJson).TryGetValue(category, out var cutoff) ? cutoff : throw OutOfScope("the approved purge has no cut-off for the category");

    private static (string ScopeKind, Guid? FormId, List<string> Categories, Dictionary<string, DateTimeOffset> Cutoffs) ValidateScope(ProposeRetentionPurgeRequest request)
    {
        if (request.ScopeKind is not (RetentionScopeKinds.Organization or RetentionScopeKinds.Form) || (request.ScopeKind == RetentionScopeKinds.Form) != request.FormDefinitionId.HasValue)
        {
            throw AuthorityException.Invalid("scope_kind must be Organization, or Form with form_definition_id");
        }

        var categories = (request.CategoryNames ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (categories.Count == 0 || categories.Any(c => !RetentionAuthorizedCategories.All.Contains(c)))
        {
            throw AuthorityException.Invalid("category_names must name one or more retention categories");
        }

        var entries = request.Cutoffs ?? [];
        if (entries.Select(c => c.CategoryName).Distinct(StringComparer.Ordinal).Count() != entries.Count)
        {
            throw AuthorityException.Invalid("cutoffs may name each category once");
        }

        var cutoffs = entries.ToDictionary(c => c.CategoryName, c => c.CutoffOn.ToUniversalTime(), StringComparer.Ordinal);
        if (cutoffs.Keys.Any(k => !categories.Contains(k)))
        {
            throw AuthorityException.Invalid("cutoffs may name only authorized categories");
        }

        if (request.DispositionBasis == RetentionDispositionBasisNames.RetentionPolicy && categories.Any(c => !cutoffs.ContainsKey(c)))
        {
            throw AuthorityException.Invalid("a retention-policy purge needs a cut-off for every category");
        }

        return (request.ScopeKind, request.ScopeKind == RetentionScopeKinds.Form ? request.FormDefinitionId : null, categories, cutoffs);
    }

    private static string SerializeCutoffs(Dictionary<string, DateTimeOffset> cutoffs) =>
        JsonSerializer.Serialize(cutoffs.OrderBy(c => c.Key, StringComparer.Ordinal).ToDictionary(c => c.Key, c => c.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));

    private static Dictionary<string, DateTimeOffset> ParseCutoffs(string json) =>
        (JsonSerializer.Deserialize<Dictionary<string, string>>(string.IsNullOrWhiteSpace(json) ? "{}" : json) ?? [])
            .ToDictionary(c => c.Key, c => DateTimeOffset.Parse(c.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal), StringComparer.Ordinal);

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
            throw new AuthorityException(RetentionErrorCodes.PermissionRequired, 403, false, "retention purges and legal holds require an Organization Owner or a Security Administrator");
        }
    }

    private static AuthorityException Conflict(string detail) => new(RetentionErrorCodes.AuthorizationConflict, 409, false, detail);

    private static AuthorityException OutOfScope(string detail) => new(RetentionErrorCodes.OutOfScope, 409, false, detail);

    private static AuthorityException NotEligible(string detail) => new(RetentionErrorCodes.NotEligible, 409, false, detail);

    private static RetentionPurgeAuthorizationState ToState(RetentionPurgeAuthorization a) => new(
        a.RetentionPurgeAuthorizationId, a.OrganizationId, a.DispositionBasisName, a.AuthorizationStatusName, a.AuthorizationScopeDigestHex, a.ProposedByAuthorityUserId,
        a.AuthorizationProposedOn, a.DecidedByAuthorityUserId, a.AuthorizationDecidedOn, a.AuthorizationExpiresOn, a.AuthorizedScopeKindName, a.AuthorizedFormDefinitionId,
        a.AuthorizedCategoryNames.Split(',', StringSplitOptions.RemoveEmptyEntries), ParseCutoffs(a.AuthorizedCutoffsJson).Select(c => new RetentionCategoryCutoff(c.Key, c.Value)).ToList(), a.DecidedByPlatformOperatorId);

    private static RetentionLegalHoldState ToState(RetentionLegalHold h) => new(
        h.RetentionLegalHoldId, h.OrganizationId, h.HoldScopeName, h.FormDefinitionId, h.FormRecordId, h.HoldStatusName, h.PlacedByAuthorityUserId, h.HoldPlacedOn, h.ReleasedByAuthorityUserId, h.HoldReleasedOn, h.PlacedByPlatformOperatorId);

    /// <summary>
    /// C17 re-review R-4: a legal hold two platform operators place while re-evaluating the holds of an organization being offboarded (after
    /// revocation no organization user holds a role that could place it). Journaled on the organization's audit stream like any other hold.
    /// </summary>
    public static RetentionLegalHold PlaceOperatorHold(IAuthorityScope scope, OrganizationAuthorizationState state, Guid holdId, string holdScopeName, Guid? formDefinitionId, Guid? formRecordId,
        Guid platformOperatorId, IReadOnlyList<Guid> approvingOperatorIds, Guid correlationId, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(clock);
        var hold = new RetentionLegalHold
        {
            RetentionLegalHoldId = holdId,
            OrganizationId = state.OrganizationId,
            HoldScopeName = holdScopeName,
            FormDefinitionId = formDefinitionId,
            FormRecordId = formRecordId,
            HoldStatusName = RetentionLegalHoldStates.Active,
            PlacedByPlatformOperatorId = platformOperatorId,
            HoldPlacedOn = clock.GetUtcNow(),
        };
        scope.Retention.AddLegalHold(hold);
        var body = HoldBody(hold, null, correlationId);
        body["placed_by_platform_operator_ids"] = approvingOperatorIds;
        AuditJournal.Append(scope, state, LegalHoldPlacedKind, body, clock);
        return hold;
    }

    private static Dictionary<string, object?> HoldBody(RetentionLegalHold hold, Guid? actorUserId, Guid correlationId) => new()
    {
        ["retention_legal_hold_id"] = hold.RetentionLegalHoldId,
        ["hold_scope_name"] = hold.HoldScopeName,
        ["form_definition_id"] = hold.FormDefinitionId,
        ["form_record_id"] = hold.FormRecordId,
        ["hold_status_name"] = hold.HoldStatusName,
        ["authority_user_id"] = actorUserId,
        ["correlation_id"] = correlationId,
    };

    // Content-stream journal bodies (snake_case canonical JSON; form_record_id is read by the search-access replay).
    private sealed record RecordContentPurgedBody(Guid FormRecordId, long PurgedContentRevision, Guid? PurgedOperationId, Guid RetentionPurgeAuthorizationId, string DispositionBasis, string CategoryName,
        Guid ProposedByAuthorityUserId, Guid? ApprovedByAuthorityUserId, Guid? ApprovedByPlatformOperatorId, DateTimeOffset ContentPurgedOn, Guid CorrelationId);

    private sealed record RecordFieldHistoryDisposedBody(Guid FormRecordId, Guid FieldDefinitionId, long DisposedBeforeContentRevision, Guid? CurrentOperationId, Guid RetentionPurgeAuthorizationId,
        string DispositionBasis, Guid ProposedByAuthorityUserId, Guid? ApprovedByAuthorityUserId, Guid? ApprovedByPlatformOperatorId, DateTimeOffset ContentDisposedOn, Guid CorrelationId);

    private sealed record RecordAttachmentVersionDisposedBody(Guid FormRecordId, Guid FileAttachmentId, int AttachmentVersionNumber, Guid? CurrentOperationId, Guid RetentionPurgeAuthorizationId,
        string DispositionBasis, Guid ProposedByAuthorityUserId, Guid? ApprovedByAuthorityUserId, Guid? ApprovedByPlatformOperatorId, DateTimeOffset ContentDisposedOn, Guid CorrelationId);
}
