using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sessions;
using EnterpriseForms.Integrity.Exports;

namespace AuthorizationAuthority.Application.Features.OrganizationOffboarding;

/// <summary>Configuration section <c>OrganizationOffboarding</c>. Deletion deadlines are organization/legal policy: no value is assumed in code.</summary>
public sealed class OrganizationOffboardingOptions
{
    public const string SectionName = "OrganizationOffboarding";

    /// <summary>How long provider backups keep the organization's data after disposition. Unset: the receipt says the expiry is not configured.</summary>
    public int? ProviderBackupRetentionDays { get; set; }
}

/// <summary>
/// C17 organization offboarding (ADR-PB-013; PB-13 standard; OD-AI-17). An Authority-held, monotonic, crash-resumable state machine:
/// <c>Requested → Verified → Approved → Frozen → Exported → HoldsEvaluated → Revoked → Disposed|Retained → Completed</c>, plus
/// Paused and Failed (both resume to the state they interrupted), Withdrawn (by an owner, before the freeze) and Cancelled (by an
/// operator, before revocation; releases the fence).
/// <list type="bullet">
/// <item><b>Request</b> (business plane): an enabled Organization Owner with fresh step-up. Grants nothing and changes nothing else.</item>
/// <item><b>Stages</b> (platform plane): each decision carries the operator's own single-use signed evidence over the exact stage
/// statement. Verify, Export and EvaluateHolds need one operator; Approve, Freeze, Revoke, AuthorizeDisposition and Complete two distinct
/// active operators (C-105 ceremony). An operator bound in the organization never decides its case.</item>
/// <item><b>Freeze</b> sets the Authority organization write fence (<see cref="OrganizationWriteFence"/>) checked by every content
/// Prepare/Commit and security command; the business database cannot open it.</item>
/// <item><b>Export</b> binds a published, unrevoked <c>FullTenantAuthorized</c> export authorized after the freeze, by job id and
/// manifest digest.</item>
/// <item><b>Revoke</b> removes every active relationship of the organization in one security command (new authorization revision),
/// revokes every session, record unlock and export authorization. Nothing is ever re-granted: from here the case can neither be
/// withdrawn nor cancelled and the fence stays.</item>
/// <item><b>Disposition</b> runs in the business deployment (retention purge engine, organization scope, current legal holds) after two
/// operators authorize it; its count-only report moves the case to Disposed or Retained. No key is deleted: integrity and encryption keys
/// are shared infrastructure and needed to verify retained evidence.</item>
/// <item><b>Complete</b>: two operators sign the receipt (retained classes and statuses); it is anchored in the platform journal.</item>
/// </list>
/// Every transition is one AuthorityDb transaction with a replayable platform journal event (the case rows) and an organization audit
/// mirror; a crash leaves either the previous or the next state, and a retry of a completed stage changes nothing.
/// Lock order: organization row, platform journal head (cases are only changed under the organization lock).
/// </summary>
public sealed partial class OrganizationOffboardingService(
    IAuthorityStore store,
    PlatformOperatorPolicy platformPolicy,
    PlatformOperatorEvidenceVerifier evidenceVerifier,
    PlatformJournal journal,
    FieldSearchApprovalGate stepUp,
    ISecurityAlertSink alerts,
    OrganizationOffboardingOptions options,
    TimeProvider clock,
    IOffboardingExportEvidence exportEvidence)
{
    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255): v2 statements bind the exclusion inventory (Verify, Freeze, Export, Complete) and, for AuthorizeDisposition, the
    /// disposition evidence and the destruction acknowledgement. No v2 statement equals a v1 statement, so an approval given before C-255 never
    /// combines with a new one (and open v1 approvals are invalidated when a decision is recorded).
    /// </summary>
    public const string StatementFormat = "DynamicForms/OrganizationOffboardingStatement/v2";
    private readonly IOffboardingExportEvidence evidencePort = exportEvidence ?? throw new ArgumentNullException(nameof(exportEvidence)); // re-review N8: required, no static fallback
    public const string ReceiptFormat = "DynamicForms/OrganizationOffboardingReceipt/v1";
    public const string RevokeCommandKind = "OffboardOrganizationRevokeAccess";
    public const string FreezeCommandKind = "OffboardOrganizationFreeze";
    public const string FenceReleaseCommandKind = "OffboardOrganizationReleaseFence";
    public const string RevocationReason = "ORGANIZATION_OFFBOARDED";
    public const int MaximumDispositionCategories = 32;
    private const int DefaultPageSize = 15;
    private const int MaximumPageSize = 50;

    // ---- business plane ----

    public async Task<OffboardingStatusResponse> RequestAsync(VerifiedActor actor, OffboardingRequestInput input, string idempotencyKey, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reason = RequireText(input.Reason, "an explanation of 10 to 500 characters is required");
        var key = idempotencyKey?.Trim() ?? string.Empty;
        if (!IdempotencyKeyPattern().IsMatch(key))
        {
            throw AuthorityException.Invalid("Idempotency-Key must be 8..128 characters (letters, digits, '.', '_', ':', '-')");
        }

        OffboardingStatusResponse response;
        OrganizationOffboardingCase created;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var state = await scope.LockOrganizationAsync(input.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            var (binding, graph) = await RequireOwnerAsync(scope, state, actor, cancellationToken).ConfigureAwait(false);
            stepUp.RequireStepUp(input.StepUpEvidence);
            if (state.IntegrityQuarantineEnabled)
            {
                throw AuthorityException.Quarantined("organization quarantined");
            }

            var head = await PlatformJournal.LockHeadAsync(scope, clock, cancellationToken).ConfigureAwait(false);
            await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
            var digest = CanonicalJson.Digest(CanonicalJson.Serialize(new { organization_id = state.OrganizationId, reason, requested_by_user_id = binding.AuthorityUserId }));
            var cases = scope.OrganizationOffboarding;
            if (await cases.FindCaseByIdempotencyKeyAsync(state.OrganizationId, key, cancellationToken).ConfigureAwait(false) is { } previous)
            {
                if (!previous.RequestDigestSha256.AsSpan().SequenceEqual(digest))
                {
                    throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "this idempotency key was already used for a different request");
                }

                return new OffboardingStatusResponse(Status(previous), false, stepUp.ApprovalsOperational, correlationId);
            }

            if (await cases.FindActiveCaseAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false) is not null)
            {
                throw new AuthorityException(AuthorityErrorCodes.OffboardingCaseExists, 409, false, "the organization already has an offboarding case");
            }

            var now = Now();
            var bindings = await scope.GetIdentityBindingsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
            var recipients = bindings.Where(b => b.IdentityBindingEnabled && graph.HasOrganizationRole(state.OrganizationId, b.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
                .Select(b => b.AuthorityUserId).Order().ToList();
            created = new OrganizationOffboardingCase
            {
                OrganizationOffboardingCaseId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                OffboardingStateName = OffboardingStates.Requested,
                RequestedByAuthorityUserId = binding.AuthorityUserId,
                RequestedByIdentityBindingId = binding.IdentityBindingId,
                OffboardingReasonText = reason,
                RequestIdempotencyKey = key,
                RequestDigestSha256 = digest,
                ReceiptRecipientUserIdsJson = JsonSerializer.Serialize(recipients),
                OffboardingRequestedOn = now,
            };
            cases.AddCase(created);
            PlatformJournal.Append(scope, head, "OffboardingRequested", new
            {
                organization_offboarding_case_id = created.OrganizationOffboardingCaseId,
                organization_id = state.OrganizationId,
                requested_by_authority_user_id = binding.AuthorityUserId,
                correlation_id = correlationId,
            }, PlatformStateDelta.Offboarding([created]), now);
            AuditJournal.Append(scope, state, "OffboardingRequested", new
            {
                organization_offboarding_case_id = created.OrganizationOffboardingCaseId,
                requested_by_authority_user_id = binding.AuthorityUserId,
                reason,
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            response = new OffboardingStatusResponse(Status(created), false, stepUp.ApprovalsOperational, correlationId);
        }

        alerts.Raise(new SecurityAlert("OffboardingRequested", "High", created.OrganizationId, created.OrganizationOffboardingCaseId, null,
            $"offboarding requested for organization {created.OrganizationId} by {created.RequestedByAuthorityUserId}", correlationId));
        await TryDeliverAsync(cancellationToken).ConfigureAwait(false);
        return response;
    }

    /// <summary>Any enabled owner (fresh step-up) withdraws the organization's case while it was never frozen.</summary>
    public async Task<OffboardingStatusResponse> WithdrawAsync(VerifiedActor actor, OffboardingWithdrawInput input, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reason = RequireText(input.Reason, "an explanation of 10 to 500 characters is required");
        OffboardingStatusResponse response;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var state = await scope.LockOrganizationAsync(input.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            var (binding, _) = await RequireOwnerAsync(scope, state, actor, cancellationToken).ConfigureAwait(false);
            stepUp.RequireStepUp(input.StepUpEvidence);
            var head = await PlatformJournal.LockHeadAsync(scope, clock, cancellationToken).ConfigureAwait(false);
            await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
            var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(input.CaseId, cancellationToken).ConfigureAwait(false);
            if (offboardingCase is null || offboardingCase.OrganizationId != state.OrganizationId)
            {
                throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            }

            if (OffboardingStates.IsTerminal(offboardingCase.OffboardingStateName))
            {
                throw new AuthorityException(AuthorityErrorCodes.OffboardingStageNotAvailable, 409, false, "the case is closed");
            }

            if (offboardingCase.OffboardingFrozenOn is not null)
            {
                throw new AuthorityException(AuthorityErrorCodes.OffboardingIrreversible, 409, false, "the organization is frozen; only the platform operators can cancel the case before access is revoked");
            }

            var now = Now();
            var approvals = await scope.OrganizationOffboarding.GetApprovalsAsync(offboardingCase.OrganizationOffboardingCaseId, cancellationToken).ConfigureAwait(false);
            var closing = CloseOpenApprovals(approvals, PlatformApprovalClosureReasons.RequestCancelled, now);
            offboardingCase.OffboardingStateName = OffboardingStates.Withdrawn;
            offboardingCase.InterruptedStateName = null;
            offboardingCase.CaseClosedOn = now;
            offboardingCase.CaseClosureReasonName = OffboardingClosureReasons.WithdrawnByOwner;
            offboardingCase.ClosureJustificationText = reason;
            offboardingCase.ClosedByAuthorityUserId = binding.AuthorityUserId;
            offboardingCase.CaseRowRevision++;
            PlatformJournal.Append(scope, head, "OffboardingWithdrawn", new
            {
                organization_offboarding_case_id = offboardingCase.OrganizationOffboardingCaseId,
                organization_id = state.OrganizationId,
                withdrawn_by_authority_user_id = binding.AuthorityUserId,
                invalidated_approvals = closing.Select(a => a.OrganizationOffboardingApprovalId),
                correlation_id = correlationId,
            }, PlatformStateDelta.Offboarding([offboardingCase], closing), now);
            AuditJournal.Append(scope, state, "OffboardingWithdrawn", new { organization_offboarding_case_id = offboardingCase.OrganizationOffboardingCaseId, withdrawn_by_authority_user_id = binding.AuthorityUserId, reason, correlation_id = correlationId }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            response = new OffboardingStatusResponse(Status(offboardingCase), true, stepUp.ApprovalsOperational, correlationId);
        }

        await TryDeliverAsync(cancellationToken).ConfigureAwait(false);
        return response;
    }

    /// <summary>
    /// The organization's latest case for an enabled owner, or for an owner named on the case when it was requested (they keep this view
    /// after revocation). Anyone else: not found.
    /// </summary>
    public async Task<OffboardingStatusResponse> GetStatusAsync(VerifiedActor actor, OffboardingStatusQuery query, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(query.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var latest = await scope.OrganizationOffboarding.FindLatestCaseAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        var (_, isOwner) = await ReaderAsync(scope, state, actor, latest, cancellationToken).ConfigureAwait(false);
        var canRequest = isOwner && (latest is null || latest.OffboardingStateName is OffboardingStates.Withdrawn or OffboardingStates.Cancelled);
        return new OffboardingStatusResponse(latest is null ? null : Status(latest), canRequest, stepUp.ApprovalsOperational, correlationId);
    }

    /// <summary>
    /// The signed receipt of a completed case, for an enabled owner or an owner named on the case (PB13-26). Every read and every refusal
    /// of a bound member is recorded on the organization's audit stream before the answer (fail closed).
    /// </summary>
    public async Task<OffboardingReceipt> GetReceiptAsync(VerifiedActor actor, OffboardingReceiptQuery query, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(actor);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(query.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(query.CaseId, cancellationToken).ConfigureAwait(false);
        if (offboardingCase is not null && offboardingCase.OrganizationId != state.OrganizationId)
        {
            offboardingCase = null;
        }

        try
        {
            await ReaderAsync(scope, state, actor, offboardingCase, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityException ex) when (ex.ErrorCode == AuthorityErrorCodes.NotFound)
        {
            // PB13-26: a refused receipt read is evidence; the caller learns nothing more than not found.
            AuditJournal.Append(scope, state, "OffboardingReceiptAccessDenied", new
            {
                organization_offboarding_case_id = query.CaseId,
                actor_issuer_uri = actor.IssuerUri,
                actor_subject_identifier = actor.SubjectIdentifier,
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            alerts.Raise(new SecurityAlert("OffboardingReceiptAccessDenied", "Medium", state.OrganizationId, query.CaseId, null, "an offboarding receipt read was refused", correlationId));
            throw;
        }

        if (offboardingCase is null || offboardingCase.OffboardingStateName != OffboardingStates.Completed || offboardingCase.ReceiptJson is null)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false, "the case has no receipt yet");
        }

        var binding = await scope.FindIdentityBindingAsync(state.OrganizationId, actor.IssuerUri, actor.SubjectIdentifier, cancellationToken).ConfigureAwait(false);
        AuditJournal.Append(scope, state, "OffboardingReceiptRead", new
        {
            organization_offboarding_case_id = offboardingCase.OrganizationOffboardingCaseId,
            read_by_authority_user_id = binding?.AuthorityUserId,
            receipt_sha256 = Convert.ToHexStringLower(offboardingCase.ReceiptSha256 ?? []),
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await ReceiptAsync(scope, offboardingCase, correlationId, cancellationToken).ConfigureAwait(false);
    }

    // ---- business workload: disposition ----

    /// <summary>
    /// The cases whose disposition the business worker may run now. BL-DOCSEC-01 DS-2a (C-255): every candidate's bound disposition evidence is
    /// revalidated against the Authority's current state first (<see cref="OffboardingDispositionEvidence.MismatchAsync"/>); a case authorized
    /// before C-255 or whose evidence no longer matches is moved to Failed (its evidence invalidated, so two operators must authorize the
    /// disposition again after the cause is resolved) and is not returned.
    /// </summary>
    public async Task<OffboardingDispositionPending> GetPendingDispositionsAsync(OffboardingDispositionPendingQuery query, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit ?? 10, 1, 50);
        List<OrganizationOffboardingCase> cases;
        var refused = new List<(Guid CaseId, Guid OrganizationId)>();
        var items = new List<OffboardingDispositionPendingItem>();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            cases = await scope.OrganizationOffboarding.GetCasesAwaitingDispositionAsync(limit, cancellationToken).ConfigureAwait(false);
            foreach (var c in cases)
            {
                if (await OffboardingDispositionEvidence.MismatchAsync(scope, c, evidencePort, cancellationToken).ConfigureAwait(false) is null)
                {
                    items.Add(new OffboardingDispositionPendingItem(c.OrganizationOffboardingCaseId, c.OrganizationId, c.DispositionAuthorizedOn!.Value, c.ExportJobId));
                }
                else
                {
                    refused.Add((c.OrganizationOffboardingCaseId, c.OrganizationId));
                }
            }
        }

        foreach (var (caseId, organizationId) in refused)
        {
            await FailOnEvidenceMismatchAsync(caseId, organizationId, correlationId, cancellationToken).ConfigureAwait(false);
        }

        return new OffboardingDispositionPending(items, correlationId);
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a: re-checks a case's disposition evidence under the organization lock and, when it does not match (or predates C-255),
    /// invalidates it and moves the case to Failed for manual review (journal, audit and a critical alert). Nothing is disposed meanwhile: the
    /// retention engine refuses a case whose evidence is not current.
    /// </summary>
    private async Task FailOnEvidenceMismatchAsync(Guid caseId, Guid organizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        string? code;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false);
            var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(caseId, cancellationToken).ConfigureAwait(false);
            if (state is null || offboardingCase is null || offboardingCase.OrganizationId != organizationId || offboardingCase.OffboardingStateName != OffboardingStates.Revoked
                || offboardingCase.DispositionAuthorizedOn is null || offboardingCase.DispositionReportJson is not null)
            {
                return;
            }

            code = await OffboardingDispositionEvidence.MismatchAsync(scope, offboardingCase, evidencePort, cancellationToken).ConfigureAwait(false);
            if (code is null)
            {
                return;
            }

            var head = await PlatformJournal.LockHeadAsync(scope, clock, cancellationToken).ConfigureAwait(false);
            await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
            var now = Now();
            InvalidateDispositionEvidence(offboardingCase, code, now);
            offboardingCase.InterruptedStateName = offboardingCase.OffboardingStateName;
            offboardingCase.OffboardingStateName = OffboardingStates.Failed;
            offboardingCase.LastFailureCode = code;
            offboardingCase.LastFailureOn = now;
            offboardingCase.CaseRowRevision++;
            var approvals = await scope.OrganizationOffboarding.GetApprovalsAsync(caseId, cancellationToken).ConfigureAwait(false);
            var closing = CloseOpenApprovals(approvals, PlatformApprovalClosureReasons.RequestChanged, now);
            PlatformJournal.Append(scope, head, "OffboardingDispositionEvidenceInvalidated", new
            {
                organization_offboarding_case_id = caseId,
                organization_id = organizationId,
                invalidation_code = offboardingCase.DispositionEvidenceInvalidationCode,
                failure_code = code,
                disposition_evidence_generation = offboardingCase.DispositionEvidenceGeneration,
                invalidated_approvals = closing.Select(a => a.OrganizationOffboardingApprovalId),
                correlation_id = correlationId,
            }, PlatformStateDelta.Offboarding([offboardingCase], closing), now);
            AuditJournal.Append(scope, state, "OffboardingDispositionEvidenceInvalidated", new
            {
                organization_offboarding_case_id = caseId,
                invalidation_code = offboardingCase.DispositionEvidenceInvalidationCode,
                failure_code = code,
                disposition_evidence_generation = offboardingCase.DispositionEvidenceGeneration,
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        alerts.Raise(new SecurityAlert("OffboardingDispositionEvidenceInvalidated", "Critical", organizationId, caseId, null,
            "offboarding disposition evidence did not match the Authority's state (" + code + "); the case failed for manual review and nothing is disposed until two operators authorize the disposition again", correlationId));
        await TryDeliverAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>BL-DOCSEC-01 DS-2a: marks the case's current disposition evidence generation invalidated (a generation-0 legacy authorization included).</summary>
    private static void InvalidateDispositionEvidence(OrganizationOffboardingCase c, string reason, DateTimeOffset now)
    {
        c.DispositionEvidenceInvalidatedGeneration = c.DispositionEvidenceGeneration;
        c.DispositionEvidenceInvalidatedOn = now;
        c.DispositionEvidenceInvalidationCode = OffboardingEvidenceInvalidationCodes.InvalidationCodeOf(reason); // the column's admitted codes
    }

    /// <summary>
    /// The retention worker's count-only disposition report (retention purge engine, organization scope; the worker-only credential). Accepted
    /// once for a Revoked case whose disposition two operators authorized; an identical repeat is a replay, a different one is refused. The
    /// Authority first verifies the report against its own facts (C17-M3): every required category is present, the record counts match the
    /// registered records and the purges it accepted under the case, attachment and history disposals match its records, the Authority-held
    /// holds still match the evaluated snapshot and nothing was deleted under an organization hold. Any mismatch moves the case to Failed for
    /// manual review (never Disposed). Otherwise holds or manual-review exceptions make the case Retained, else Disposed.
    /// </summary>
    public async Task<OffboardingDispositionReportResult> ReportDispositionAsync(Guid caseId, OffboardingDispositionReportInput input, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reportJson = DispositionReport(input.Categories);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(input.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(caseId, cancellationToken).ConfigureAwait(false);
        if (offboardingCase is null || offboardingCase.OrganizationId != state.OrganizationId)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (offboardingCase.DispositionReportJson is { } recorded)
        {
            return string.Equals(recorded, reportJson, StringComparison.Ordinal) && input.IsComplete
                ? new OffboardingDispositionReportResult(caseId, offboardingCase.OffboardingStateName, true, correlationId)
                : throw new AuthorityException(AuthorityErrorCodes.OffboardingDispositionReportInvalid, 422, false, "a different disposition report was already recorded");
        }

        if (offboardingCase.OffboardingStateName != OffboardingStates.Revoked || offboardingCase.DispositionAuthorizedOn is null
            || (offboardingCase.DispositionEvidenceGeneration > 0 && !OffboardingStages.DispositionAuthorized(offboardingCase)))
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingStageNotAvailable, 409, false, "the case does not await a disposition report");
        }

        if (!input.IsComplete)
        {
            return new OffboardingDispositionReportResult(caseId, offboardingCase.OffboardingStateName, false, correlationId);
        }

        var head = await PlatformJournal.LockHeadAsync(scope, clock, cancellationToken).ConfigureAwait(false);
        await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
        var now = Now();
        var categories = input.Categories ?? [];
        // BL-DOCSEC-01 DS-2a (C-255): the disposition evidence two operators bound is revalidated against the Authority's state at the report too.
        var evidenceMismatch = await OffboardingDispositionEvidence.MismatchAsync(scope, offboardingCase, evidencePort, cancellationToken).ConfigureAwait(false);
        var verification = await VerifyDispositionReportAsync(scope, offboardingCase, categories, evidenceMismatch, cancellationToken).ConfigureAwait(false);
        offboardingCase.DispositionVerificationJson = verification.Json;
        offboardingCase.CaseRowRevision++;
        if (verification.Mismatches.Count > 0)
        {
            // C17-M3: never Disposed on an unverifiable report. The report is not recorded; the case waits for manual review (an operator
            // can resume it to Revoked once the cause is resolved, and the engine reports again).
            offboardingCase.InterruptedStateName = offboardingCase.OffboardingStateName;
            offboardingCase.OffboardingStateName = OffboardingStates.Failed;
            offboardingCase.LastFailureCode = "DISPOSITION_REPORT_MISMATCH";
            offboardingCase.LastFailureOn = now;
            if (evidenceMismatch is not null)
            {
                // The bound evidence no longer holds: two operators authorize the disposition again (fresh acknowledgement) once resolved.
                InvalidateDispositionEvidence(offboardingCase, evidenceMismatch, now);
            }
            PlatformJournal.Append(scope, head, "OffboardingDispositionReportRejected", new
            {
                organization_offboarding_case_id = caseId,
                organization_id = state.OrganizationId,
                report_sha256 = Convert.ToHexStringLower(CanonicalJson.Digest(reportJson)),
                verification_sha256 = Convert.ToHexStringLower(CanonicalJson.Digest(verification.Json)),
                mismatches = verification.Mismatches,
                correlation_id = correlationId,
            }, PlatformStateDelta.Offboarding([offboardingCase]), now);
            AuditJournal.Append(scope, state, "OffboardingDispositionReportRejected", new { organization_offboarding_case_id = caseId, mismatches = verification.Mismatches, categories, correlation_id = correlationId }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            alerts.Raise(new SecurityAlert("OffboardingDispositionReportRejected", "Critical", state.OrganizationId, caseId, null,
                "offboarding disposition report did not match the Authority's facts: " + string.Join(",", verification.Mismatches), correlationId));
            await TryDeliverAsync(cancellationToken).ConfigureAwait(false);
            return new OffboardingDispositionReportResult(caseId, offboardingCase.OffboardingStateName, false, correlationId);
        }

        // C17 re-review R-2: anything not deleted outside the designated evidence classes keeps the case Retained (never Disposed).
        var retained = categories.Any(c => !OffboardingDispositionCategories.DesignatedEvidence.Contains(c.CategoryName)
                                           && (c.RetainedByLegalHoldCount > 0 || c.ExceptionRequiresManualReviewCount > 0 || c.RetainedByImmutableAuditPolicyCount > 0));
        offboardingCase.DispositionReportJson = reportJson;
        offboardingCase.DispositionReportedOn = now;
        offboardingCase.OffboardingStateName = retained ? OffboardingStates.Retained : OffboardingStates.Disposed;
        PlatformJournal.Append(scope, head, "OffboardingDispositionReported", new
        {
            organization_offboarding_case_id = caseId,
            organization_id = state.OrganizationId,
            outcome = offboardingCase.OffboardingStateName,
            report_sha256 = Convert.ToHexStringLower(CanonicalJson.Digest(reportJson)),
            correlation_id = correlationId,
        }, PlatformStateDelta.Offboarding([offboardingCase]), now);
        AuditJournal.Append(scope, state, "OffboardingDispositionReported", new { organization_offboarding_case_id = caseId, outcome = offboardingCase.OffboardingStateName, categories, correlation_id = correlationId }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        alerts.Raise(new SecurityAlert("OffboardingDispositionReported", "High", state.OrganizationId, caseId, null, $"offboarding disposition reported ({offboardingCase.OffboardingStateName})", correlationId));
        await TryDeliverAsync(cancellationToken).ConfigureAwait(false);
        return new OffboardingDispositionReportResult(caseId, offboardingCase.OffboardingStateName, true, correlationId);
    }

    // ---- platform plane ----

    public async Task<OffboardingPage> SearchAsync(VerifiedActor actor, OffboardingSearchRequest input, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        platformPolicy.RequireOperational();
        var status = string.IsNullOrWhiteSpace(input.Status) || input.Status == "All" ? "All" : input.Status.Trim();
        if (status != "All" && !OffboardingStates.All.Contains(status))
        {
            throw AuthorityException.Invalid("unknown status");
        }

        var limit = input.Limit ?? DefaultPageSize;
        if (limit is < 1 or > MaximumPageSize)
        {
            throw AuthorityException.Invalid($"limit must be 1..{MaximumPageSize}");
        }

        var after = ParseCursor(input.Cursor);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var head = await PlatformJournal.LockHeadAsync(scope, clock, cancellationToken).ConfigureAwait(false);
        await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
        await PlatformOperatorAccess.ResolveActiveAsync(scope, actor, cancellationToken).ConfigureAwait(false);
        var cases = await scope.OrganizationOffboarding.SearchCasesAsync(status == "All" ? null : status, after, limit + 1, cancellationToken).ConfigureAwait(false);
        var items = new List<OffboardingListItem>();
        foreach (var c in cases.Take(limit))
        {
            var organization = await scope.ReadOrganizationAsync(c.OrganizationId, cancellationToken).ConfigureAwait(false);
            var approvals = await scope.OrganizationOffboarding.GetApprovalsAsync(c.OrganizationOffboardingCaseId, cancellationToken).ConfigureAwait(false);
            var next = NextStage(c);
            items.Add(new OffboardingListItem(c.OrganizationOffboardingCaseId, c.OrganizationId, organization?.OrganizationDisplayName ?? string.Empty, c.OffboardingStateName, next,
                next is null ? 0 : approvals.Count(a => a.OffboardingStageName == next && a.ApprovalStateName == OnboardingApprovalStates.Valid), next is null ? 0 : OffboardingStages.RequiredApprovals(next),
                c.OffboardingRequestedOn, c.CaseRowRevision));
        }

        var nextCursor = cases.Count > limit ? Cursor(cases[limit - 1]) : null;
        return new OffboardingPage(items, nextCursor, limit, status, platformPolicy.Assurance, correlationId);
    }

    /// <summary>
    /// The case with its approvals, revocation counts and receipt digest. Recorded on the organization's audit stream before it is returned.
    /// BL-DOCSEC-01 DS-2a (C-255, review B2): while Verify or Freeze is open the detail carries the Authority's current preview; while Export is
    /// open and the operator names the export (<paramref name="exportJobId"/>), the binding inventory that export would bind. Visible only to an
    /// active platform operator (the platform plane's operator assertion; never to the organization's users).
    /// </summary>
    public async Task<OffboardingCaseDetail> GetDetailAsync(VerifiedActor actor, Guid caseId, Guid correlationId, CancellationToken cancellationToken, Guid? exportJobId = null)
    {
        platformPolicy.RequireOperational();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var located = await scope.OrganizationOffboarding.FindCaseAsync(caseId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var state = await scope.LockOrganizationAsync(located.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var head = await PlatformJournal.LockHeadAsync(scope, clock, cancellationToken).ConfigureAwait(false);
        await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
        var me = await PlatformOperatorAccess.ResolveActiveAsync(scope, actor, cancellationToken).ConfigureAwait(false);
        AuditJournal.Append(scope, state, "OffboardingCaseViewed", new { organization_offboarding_case_id = caseId, platform_operator_id = me.PlatformOperatorId, correlation_id = correlationId }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await DetailAsync(scope, state, located, me, correlationId, cancellationToken, exportJobId).ConfigureAwait(false);
    }

    private sealed record DecisionContext(IAuthorityScope Scope, PlatformJournalHead Head, OrganizationAuthorizationState State, PlatformOperator Me, OrganizationOffboardingCase Case,
        List<OrganizationOffboardingApproval> Approvals, OffboardingDecisionRequest Input, string Decision, string? Stage, string Justification, DateTimeOffset Now, Guid CorrelationId, TimeProvider Clock)
    {
        /// <summary>
        /// BL-DOCSEC-01 DS-2a (C-255, review B2): the inventory the approvers of the open stage review (the Verify/Freeze preview, the Export
        /// binding inventory, the AuthorizeDisposition and Complete binding inventory), set as soon as it is computed so a refused review
        /// (dry run) still shows it.
        /// </summary>
        public OffboardingExclusionInventoryView? StageInventory { get; set; }
    }

    /// <summary>A validated decision: the statement it binds and the inputs it carries (nothing is changed yet).</summary>
    /// <remarks>
    /// BL-DOCSEC-01 DS-2a (C-255): <c>Preview</c> is the Verify/Freeze preview stored when the stage completes; <c>Inventory</c> the binding
    /// exclusion inventory stored at Export (or at AuthorizeDisposition for a case exported before C-255); <c>InventorySha256</c> and
    /// <c>AcknowledgementRequired</c> the inventory an AuthorizeDisposition binds; <c>DispositionEvidenceSha256</c> the evidence digest its
    /// statement binds; <c>DestructionAcknowledged</c> the operator's explicit acknowledgement.
    /// </remarks>
    private sealed record Plan(string StatementJson, string StatementSha256, ExportAuthorization? Export, string? ReceiptJson,
        OffboardingExclusionInventory.Computed? Preview = null, OffboardingExclusionInventory.Computed? Inventory = null, byte[]? InventorySha256 = null,
        bool? AcknowledgementRequired = null, byte[]? DispositionEvidenceSha256 = null, bool DestructionAcknowledged = false);

    /// <summary>The refusal codes that mean the evidence an open AuthorizeDisposition or Complete approval bound no longer holds.</summary>
    private static readonly HashSet<string> EvidenceChangedCodes = new(StringComparer.Ordinal)
    {
        AuthorityErrorCodes.OffboardingExclusionInventoryChanged, AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, AuthorityErrorCodes.OffboardingExportNotVerified,
    };

    public async Task<OffboardingDecisionResponse> DecideAsync(VerifiedActor actor, Guid caseId, OffboardingDecisionRequest input, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        platformPolicy.RequireOperational();
        var decision = input.Decision?.Trim() ?? string.Empty;
        if (!OffboardingDecisions.All.Contains(decision))
        {
            throw AuthorityException.Invalid("decision must be approve, withdraw, pause, resume, fail or cancel");
        }

        var justification = PlatformOperatorAccess.RequireJustification(input.Justification);
        var grantDirection = decision is OffboardingDecisions.Approve or OffboardingDecisions.Resume;
        if (grantDirection)
        {
            await TryDeliverAsync(cancellationToken).ConfigureAwait(false);
        }

        OffboardingDecisionResponse response;
        SecurityAlert? alert = null;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var located = await scope.OrganizationOffboarding.FindCaseAsync(caseId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            var state = await scope.LockOrganizationAsync(located.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            var head = await PlatformJournal.LockHeadAsync(scope, clock, cancellationToken).ConfigureAwait(false);
            await journal.EnsureCurrentAsync(scope, head, grantDirection && !input.DryRun, correlationId, cancellationToken).ConfigureAwait(false);
            var me = await PlatformOperatorAccess.ResolveActiveAsync(scope, actor, cancellationToken).ConfigureAwait(false);
            var offboardingCase = await scope.OrganizationOffboarding.FindCaseAsync(caseId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            var approvals = await scope.OrganizationOffboarding.GetApprovalsAsync(caseId, cancellationToken).ConfigureAwait(false);
            var stage = string.IsNullOrWhiteSpace(input.Stage) ? null : input.Stage.Trim();
            var c = new DecisionContext(scope, head, state, me, offboardingCase, approvals, input, decision, stage, justification, Now(), correlationId, clock);
            Plan plan;
            try
            {
                plan = await ValidateAsync(c, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityException ex) when (input.DryRun)
            {
                return new OffboardingDecisionResponse(true, false, ex.ErrorCode, ex.Detail, caseId, offboardingCase.OrganizationId, decision, stage, string.Empty, string.Empty, "Refused", null, null, correlationId,
                    c.StageInventory);
            }
            catch (AuthorityException ex)
            {
                if (decision == OffboardingDecisions.Approve && stage is OffboardingStages.AuthorizeDisposition or OffboardingStages.Complete && EvidenceChangedCodes.Contains(ex.ErrorCode)
                    && !await BoundEvidenceHoldsAsync(scope, offboardingCase, cancellationToken).ConfigureAwait(false))
                {
                    // BL-DOCSEC-01 DS-2a (C-255): the export, its publication evidence or the exclusion inventory changed after an operator
                    // approved; those approvals were given against evidence that no longer holds, so they are invalidated (fresh approvals needed).
                    // A refusal caused only by the operator's own input (a wrong acknowledged digest) leaves the other operators' approvals open.
                    InvalidateEvidenceBoundApprovals(scope, head, state, offboardingCase, approvals, ex.ErrorCode, correlationId, c.Now);
                }

                await PlatformOperatorRegistryService.RecordRefusalAsync(scope, head, me, decision, PlatformOperationKinds.OrganizationOffboarding, caseId, ex, correlationId, c.Now, cancellationToken).ConfigureAwait(false);
                throw;
            }

            if (input.DryRun)
            {
                return new OffboardingDecisionResponse(true, true, null, null, caseId, offboardingCase.OrganizationId, decision, stage, plan.StatementJson, plan.StatementSha256, "Eligible", null, null, correlationId,
                    c.StageInventory);
            }

            VerifiedOperatorEvidence evidence;
            try
            {
                if (!string.Equals(input.ExpectedStatementSha256?.Trim(), plan.StatementSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AuthorityException(AuthorityErrorCodes.ApprovalStatementChanged, 409, false, "the case is not the one that was reviewed; review it again");
                }

                evidence = evidenceVerifier.Verify(me, input.EvidenceKind, input.Evidence, new OperatorEvidenceBinding(decision, PlatformOperationKinds.OrganizationOffboarding, caseId, offboardingCase.OrganizationId,
                    plan.StatementSha256, PlatformOperatorEvidenceVerifier.JustificationSha256(justification)), c.Now);
                await PlatformOperatorAccess.RequireUnusedAsync(scope, evidence, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityException ex)
            {
                await PlatformOperatorRegistryService.RecordRefusalAsync(scope, head, me, decision, PlatformOperationKinds.OrganizationOffboarding, caseId, ex, correlationId, c.Now, cancellationToken).ConfigureAwait(false);
                throw;
            }

            // Nothing below refuses: every check ran above, so a change is never committed together with a refusal.
            var use = PlatformOperatorAccess.EvidenceUse(evidence, me.PlatformOperatorId, decision, c.Now);
            scope.AddPlatformEvidenceUse(use);
            var outcome = await ApplyAsync(c, plan, evidence, cancellationToken).ConfigureAwait(false);
            offboardingCase.CaseRowRevision++;
            PlatformJournal.Append(scope, head, outcome.EventKind, new
            {
                organization_offboarding_case_id = caseId,
                organization_id = offboardingCase.OrganizationId,
                platform_operator_id = me.PlatformOperatorId,
                decision,
                stage,
                outcome = outcome.Outcome,
                state = offboardingCase.OffboardingStateName,
                statement_sha256 = plan.StatementSha256,
                evidence_sha256 = Convert.ToHexStringLower(evidence.EvidenceSha256),
                approval_assurance = platformPolicy.Assurance,
                detail = outcome.Detail,
                invalidated_approvals = outcome.InvalidatedIds,
                correlation_id = correlationId,
            }, PlatformStateDelta.Offboarding([offboardingCase], outcome.Approvals, [use]), c.Now);
            AuditJournal.Append(scope, state, outcome.EventKind, new
            {
                organization_offboarding_case_id = caseId,
                platform_operator_id = me.PlatformOperatorId,
                decision,
                stage,
                outcome = outcome.Outcome,
                state = offboardingCase.OffboardingStateName,
                detail = outcome.Detail,
                invalidated_approvals = outcome.InvalidatedIds,
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            alert = outcome.Alert;
            // The stage's inventory is reused for the detail while the same stage stays open (no second enumeration under the lock).
            var reuse = stage is not null && NextStage(offboardingCase) == stage ? c.StageInventory : null;
            var detail = await DetailAsync(scope, state, offboardingCase, me, correlationId, cancellationToken, input.ExportJobId, reuse).ConfigureAwait(false);
            response = new OffboardingDecisionResponse(false, true, null, null, caseId, offboardingCase.OrganizationId, decision, stage, plan.StatementJson, plan.StatementSha256, outcome.Outcome, detail, null, correlationId,
                c.StageInventory, outcome.InvalidatedIds);
        }

        if (alert is not null)
        {
            alerts.Raise(alert);
        }

        var archiveState = await TryDeliverAsync(cancellationToken).ConfigureAwait(false);
        return response with { ArchiveState = archiveState };
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255): closes the open AuthorizeDisposition and Complete approvals (their bound evidence changed) and records it on
    /// the platform journal (replayable) and in the organization's audit stream; the caller's refusal commits it.
    /// </summary>
    private void InvalidateEvidenceBoundApprovals(IAuthorityScope scope, PlatformJournalHead head, OrganizationAuthorizationState state, OrganizationOffboardingCase offboardingCase,
        List<OrganizationOffboardingApproval> approvals, string code, Guid correlationId, DateTimeOffset now)
    {
        var stale = approvals.Where(a => a.ApprovalStateName == OnboardingApprovalStates.Valid && a.OffboardingStageName is OffboardingStages.AuthorizeDisposition or OffboardingStages.Complete).ToList();
        if (stale.Count == 0)
        {
            return;
        }

        foreach (var approval in stale)
        {
            Close(approval, OnboardingApprovalStates.Invalidated, PlatformApprovalClosureReasons.RequestChanged, now);
        }

        offboardingCase.CaseRowRevision++;
        var details = new
        {
            organization_offboarding_case_id = offboardingCase.OrganizationOffboardingCaseId,
            organization_id = offboardingCase.OrganizationId,
            invalidation_code = code,
            invalidated_approvals = stale.Count,
            correlation_id = correlationId,
        };
        PlatformJournal.Append(scope, head, "OffboardingApprovalsInvalidated", details, PlatformStateDelta.Offboarding([offboardingCase], stale, []), now);
        AuditJournal.Append(scope, state, "OffboardingApprovalsInvalidated", details, clock);
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255): the case's binding inventory as a decision may use it now: the stored one, verified against its digest, its
    /// completeness and the bound export's current publication evidence (<c>Computed</c> null); or, for a case exported before C-255 (none
    /// stored), the one computed now from the bound export's publication evidence (returned in <c>Computed</c>, for AuthorizeDisposition to
    /// store). Fails closed when the export or its evidence is missing or changed. The caller checks the retained-version evidence.
    /// </summary>
    private async Task<(OffboardingInventorySummary Summary, OffboardingExclusionInventory.Computed? Computed)> CurrentBindingInventoryAsync(DecisionContext c, CancellationToken cancellationToken)
    {
        if (c.Case.ExclusionInventoryJson is not null)
        {
            return (await OffboardingDispositionEvidence.RequireBoundInventoryCurrentAsync(c.Scope, c.Case, evidencePort, cancellationToken).ConfigureAwait(false), null);
        }

        if (c.Case.ExportJobId is not { } legacyJobId)
        {
            throw AuthorityOffboardingExportEvidence.Unavailable("the case has no bound export");
        }

        var evidence = await evidencePort.GetAsync(c.Scope, c.Case.OrganizationId, legacyJobId, cancellationToken).ConfigureAwait(false);
        if (c.Case.ExportManifestSha256 is not { } boundManifest || evidence.ExportAuthorizationId != c.Case.ExportAuthorizationId
            || evidence.ExportManifestSha256 != Convert.ToHexStringLower(boundManifest))
        {
            throw OffboardingDispositionEvidence.Changed("the bound export's publication evidence differs from the export the case bound");
        }

        var computed = await OffboardingExclusionInventory.BindingAsync(c.Scope, c.Case.OrganizationId, c.Case.OrganizationOffboardingCaseId, evidence, cancellationToken).ConfigureAwait(false);
        return (computed.Summary, computed);
    }

    /// <summary>BL-DOCSEC-01 DS-2a (C-255): whether the case's export binding and exclusion inventory still match the Authority's state.</summary>
    private async Task<bool> BoundEvidenceHoldsAsync(IAuthorityScope scope, OrganizationOffboardingCase c, CancellationToken cancellationToken)
    {
        try
        {
            if (c.ExclusionInventoryJson is not null)
            {
                await OffboardingDispositionEvidence.RequireBoundInventoryCurrentAsync(scope, c, evidencePort, cancellationToken).ConfigureAwait(false);
                return true;
            }

            if (c.ExportJobId is not { } jobId || c.ExportManifestSha256 is not { } manifest)
            {
                return false;
            }

            var evidence = await evidencePort.GetAsync(scope, c.OrganizationId, jobId, cancellationToken).ConfigureAwait(false);
            return evidence.ExportAuthorizationId == c.ExportAuthorizationId && evidence.ExportManifestSha256 == Convert.ToHexStringLower(manifest);
        }
        catch (AuthorityException)
        {
            return false;
        }
    }

    private async Task<Plan> ValidateAsync(DecisionContext c, CancellationToken cancellationToken)
    {
        var bindings = await c.Scope.GetIdentityBindingsAsync(c.Case.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (bindings.Any(b => b.IdentityIssuerUri == c.Me.OperatorIssuerUri && b.IdentitySubjectIdentifier == c.Me.OperatorSubjectIdentifier))
        {
            throw new AuthorityException(AuthorityErrorCodes.OperatorConflictOfInterest, 403, false, "you belong to this organization, so other operators must decide its offboarding");
        }

        var state = c.Case.OffboardingStateName;
        if (OffboardingStates.IsTerminal(state))
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingStageNotAvailable, 409, false, "the case is closed");
        }

        ExportAuthorization? export = null;
        string? receiptJson = null;
        OffboardingExclusionInventory.Computed? preview = null;
        OffboardingExclusionInventory.Computed? inventoryToStore = null;
        OffboardingInventorySummary? inventory = null;
        byte[]? inventorySha = null;
        bool? acknowledgementRequired = null;
        byte[]? evidenceSha = null;
        var acknowledged = false;
        switch (c.Decision)
        {
            case OffboardingDecisions.Approve:
            {
                var next = NextStage(c.Case);
                if (c.Stage == OffboardingStages.ReevaluateHolds)
                {
                    // C17 re-review R-4: an out-of-line, two-operator re-evaluation (it never moves the case's state).
                    if (!OffboardingStages.CanReevaluateHolds(c.Case))
                    {
                        throw new AuthorityException(AuthorityErrorCodes.OffboardingStageNotAvailable, 409, false, "the holds can be re-evaluated only at HoldsEvaluated or Revoked, before the disposition is reported");
                    }

                    next = OffboardingStages.ReevaluateHolds;
                }
                else if (next is null || c.Stage != next)
                {
                    throw new AuthorityException(AuthorityErrorCodes.OffboardingStageNotAvailable, 409, false, next is null ? "the case awaits no operator stage now" : $"the case awaits {next}");
                }

                if (c.Approvals.Any(a => a.OffboardingStageName == next && a.PlatformOperatorId == c.Me.PlatformOperatorId && a.ApprovalStateName == OnboardingApprovalStates.Valid))
                {
                    throw new AuthorityException(AuthorityErrorCodes.OperatorAlreadyApproved, 409, false, "you already approved this stage; a different operator must approve it");
                }

                if (next is OffboardingStages.Verify or OffboardingStages.Freeze)
                {
                    // BL-DOCSEC-01 DS-2a (C-255, review B2): the Authority's preview of what a governance export would withhold or exclude, and what
                    // the disposition would destroy, now. The approvers see it in the review and in the case detail; its digest and counts are
                    // bound in the statement, labelled a preview (an approval given against another preview does not combine with this one), and
                    // it is stored when the stage completes. A preview authorizes no destruction.
                    preview = await OffboardingExclusionInventory.PreviewAsync(c.Scope, c.State, c.Case.OrganizationOffboardingCaseId, c.Now, cancellationToken).ConfigureAwait(false);
                    c.StageInventory = InventoryView(preview.Json, preview.Sha256, false);
                }
                else if (next == OffboardingStages.Export)
                {
                    export = await VerifyExportAsync(c, cancellationToken).ConfigureAwait(false);
                    // BL-DOCSEC-01 DS-2a (C-255): the binding exclusion inventory, from the export's Authority publication evidence, shown to the
                    // Export approver before approval (review B2). Review B1: an inventory whose retained-version evidence is not Authority-verified
                    // is never bound (it is written once, and an unverified one could never authorize the disposition: the case would be stranded
                    // after revocation); the case stays Frozen, where it can still be cancelled, until the evidence is verified.
                    var evidence = await evidencePort.GetAsync(c.Scope, c.Case.OrganizationId, export.ExportJobId, cancellationToken).ConfigureAwait(false);
                    inventoryToStore = await OffboardingExclusionInventory.BindingAsync(c.Scope, c.Case.OrganizationId, c.Case.OrganizationOffboardingCaseId, evidence, cancellationToken).ConfigureAwait(false);
                    c.StageInventory = InventoryView(inventoryToStore.Json, inventoryToStore.Sha256, false);
                    OffboardingDispositionEvidence.RequireRetainedVersionsVerified(inventoryToStore.Summary);
                    inventory = inventoryToStore.Summary;
                    inventorySha = inventoryToStore.Sha256;
                    acknowledgementRequired = inventory.DestructionAcknowledgementRequired;
                }
                else if (next is OffboardingStages.EvaluateHolds or OffboardingStages.ReevaluateHolds)
                {
                    if (c.Input.LegalHoldDetermination is not { } determination || !LegalHoldDeterminations.All.Contains(determination))
                    {
                        throw AuthorityException.Invalid("legal_hold_determination must be NoHoldsKnown or HoldsPresent");
                    }

                    if (c.Input.LegalHoldReference?.Trim() is not { } reference || !ReferencePattern().IsMatch(reference))
                    {
                        throw AuthorityException.Invalid("legal_hold_reference must be 3 to 100 characters (letters, digits, space and . _ : / # -)");
                    }

                    var placing = next == OffboardingStages.ReevaluateHolds && await ValidateHoldPlacementAsync(c, cancellationToken).ConfigureAwait(false);
                    if (next == OffboardingStages.EvaluateHolds && c.Input.PlaceHoldScope is not null)
                    {
                        throw AuthorityException.Invalid("a hold is placed by operators only when they re-evaluate the holds");
                    }

                    // C17-M5: the determination is bound to the Authority-held holds (the only holds a disposition observes): Active holds
                    // mean HoldsPresent, none means NoHoldsKnown (a hold known only outside the Authority must be placed there first).
                    var activeHolds = await c.Scope.Retention.GetLegalHoldsAsync(c.Case.OrganizationId, activeOnly: true, cancellationToken).ConfigureAwait(false);
                    if (next == OffboardingStages.ReevaluateHolds)
                    {
                        // C17 re-review 2 N-1: holds are not replayed after a restore and are never released while the organization is fenced,
                        // so a bound hold that is no longer Active means a lost or tampered hold: never a smaller snapshot, manual review instead.
                        var bound = HoldIds(c.Case.LegalHoldSnapshotHoldIdsJson);
                        var current = activeHolds.Select(h => h.RetentionLegalHoldId).ToHashSet();
                        if (bound.Any(id => !current.Contains(id)))
                        {
                            throw new AuthorityException(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, 409, false,
                                "a legal hold bound at the last evaluation is no longer Active (lost in a restore or altered): fail the case for manual review; the holds cannot be re-evaluated without it");
                        }
                    }

                    if ((activeHolds.Count > 0 || placing) != (determination == LegalHoldDeterminations.HoldsPresent))
                    {
                        throw new AuthorityException(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, 409, false,
                            activeHolds.Count > 0 || placing ? "the organization has Active legal holds: the determination is HoldsPresent" : "the organization has no Active legal hold: place it first, or determine NoHoldsKnown");
                    }
                }
                else if (next == OffboardingStages.Revoke)
                {
                    // C17 re-review R-4: the holds must still be the evaluated ones when access is revoked (re-evaluate them first otherwise).
                    await RequireHoldSnapshotAsync(c.Scope, c.Case, cancellationToken).ConfigureAwait(false);
                    // BL-DOCSEC-01 DS-2a round-2 re-review M1 (mirrors review B1 at Export): access is never revoked on evidence that could not
                    // authorize the disposition. A case past revocation can be neither authorized nor cancelled, so a case whose binding
                    // inventory (stored, or computed now for a case exported before C-255) is not current, complete and Authority-verified is
                    // refused here (OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED, or the evidence code) and stays cancellable.
                    var (current, _) = await CurrentBindingInventoryAsync(c, cancellationToken).ConfigureAwait(false);
                    OffboardingDispositionEvidence.RequireRetainedVersionsVerified(current);
                }
                else if (next == OffboardingStages.AuthorizeDisposition)
                {
                    await RequireHoldSnapshotAsync(c.Scope, c.Case, cancellationToken).ConfigureAwait(false);
                    // BL-DOCSEC-01 DS-2a (C-255): the binding inventory (stored at Export, re-verified against the export's current publication
                    // evidence; computed now for a case exported before C-255), then the explicit acknowledgement of destruction without transfer.
                    (inventory, inventoryToStore) = await CurrentBindingInventoryAsync(c, cancellationToken).ConfigureAwait(false);
                    if (inventoryToStore is not null)
                    {
                        inventorySha = inventoryToStore.Sha256;
                        c.StageInventory = InventoryView(inventoryToStore.Json, inventoryToStore.Sha256, false);
                    }
                    else
                    {
                        inventorySha = c.Case.ExclusionInventorySha256;
                        c.StageInventory = InventoryView(c.Case.ExclusionInventoryJson!, c.Case.ExclusionInventorySha256!, true);
                    }

                    // Review B1: never authorized while the retained-version evidence is not Authority-verified (fidelity Unverified).
                    OffboardingDispositionEvidence.RequireRetainedVersionsVerified(inventory);
                    acknowledgementRequired = inventory.DestructionAcknowledgementRequired;
                    var acknowledgedDigest = c.Input.AcknowledgedExclusionInventorySha256?.Trim().ToLowerInvariant();
                    if (acknowledgementRequired == true)
                    {
                        if (c.Input.AcknowledgeDestructionWithoutTransfer != true || string.IsNullOrEmpty(acknowledgedDigest))
                        {
                            throw new AuthorityException(AuthorityErrorCodes.OffboardingDestructionAcknowledgementRequired, 409, false,
                                "the exclusion inventory destroys content without transfer: acknowledge it explicitly (acknowledge_destruction_without_transfer and the inventory digest)");
                        }

                        if (!string.Equals(acknowledgedDigest, Convert.ToHexStringLower(inventorySha!), StringComparison.Ordinal))
                        {
                            // Review minor 4: the operator's own input, not an evidence change (other operators' approvals stay open).
                            throw new AuthorityException(AuthorityErrorCodes.OffboardingAcknowledgedInventoryMismatch, 409, false,
                                "the acknowledged exclusion inventory digest is not the case's binding exclusion inventory digest; review the inventory again");
                        }

                        acknowledged = true;
                    }
                    else if (c.Input.AcknowledgeDestructionWithoutTransfer is not null || acknowledgedDigest is not null)
                    {
                        throw AuthorityException.Invalid("the exclusion inventory destroys nothing without transfer; no acknowledgement is given");
                    }

                    evidenceSha = OffboardingDispositionEvidence.Digest(c.Case, inventorySha!, acknowledgementRequired.Value, c.Case.DispositionEvidenceGeneration + 1);
                }
                else if (next == OffboardingStages.Complete)
                {
                    // C17 integration: records the governance export excluded because a passphrase challenge locked them are listed for manual review.
                    // BL-DOCSEC-01 DS-2a: so are the Protected documents it withheld (re-verified by the Authority at publication).
                    if (c.Case.ExclusionInventoryJson is { } stored)
                    {
                        // C-255 (review minors 2 and 3): the receipt is derived from the bound inventory (its digest verified; the inventory is
                        // write-once) and the bound, acknowledged approvals; the Complete statement binds its fidelity and counts.
                        if (c.Case.ExclusionInventorySha256 is not { Length: 32 } storedSha || !CanonicalJson.Digest(stored).AsSpan().SequenceEqual(storedSha))
                        {
                            throw OffboardingDispositionEvidence.Changed("the stored exclusion inventory does not match its digest");
                        }

                        inventorySha = storedSha;
                        inventory = OffboardingExclusionInventory.Summarize(stored);
                        OffboardingExclusionInventory.RequireComplete(inventory); // round-2 re-review m1: never a receipt from an incomplete inventory
                        acknowledgementRequired = inventory.DestructionAcknowledgementRequired;
                        c.StageInventory = InventoryView(stored, storedSha, true);
                        var acknowledgement = await ReceiptAcknowledgementAsync(c.Scope, c.Case, inventory, cancellationToken).ConfigureAwait(false);
                        receiptJson = ReceiptJsonFor(c.Case, c.State, ReceiptExport.FromInventory(stored, inventory, acknowledgement));
                    }
                    else
                    {
                        // A case disposed before C-255 (no bound inventory): the export row's publication evidence, "not recorded" acknowledgement.
                        var exportAuthorization = c.Case.ExportJobId is { } exportJobId
                            ? await c.Scope.Exports.FindByJobAsync(c.Case.OrganizationId, exportJobId, cancellationToken).ConfigureAwait(false)
                            : null;
                        receiptJson = ReceiptJsonFor(c.Case, c.State, ReceiptExport.Legacy(exportAuthorization?.ExcludedChallengedRecordCount ?? 0, WithheldDocumentsOf(exportAuthorization)));
                    }
                }

                break;
            }

            case OffboardingDecisions.Withdraw:
                if (c.Stage is null || !c.Approvals.Any(a => a.OffboardingStageName == c.Stage && a.PlatformOperatorId == c.Me.PlatformOperatorId && a.ApprovalStateName == OnboardingApprovalStates.Valid))
                {
                    throw new AuthorityException(AuthorityErrorCodes.NoPendingApproval, 409, false, "you have no pending approval of this stage to withdraw");
                }

                break;
            case OffboardingDecisions.Pause:
                if (state is OffboardingStates.Paused or OffboardingStates.Failed)
                {
                    throw new AuthorityException(AuthorityErrorCodes.OffboardingStageNotAvailable, 409, false, "the case is already interrupted");
                }

                break;
            case OffboardingDecisions.Fail:
                if (state == OffboardingStates.Failed)
                {
                    throw new AuthorityException(AuthorityErrorCodes.OffboardingStageNotAvailable, 409, false, "the case is already failed");
                }

                break;
            case OffboardingDecisions.Resume:
                if (state is not (OffboardingStates.Paused or OffboardingStates.Failed) || c.Case.InterruptedStateName is null)
                {
                    throw new AuthorityException(AuthorityErrorCodes.OffboardingStageNotAvailable, 409, false, "only a paused or failed case can be resumed");
                }

                break;
            case OffboardingDecisions.Cancel:
                if (OffboardingStates.IsIrreversible(EffectiveState(c.Case)) || c.Case.AccessRevokedOn is not null)
                {
                    throw new AuthorityException(AuthorityErrorCodes.OffboardingIrreversible, 409, false, "access was revoked; the case can no longer be cancelled");
                }

                if (c.Case.OffboardingFrozenOn is not null && c.Approvals.Any(a => a.OffboardingStageName == OffboardingStages.Cancel && a.PlatformOperatorId == c.Me.PlatformOperatorId && a.ApprovalStateName == OnboardingApprovalStates.Valid))
                {
                    throw new AuthorityException(AuthorityErrorCodes.OperatorAlreadyApproved, 409, false, "you already approved cancelling this case; a different operator must approve it");
                }

                break;
        }

        var statement = new
        {
            statement_format = StatementFormat,
            organization_offboarding_case_id = c.Case.OrganizationOffboardingCaseId,
            organization_id = c.Case.OrganizationId,
            organization_display_name = c.State.OrganizationDisplayName,
            requested_by_authority_user_id = c.Case.RequestedByAuthorityUserId,
            offboarding_reason = c.Case.OffboardingReasonText,
            requested_on = c.Case.OffboardingRequestedOn,
            decision = c.Decision,
            stage = c.Decision is OffboardingDecisions.Approve or OffboardingDecisions.Withdraw ? c.Stage : null,
            from_state = state,
            interrupted_state = c.Case.InterruptedStateName,
            export_job_id = c.Decision == OffboardingDecisions.Approve && c.Stage == OffboardingStages.Export ? c.Input.ExportJobId : null,
            export_manifest_sha256 = c.Decision == OffboardingDecisions.Approve && c.Stage == OffboardingStages.Export ? c.Input.ExportManifestSha256?.Trim().ToLowerInvariant() : null,
            legal_hold_determination = c.Decision == OffboardingDecisions.Approve && c.Stage is OffboardingStages.EvaluateHolds or OffboardingStages.ReevaluateHolds ? c.Input.LegalHoldDetermination : null,
            legal_hold_reference = c.Decision == OffboardingDecisions.Approve && c.Stage is OffboardingStages.EvaluateHolds or OffboardingStages.ReevaluateHolds ? c.Input.LegalHoldReference?.Trim() : null,
            place_hold_scope = c.Decision == OffboardingDecisions.Approve && c.Stage == OffboardingStages.ReevaluateHolds ? c.Input.PlaceHoldScope : null,
            place_hold_form_definition_id = c.Decision == OffboardingDecisions.Approve && c.Stage == OffboardingStages.ReevaluateHolds ? c.Input.PlaceHoldFormDefinitionId : null,
            place_hold_form_record_id = c.Decision == OffboardingDecisions.Approve && c.Stage == OffboardingStages.ReevaluateHolds ? c.Input.PlaceHoldFormRecordId : null,
            current_legal_hold_snapshot_digest_hex = c.Decision == OffboardingDecisions.Approve && c.Stage == OffboardingStages.ReevaluateHolds ? c.Case.LegalHoldSnapshotDigestHex : null,
            // C17 re-review 2 N-3: approvals of the later stages bind the hold snapshot, so an approval given before a re-evaluation no
            // longer counts after it (the statement differs).
            bound_legal_hold_snapshot_digest_hex = c.Decision is OffboardingDecisions.Approve or OffboardingDecisions.Withdraw
                && c.Stage is OffboardingStages.Revoke or OffboardingStages.AuthorizeDisposition or OffboardingStages.Complete ? c.Case.LegalHoldSnapshotDigestHex : null,
            receipt_sha256 = receiptJson is null ? null : Convert.ToHexStringLower(CanonicalJson.Digest(receiptJson)),
            // BL-DOCSEC-01 DS-2a (C-255): Export, AuthorizeDisposition and Complete bind the exclusion inventory (digest, fidelity, what is destroyed
            // without transfer); AuthorizeDisposition also binds the export, the revocation, the generation, the disposition evidence digest
            // and the operator's explicit acknowledgement, so both approvers acknowledge the same digest.
            exclusion_inventory = inventorySha is null ? null : new
            {
                inventory_kind = OffboardingExclusionInventory.BindingKind,
                exclusion_inventory_sha256 = Convert.ToHexStringLower(inventorySha),
                export_fidelity = inventory?.ExportFidelity,
                retained_version_evidence = inventory?.RetainedVersionEvidence,
                included_retained_version_count = inventory?.IncludedRetainedVersionCount,
                withheld_protected_document_version_count = inventory?.WithheldProtectedDocumentVersionCount,
                withheld_retained_version_count = inventory?.WithheldRetainedVersionCount,
                excluded_challenged_record_count = inventory?.ExcludedChallengedRecordCount,
                record_value_history_revision_count = inventory?.RecordValueHistoryRevisionCount,
                organization_deleted_record_count = inventory?.OrganizationDeletedRecordCount,
                destroyed_without_transfer_count = inventory?.DestroyedWithoutTransferCount,
                // Re-review N2: a full-fidelity preservation only when the fidelity is Full and nothing is destroyed without transfer.
                full_fidelity_preservation = inventory?.FullFidelityPreservation,
                destruction_acknowledgement_required = acknowledgementRequired,
            },
            // BL-DOCSEC-01 DS-2a (C-255, review B2): Verify and Freeze bind the preview the approvers reviewed (digest and counts), labelled as a
            // preview: it authorizes no destruction, and an approval given against another preview does not combine with this one.
            verification_preview = preview is null ? null : new
            {
                inventory_kind = OffboardingExclusionInventory.PreviewKind,
                verification_inventory_sha256 = preview.Sha256Hex,
                export_fidelity = preview.Summary.ExportFidelity,
                included_record_count = preview.Summary.IncludedRecordCount,
                included_document_version_count = preview.Summary.IncludedDocumentVersionCount,
                withheld_protected_document_version_count = preview.Summary.WithheldProtectedDocumentVersionCount,
                excluded_challenged_record_count = preview.Summary.ExcludedChallengedRecordCount,
                quarantined_record_count = preview.Summary.QuarantinedRecordCount,
                unexportable_document_version_count = preview.Summary.UnexportableDocumentVersionCount,
                record_value_history_revision_count = preview.Summary.RecordValueHistoryRevisionCount,
                organization_deleted_record_count = preview.Summary.OrganizationDeletedRecordCount,
                destroyed_without_transfer_count = preview.Summary.DestroyedWithoutTransferCount,
            },
            disposition_evidence = evidenceSha is null ? null : new
            {
                bound_export_job_id = c.Case.ExportJobId,
                bound_export_manifest_sha256 = c.Case.ExportManifestSha256 is null ? null : Convert.ToHexStringLower(c.Case.ExportManifestSha256),
                revocation_security_command_id = c.Case.RevocationSecurityCommandId,
                revocation_authorization_revision = c.Case.RevocationAuthorizationRevision,
                disposition_evidence_generation = c.Case.DispositionEvidenceGeneration + 1,
                disposition_evidence_sha256 = Convert.ToHexStringLower(evidenceSha),
                destruction_acknowledged = acknowledged,
                acknowledged_exclusion_inventory_sha256 = acknowledged ? Convert.ToHexStringLower(inventorySha!) : null,
            },
        };
        var json = CanonicalJson.Serialize(statement);
        return new Plan(json, Convert.ToHexStringLower(CanonicalJson.Digest(json)), export, receiptJson, preview, inventoryToStore, inventorySha, acknowledgementRequired, evidenceSha, acknowledged);
    }

    /// <summary>PB-13 export stage: a published, unrevoked FullTenantAuthorized export of this organization, authorized after the freeze, whose sealed manifest digest is the one named.</summary>
    private static async Task<ExportAuthorization> VerifyExportAsync(DecisionContext c, CancellationToken cancellationToken)
    {
        if (c.Input.ExportJobId is not { } jobId || jobId == Guid.Empty)
        {
            throw AuthorityException.Invalid("export_job_id is required");
        }

        var expected = c.Input.ExportManifestSha256?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!Sha256HexPattern().IsMatch(expected))
        {
            throw AuthorityException.Invalid("export_manifest_sha256 must be a 64-character hex SHA-256");
        }

        var export = await c.Scope.Exports.FindByJobAsync(c.Case.OrganizationId, jobId, cancellationToken).ConfigureAwait(false);
        if (export is null || export.ExportIntentName != ExportIntents.FullTenantAuthorized || export.PublishedOn is null || export.AuthorizationRevokedOn is not null
            || export.PublishedManifestSha256 is not { } manifest || !string.Equals(Convert.ToHexStringLower(manifest), expected, StringComparison.Ordinal)
            || c.Case.OffboardingFrozenOn is not { } frozenOn || export.AuthorizedOn < frozenOn
            || export.ExportScopeKindName != ExportScopeKinds.Organization)
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingExportNotVerified, 409, false,
                "the export is not a published, unrevoked Organization-scope full-tenant export of this organization authorized after the freeze with this manifest digest");
        }

        // C17-M6: the portable export covers every active form definition of the organization (writes are frozen, so this is the freeze set).
        var exported = JsonSerializer.Deserialize<List<Guid>>(export.ExportFormDefinitionIdsJson) ?? [];
        var active = await c.Scope.GetResourcesByTypeAsync(c.Case.OrganizationId, [ResourceTypeNames.FormDefinition], [ResourceLifecycleStates.Active], cancellationToken).ConfigureAwait(false);
        if (active.Any(f => !exported.Contains(f.ResourceEntityId)))
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingExportNotVerified, 409, false, "the export does not cover every active form of the organization");
        }

        return export;
    }

    /// <param name="Invalidated">Re-review N1: the open approvals this decision invalidated because their statement no longer holds (reported in the response, the journal and the audit).</param>
    private sealed record Applied(string Outcome, string EventKind, object Detail, List<OrganizationOffboardingApproval> Approvals, SecurityAlert? Alert, List<OrganizationOffboardingApproval>? Invalidated = null)
    {
        public List<Guid> InvalidatedIds => [.. (Invalidated ?? []).Select(a => a.OrganizationOffboardingApprovalId)];
    }

    private async Task<Applied> ApplyAsync(DecisionContext c, Plan plan, VerifiedOperatorEvidence evidence, CancellationToken cancellationToken)
    {
        var offboardingCase = c.Case;
        var now = c.Now;
        switch (c.Decision)
        {
            case OffboardingDecisions.Approve:
            {
                var stage = c.Stage!;
                var (recorded, valid, touched, superseded) = await RecordApprovalAsync(c, stage, plan, evidence, cancellationToken).ConfigureAwait(false);
                if (!recorded)
                {
                    return new Applied("ApprovalRecorded", "OffboardingApprovalRecorded", new { stage, valid_approvals = valid.Count, required_approvals = OffboardingStages.RequiredApprovals(stage) }, touched, null, superseded);
                }

                var effect = await CompleteStageAsync(c, stage, plan, valid, cancellationToken).ConfigureAwait(false);
                if (stage == OffboardingStages.ReevaluateHolds)
                {
                    // C17 re-review 2 N-3: open approvals of the later stages were given against the previous hold snapshot; they are closed.
                    foreach (var stale in c.Approvals.Where(a => a.ApprovalStateName == OnboardingApprovalStates.Valid
                                 && a.OffboardingStageName is OffboardingStages.Revoke or OffboardingStages.AuthorizeDisposition or OffboardingStages.Complete))
                    {
                        Close(stale, OnboardingApprovalStates.Invalidated, PlatformApprovalClosureReasons.RequestChanged, now);
                        if (!touched.Contains(stale))
                        {
                            touched.Add(stale);
                        }
                    }
                }

                return new Applied("StageCompleted", "Offboarding" + stage + "Completed", effect, touched,
                    new SecurityAlert("Offboarding" + stage + "Completed", stage is OffboardingStages.Freeze or OffboardingStages.Revoke or OffboardingStages.AuthorizeDisposition ? "Critical" : "High",
                        offboardingCase.OrganizationId, offboardingCase.OrganizationOffboardingCaseId, offboardingCase.RevocationSecurityCommandId,
                        $"offboarding stage {stage} completed for organization {offboardingCase.OrganizationId} (state {offboardingCase.OffboardingStateName}, {platformPolicy.Assurance})", c.CorrelationId), superseded);
            }

            case OffboardingDecisions.Withdraw:
            {
                var mine = c.Approvals.First(a => a.OffboardingStageName == c.Stage && a.PlatformOperatorId == c.Me.PlatformOperatorId && a.ApprovalStateName == OnboardingApprovalStates.Valid);
                Close(mine, OnboardingApprovalStates.Withdrawn, PlatformApprovalClosureReasons.WithdrawnByOperator, now);
                return new Applied("ApprovalWithdrawn", "OffboardingApprovalWithdrawn", new { withdrawn_approval_id = mine.OrganizationOffboardingApprovalId }, [mine], null);
            }

            case OffboardingDecisions.Pause:
            case OffboardingDecisions.Fail:
            {
                var closing = CloseOpenApprovals(c.Approvals, PlatformApprovalClosureReasons.RequestChanged, now);
                if (offboardingCase.OffboardingStateName is not (OffboardingStates.Paused or OffboardingStates.Failed))
                {
                    offboardingCase.InterruptedStateName = offboardingCase.OffboardingStateName;
                }

                var failed = c.Decision == OffboardingDecisions.Fail;
                offboardingCase.OffboardingStateName = failed ? OffboardingStates.Failed : OffboardingStates.Paused;
                if (failed)
                {
                    offboardingCase.LastFailureCode = "FAILED_BY_OPERATOR";
                    offboardingCase.LastFailureOn = now;
                }

                // The fence and any revocation stay exactly as they are: interrupting a case never reinstates access or reopens writes.
                return new Applied(failed ? "Failed" : "Paused", failed ? "OffboardingFailed" : "OffboardingPaused", new { interrupted_state = offboardingCase.InterruptedStateName }, closing, null);
            }

            case OffboardingDecisions.Resume:
            {
                offboardingCase.OffboardingStateName = offboardingCase.InterruptedStateName!;
                offboardingCase.InterruptedStateName = null;
                return new Applied("Resumed", "OffboardingResumed", new { resumed_state = offboardingCase.OffboardingStateName }, [], null);
            }

            default:
            {
                List<OrganizationOffboardingApproval>? cancelApprovals = null;
                if (offboardingCase.OffboardingFrozenOn is not null)
                {
                    // C17 review m1: releasing a tenant-wide fence needs two distinct operators over the same statement.
                    var (recorded, valid, touched, superseded) = await RecordApprovalAsync(c, OffboardingStages.Cancel, plan, evidence, cancellationToken).ConfigureAwait(false);
                    if (!recorded)
                    {
                        return new Applied("CancelApprovalRecorded", "OffboardingCancelApprovalRecorded", new { valid_approvals = valid.Count, required_approvals = 2 }, touched, null, superseded);
                    }

                    cancelApprovals = valid;
                }

                var closing = CloseOpenApprovals(c.Approvals, PlatformApprovalClosureReasons.RequestCancelled, now);
                if (cancelApprovals is not null)
                {
                    closing.AddRange(cancelApprovals.Where(a => !closing.Contains(a)));
                }

                var wasFenced = OrganizationWriteFence.Holds(offboardingCase);
                offboardingCase.OffboardingStateName = OffboardingStates.Cancelled;
                offboardingCase.InterruptedStateName = null;
                offboardingCase.CaseClosedOn = now;
                offboardingCase.CaseClosureReasonName = OffboardingClosureReasons.CancelledByOperator;
                offboardingCase.ClosureJustificationText = c.Justification;
                offboardingCase.ClosedByPlatformOperatorId = c.Me.PlatformOperatorId;
                OrganizationWriteFence.Apply(c.State, offboardingCase);
                if (wasFenced)
                {
                    // C17-M2: the fence release is an authorization-stream entry too (a restore before it stays gated until replay).
                    await FenceCommandAsync(c, FenceReleaseCommandKind, cancelApprovals ?? [], cancellationToken).ConfigureAwait(false);
                }

                return new Applied("Cancelled", "OffboardingCancelled", new { write_fence_released = wasFenced }, closing,
                    new SecurityAlert("OffboardingCancelled", "High", offboardingCase.OrganizationId, offboardingCase.OrganizationOffboardingCaseId, null, $"offboarding cancelled (write fence released: {wasFenced})", c.CorrelationId));
            }
        }
    }

    /// <summary>
    /// Records the operator's approval of <paramref name="stage"/> (stale approvals of suspended operators invalidated). Complete when the
    /// required number of distinct active operators approved this exact statement; those approvals are then consumed.
    /// </summary>
    private static async Task<(bool Complete, List<OrganizationOffboardingApproval> Valid, List<OrganizationOffboardingApproval> Touched, List<OrganizationOffboardingApproval> Superseded)> RecordApprovalAsync(
        DecisionContext c, string stage, Plan plan, VerifiedOperatorEvidence evidence, CancellationToken cancellationToken)
    {
        var now = c.Now;
        var active = await ActiveOperatorIdsAsync(c.Scope, cancellationToken).ConfigureAwait(false);
        var touched = new List<OrganizationOffboardingApproval>();
        foreach (var stale in c.Approvals.Where(a => a.ApprovalStateName == OnboardingApprovalStates.Valid && !active.Contains(a.PlatformOperatorId)))
        {
            Close(stale, OnboardingApprovalStates.Invalidated, PlatformApprovalClosureReasons.OperatorIneligible, now);
            touched.Add(stale);
        }

        // BL-DOCSEC-01 DS-2a (C-255): an approval given before C-255 (statement schema 1) never counts again, and an open AuthorizeDisposition
        // approval bound to other disposition evidence was given against evidence that no longer holds: both are invalidated.
        // Re-review N1: an open Verify or Freeze approval whose statement differs from this one was given against another verification preview
        // (the organization is still live before the freeze, so an edit between two approvals changes the preview). It can never combine with
        // this approval, and it would keep its operator from approving the current preview ("already approved"), so it is invalidated too; its
        // operator can approve the current preview.
        var statementSha = Convert.FromHexString(plan.StatementSha256);
        var superseded = c.Approvals.Where(a => a.ApprovalStateName == OnboardingApprovalStates.Valid && !touched.Contains(a)
                && (a.ApprovalStatementSchemaVersion != OffboardingStatementSchemas.Current
                    || (stage == OffboardingStages.AuthorizeDisposition && a.OffboardingStageName == OffboardingStages.AuthorizeDisposition && plan.DispositionEvidenceSha256 is not null
                        && (a.BoundDispositionEvidenceSha256 is null || !a.BoundDispositionEvidenceSha256.AsSpan().SequenceEqual(plan.DispositionEvidenceSha256)))
                    || (stage is OffboardingStages.Verify or OffboardingStages.Freeze && plan.Preview is not null && a.OffboardingStageName == stage
                        && !a.ApprovalStatementSha256.AsSpan().SequenceEqual(statementSha))))
            .ToList();
        foreach (var stale in superseded)
        {
            Close(stale, OnboardingApprovalStates.Invalidated, PlatformApprovalClosureReasons.RequestChanged, now);
            touched.Add(stale);
        }

        var approval = new OrganizationOffboardingApproval
        {
            OrganizationOffboardingApprovalId = Guid.CreateVersion7(),
            OrganizationOffboardingCaseId = c.Case.OrganizationOffboardingCaseId,
            OffboardingStageName = stage,
            PlatformOperatorId = c.Me.PlatformOperatorId,
            ApprovalStatementSha256 = Convert.FromHexString(plan.StatementSha256),
            ApprovalJustificationText = c.Justification,
            ApprovalEvidenceKindName = evidence.EvidenceKind,
            ApprovalEvidenceSha256 = evidence.EvidenceSha256,
            ApprovalEvidenceIdentifier = evidence.EvidenceIdentifier,
            ApprovalRecordedOn = now,
            ApprovalStatementSchemaVersion = OffboardingStatementSchemas.Current,
            DestructionAcknowledged = plan.DestructionAcknowledged,
            AcknowledgedExclusionInventorySha256 = plan.DestructionAcknowledged ? plan.InventorySha256 : null,
            BoundDispositionEvidenceSha256 = stage == OffboardingStages.AuthorizeDisposition ? plan.DispositionEvidenceSha256 : null,
        };
        c.Scope.OrganizationOffboarding.AddApproval(approval);
        touched.Add(approval);
        // Distinct active operators who approved this exact statement (a stage whose inputs differ needs fresh approvals).
        var valid = c.Approvals.Where(a => a.OffboardingStageName == stage && a.ApprovalStateName == OnboardingApprovalStates.Valid && active.Contains(a.PlatformOperatorId)
                && a.ApprovalStatementSchemaVersion == OffboardingStatementSchemas.Current && a.ApprovalStatementSha256.AsSpan().SequenceEqual(approval.ApprovalStatementSha256))
            .Append(approval).ToList();
        if (valid.Select(a => a.PlatformOperatorId).Distinct().Count() < OffboardingStages.RequiredApprovals(stage))
        {
            return (false, valid, touched, superseded);
        }

        foreach (var consumed in valid)
        {
            consumed.ApprovalStateName = OnboardingApprovalStates.Consumed;
            if (!touched.Contains(consumed))
            {
                touched.Add(consumed);
            }
        }

        return (true, valid, touched, superseded);
    }

    private static async Task<object> CompleteStageAsync(DecisionContext c, string stage, Plan plan, List<OrganizationOffboardingApproval> approvals, CancellationToken cancellationToken)
    {
        var offboardingCase = c.Case;
        var now = c.Now;
        switch (stage)
        {
            case OffboardingStages.Verify:
                offboardingCase.OffboardingStateName = OffboardingStates.Verified;
                offboardingCase.OffboardingVerifiedOn = now;
                StorePreview(offboardingCase, plan.Preview!, now);
                return new { verification_inventory_sha256 = plan.Preview!.Sha256Hex, destroyed_without_transfer_count = plan.Preview.Summary.DestroyedWithoutTransferCount };
            case OffboardingStages.Approve:
                offboardingCase.OffboardingStateName = OffboardingStates.Approved;
                offboardingCase.OffboardingApprovedOn = now;
                return new { approved_by_platform_operator_ids = approvals.Select(a => a.PlatformOperatorId) };
            case OffboardingStages.Freeze:
                offboardingCase.OffboardingStateName = OffboardingStates.Frozen;
                offboardingCase.OffboardingFrozenOn = now;
                StorePreview(offboardingCase, plan.Preview!, now);
                OrganizationWriteFence.Apply(c.State, offboardingCase);
                // C17-M2: the freeze advances the organization's authorization stream, so an AuthorityDb restored to before it is behind the
                // archive and the organization gate stays closed until the archived events are replayed (which re-derive the fence).
                await FenceCommandAsync(c, FreezeCommandKind, approvals, cancellationToken).ConfigureAwait(false);
                return new { write_fence_enabled = true, frozen_on = now, verification_inventory_sha256 = plan.Preview!.Sha256Hex };
            case OffboardingStages.Export:
                offboardingCase.OffboardingStateName = OffboardingStates.Exported;
                offboardingCase.OffboardingExportedOn = now;
                offboardingCase.ExportJobId = plan.Export!.ExportJobId;
                offboardingCase.ExportAuthorizationId = plan.Export.ExportAuthorizationId;
                offboardingCase.ExportManifestSha256 = plan.Export.PublishedManifestSha256;
                offboardingCase.ExportArtifactExpiresOn = plan.Export.ArtifactExpiresOn;
                StoreInventory(offboardingCase, plan.Inventory!, now);
                return new
                {
                    export_job_id = plan.Export.ExportJobId,
                    export_manifest_sha256 = Convert.ToHexStringLower(plan.Export.PublishedManifestSha256!),
                    exclusion_inventory_sha256 = plan.Inventory!.Sha256Hex,
                    export_fidelity = plan.Inventory.Summary.ExportFidelity,
                    withheld_protected_document_version_count = plan.Inventory.Summary.WithheldProtectedDocumentVersionCount,
                    excluded_challenged_record_count = plan.Inventory.Summary.ExcludedChallengedRecordCount,
                    destroyed_without_transfer_count = plan.Inventory.Summary.DestroyedWithoutTransferCount,
                };
            case OffboardingStages.EvaluateHolds:
                offboardingCase.OffboardingStateName = OffboardingStates.HoldsEvaluated;
                offboardingCase.HoldsEvaluatedOn = now;
                offboardingCase.LegalHoldDeterminationName = c.Input.LegalHoldDetermination;
                offboardingCase.LegalHoldReferenceText = c.Input.LegalHoldReference!.Trim();
                var holds = await c.Scope.Retention.GetLegalHoldsAsync(offboardingCase.OrganizationId, activeOnly: true, cancellationToken).ConfigureAwait(false);
                offboardingCase.LegalHoldSnapshotDigestHex = RetentionPurgeService.LegalHoldSnapshotDigest(holds);
                offboardingCase.LegalHoldSnapshotCount = holds.Count;
                offboardingCase.LegalHoldSnapshotHoldIdsJson = HoldIdsJson(holds);
                return new { legal_hold_determination = offboardingCase.LegalHoldDeterminationName, legal_hold_snapshot_digest_hex = offboardingCase.LegalHoldSnapshotDigestHex, legal_hold_snapshot_count = holds.Count };
            case OffboardingStages.ReevaluateHolds:
            {
                // C17 re-review R-4: optionally the hold the operators place, then the new determination and Authority hold snapshot.
                var placed = c.Input.PlaceHoldScope is { } scopeName
                    ? RetentionPurgeService.PlaceOperatorHold(c.Scope, c.State, Guid.CreateVersion7(), scopeName, c.Input.PlaceHoldFormDefinitionId, c.Input.PlaceHoldFormRecordId, c.Me.PlatformOperatorId,
                        [.. approvals.Select(a => a.PlatformOperatorId).Distinct()], c.CorrelationId, c.Clock)
                    : null;
                var current = await c.Scope.Retention.GetLegalHoldsAsync(offboardingCase.OrganizationId, activeOnly: true, cancellationToken).ConfigureAwait(false);
                offboardingCase.LegalHoldDeterminationName = c.Input.LegalHoldDetermination;
                offboardingCase.LegalHoldReferenceText = c.Input.LegalHoldReference!.Trim();
                offboardingCase.LegalHoldSnapshotDigestHex = RetentionPurgeService.LegalHoldSnapshotDigest(current);
                offboardingCase.LegalHoldSnapshotCount = current.Count;
                offboardingCase.LegalHoldSnapshotHoldIdsJson = HoldIdsJson(current);
                offboardingCase.LegalHoldsReevaluatedOn = now;
                var dispositionEvidenceInvalidated = OffboardingStages.DispositionAuthorized(offboardingCase);
                if (dispositionEvidenceInvalidated)
                {
                    // BL-DOCSEC-01 DS-2a (C-255): the disposition evidence bound the previous hold snapshot; two operators authorize again.
                    InvalidateDispositionEvidence(offboardingCase, OffboardingEvidenceInvalidationCodes.LegalHoldsReevaluated, now);
                }

                return new
                {
                    disposition_evidence_invalidated = dispositionEvidenceInvalidated,
                    legal_hold_determination = offboardingCase.LegalHoldDeterminationName,
                    legal_hold_snapshot_digest_hex = offboardingCase.LegalHoldSnapshotDigestHex,
                    legal_hold_snapshot_count = current.Count,
                    placed_retention_legal_hold_id = placed?.RetentionLegalHoldId,
                };
            }

            case OffboardingStages.Revoke:
                return await RevokeAccessAsync(c, approvals, cancellationToken).ConfigureAwait(false);
            case OffboardingStages.AuthorizeDisposition:
                if (plan.Inventory is not null)
                {
                    // A case exported before C-255: its binding inventory is bound now.
                    StoreInventory(offboardingCase, plan.Inventory, now);
                }

                // BL-DOCSEC-01 DS-2a (C-255): the first authorization time stays (write-once); each authorization is a new evidence generation.
                offboardingCase.DispositionAuthorizedOn ??= now;
                offboardingCase.DispositionEvidenceGeneration++;
                offboardingCase.DispositionEvidenceSha256 = plan.DispositionEvidenceSha256;
                offboardingCase.DispositionEvidenceBoundOn = now;
                return new
                {
                    disposition_authorized_on = offboardingCase.DispositionAuthorizedOn,
                    disposition_evidence_generation = offboardingCase.DispositionEvidenceGeneration,
                    disposition_evidence_sha256 = Convert.ToHexStringLower(plan.DispositionEvidenceSha256!),
                    exclusion_inventory_sha256 = Convert.ToHexStringLower(plan.InventorySha256!),
                    destruction_acknowledgement_required = plan.AcknowledgementRequired,
                    destruction_acknowledged_by = approvals.Where(a => a.DestructionAcknowledged).Select(a => a.PlatformOperatorId),
                };
            default:
                offboardingCase.ReceiptJson = plan.ReceiptJson;
                offboardingCase.ReceiptSha256 = CanonicalJson.Digest(plan.ReceiptJson!);
                offboardingCase.OffboardingStateName = OffboardingStates.Completed;
                offboardingCase.OffboardingCompletedOn = now;
                return new { receipt_sha256 = Convert.ToHexStringLower(offboardingCase.ReceiptSha256) };
        }
    }

    private static void StorePreview(OrganizationOffboardingCase c, OffboardingExclusionInventory.Computed preview, DateTimeOffset now)
    {
        c.VerificationInventoryJson = preview.Json;
        c.VerificationInventorySha256 = preview.Sha256;
        c.VerificationInventoryComputedOn = now;
    }

    private static void StoreInventory(OrganizationOffboardingCase c, OffboardingExclusionInventory.Computed inventory, DateTimeOffset now)
    {
        c.ExclusionInventoryJson = inventory.Json;
        c.ExclusionInventorySha256 = inventory.Sha256;
        c.DestructionAcknowledgementRequired = inventory.Summary.DestructionAcknowledgementRequired;
        c.ExclusionInventoryBoundOn = now;
    }

    /// <summary>
    /// PB-13 revocation: one security command removes every active relationship of the organization (owners, roles, teams, shares,
    /// records' grants) as authorization revision N+1, and every session, record unlock and export authorization is revoked in the same
    /// transaction. Identity bindings stay (so the owners named on the case can read its receipt); keys are never touched.
    /// </summary>
    private static async Task<object> RevokeAccessAsync(DecisionContext c, List<OrganizationOffboardingApproval> approvals, CancellationToken cancellationToken)
    {
        var scope = c.Scope;
        var state = c.State;
        var offboardingCase = c.Case;
        var now = c.Now;
        var edges = await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        // C17 review m4: the owners named on the case are the owners enabled just before the revocation (enabled bindings only).
        var graph = new DesiredStateGraph(edges);
        var bindings = await scope.GetIdentityBindingsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        offboardingCase.ReceiptRecipientUserIdsJson = JsonSerializer.Serialize(bindings
            .Where(b => b.IdentityBindingEnabled && graph.HasOrganizationRole(state.OrganizationId, b.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
            .Select(b => b.AuthorityUserId).Order().ToList());
        var command = await FenceCommandAsync(c, RevokeCommandKind, approvals, cancellationToken, edges).ConfigureAwait(false);

        offboardingCase.OffboardingStateName = OffboardingStates.Revoked;
        offboardingCase.AccessRevokedOn = now;
        var revoked = await OffboardingRevocation.ApplyAsync(scope, state.OrganizationId, offboardingCase, now, cancellationToken).ConfigureAwait(false);
        offboardingCase.RevocationSecurityCommandId = command.SecurityCommandId;
        offboardingCase.RevocationAuthorizationRevision = state.AuthorizationRevision;
        offboardingCase.RemovedRelationshipCount = edges.Count;
        offboardingCase.RevokedSessionCount = revoked.Sessions;
        offboardingCase.RevokedUnlockCount = revoked.Unlocks;
        offboardingCase.RevokedExportAuthorizationCount = revoked.ExportAuthorizations;
        offboardingCase.RevokedGovernanceGrantCount = revoked.GovernanceGrants;
        offboardingCase.RevokedImportAuthorizationCount = revoked.ImportAuthorizations;
        offboardingCase.WithdrawnPurgeProposalCount = revoked.PurgeProposals;
        return new
        {
            security_command_id = command.SecurityCommandId,
            authorization_revision = state.AuthorizationRevision,
            removed_relationship_count = edges.Count,
            revoked_session_count = revoked.Sessions,
            revoked_unlock_count = revoked.Unlocks,
            revoked_export_authorization_count = revoked.ExportAuthorizations,
            revoked_governance_grant_count = revoked.GovernanceGrants,
            revoked_import_authorization_count = revoked.ImportAuthorizations,
            withdrawn_purge_proposal_count = revoked.PurgeProposals,
        };
    }

    /// <summary>
    /// An offboarding security command on the organization's authorization stream (Freeze, fence release, Revoke): authorization revision
    /// N+1 with the journal body naming the executing operator's identity, and both operators' ids and evidence digests in the payload
    /// (C17 review m3: the actor binding is the requesting owner's, the only binding the command table accepts). <paramref name="removeEdges"/>
    /// is empty except for Revoke.
    /// </summary>
    private static async Task<SecurityCommand> FenceCommandAsync(DecisionContext c, string kind, List<OrganizationOffboardingApproval> approvals, CancellationToken cancellationToken, List<AuthorityRelationshipEdge>? removeEdges = null)
    {
        var state = c.State;
        var offboardingCase = c.Case;
        var actorBinding = await c.Scope.FindIdentityBindingByIdAsync(offboardingCase.RequestedByIdentityBindingId, cancellationToken).ConfigureAwait(false)
                           ?? throw new InvalidOperationException("the requester's identity binding disappeared");
        var payloadJson = CanonicalJson.Serialize(new
        {
            organization_offboarding_case_id = offboardingCase.OrganizationOffboardingCaseId,
            organization_write_fence_enabled = state.OrganizationWriteFenceEnabled,
            removed_relationship_count = removeEdges?.Count ?? 0,
            executed_by_platform_operator_id = c.Me.PlatformOperatorId,
            approved_by = approvals.Select(a => new { platform_operator_id = a.PlatformOperatorId, evidence_sha256 = Convert.ToHexStringLower(a.ApprovalEvidenceSha256) }),
        });
        var command = new SecurityCommand
        {
            SecurityCommandId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            ActorIdentityBindingId = actorBinding.IdentityBindingId,
            CommandKindName = kind,
            CommandIdempotencyKey = kind + ":" + offboardingCase.OrganizationOffboardingCaseId.ToString("N") + ":" + state.AuthorizationRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            CommandRequestDigest = CanonicalJson.Digest(payloadJson),
            ExpectedAuthorizationRevision = state.AuthorizationRevision,
            CommandPayloadJson = payloadJson,
            CommandReasonText = "organization offboarding",
            CorrelationIdentifier = c.CorrelationId,
            CommandCreatedOn = c.Now,
            CommandModifiedOn = c.Now,
        };
        var plan = new CommandPlan { NormalizedPayloadJson = payloadJson };
        plan.RemoveEdges.AddRange(removeEdges ?? []);
        var actor = new BoundActor(new VerifiedActor(c.Me.OperatorIssuerUri, c.Me.OperatorSubjectIdentifier, "platform-console"), actorBinding);
        var request = new SecurityCommandRequest(state.OrganizationId, SecurityCommandKind.RevokeOrganizationRole, new ResourceRef(ResourceKind.Organization, state.OrganizationId), state.AuthorizationRevision,
            JsonDocument.Parse(payloadJson).RootElement, command.CommandReasonText);
        SecurityCommandService.ApplyPlan(c.Scope, state, command, plan, actor, request, cancellationToken);
        return command;
    }

    // ---- receipt ----

    /// <summary>BL-DOCSEC-01 DS-2a (C-255): how the receipt states the destruction of content that was not transferred was acknowledged.</summary>
    public const string DestructionAcknowledgedByTwoOperators = "AcknowledgedByTwoOperators";
    public const string DestructionAcknowledgementNotRequired = "NotRequired";
    public const string DestructionAcknowledgementNotRecordedBeforeC255 = "NotRecordedBeforeC255";

    private sealed record ReceiptClass(string ClassName, string Status, DateTimeOffset? ScheduledDeletionOn, string EvidenceSource, int? DeletedCount, int? RetainedCount, string? NoteCode);

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255, review minor 2): what the receipt states about the export: from the bound exclusion inventory and the bound,
    /// acknowledged approvals (<see cref="FromInventory"/>), or, for a case disposed before C-255 (no inventory), from the export row with the
    /// acknowledgement "not recorded" (<see cref="Legacy"/>).
    /// </summary>
    private sealed record ReceiptExport(bool Bound, string? Fidelity, string? RetainedVersionEvidence, int ExcludedChallengedRecordCount, List<ExportManifestWithheldDocumentV1> WithheldDocuments,
        int RecordValueHistoryRevisionCount, int OrganizationDeletedRecordCount, int DestroyedWithoutTransferCount, string Acknowledgement, bool FullFidelityPreservation = false)
    {
        public bool Partial => WithheldDocuments.Count > 0 || ExcludedChallengedRecordCount > 0;

        public static ReceiptExport Legacy(int excludedChallengedRecordCount, List<ExportManifestWithheldDocumentV1> withheld) =>
            new(false, null, null, excludedChallengedRecordCount, withheld, 0, 0, withheld.Count + excludedChallengedRecordCount, DestructionAcknowledgementNotRecordedBeforeC255);

        public static ReceiptExport FromInventory(string inventoryJson, OffboardingInventorySummary summary, string acknowledgement)
        {
            using var document = JsonDocument.Parse(inventoryJson);
            var withheld = document.RootElement.GetProperty("withheld_protected_documents").GetProperty("versions").Deserialize<List<ExportManifestWithheldDocumentV1>>(CanonicalJson.Options) ?? [];
            return new(true, summary.ExportFidelity, summary.RetainedVersionEvidence, summary.ExcludedChallengedRecordCount, withheld, summary.RecordValueHistoryRevisionCount,
                summary.OrganizationDeletedRecordCount, summary.DestroyedWithoutTransferCount, acknowledgement, summary.FullFidelityPreservation);
        }
    }

    /// <summary>BL-DOCSEC-01 DS-2a: the published withheld document versions of the bound export (empty when none).</summary>
    private static List<ExportManifestWithheldDocumentV1> WithheldDocumentsOf(ExportAuthorization? authorization) =>
        authorization?.PublishedWithheldDocumentsJson is { } json
            ? JsonSerializer.Deserialize<List<ExportManifestWithheldDocumentV1>>(json, CanonicalJson.Options) ?? []
            : [];

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255, review minor 2): how the destruction without transfer was acknowledged, from the bound approvals: not required,
    /// or two distinct operators' consumed approvals of the current evidence generation that acknowledged this inventory digest. Anything else
    /// (a case with a bound inventory but no such approvals) is inconsistent and refuses the receipt.
    /// </summary>
    private static async Task<string> ReceiptAcknowledgementAsync(IAuthorityScope scope, OrganizationOffboardingCase c, OffboardingInventorySummary inventory, CancellationToken cancellationToken)
    {
        if (!inventory.DestructionAcknowledgementRequired)
        {
            return DestructionAcknowledgementNotRequired;
        }

        var bound = await OffboardingDispositionEvidence.BoundApprovalsAsync(scope, c, cancellationToken).ConfigureAwait(false);
        var acknowledged = bound.Where(a => a.DestructionAcknowledged && a.AcknowledgedExclusionInventorySha256 is { } sha && c.ExclusionInventorySha256 is { } bound256 && sha.AsSpan().SequenceEqual(bound256));
        return c.DispositionEvidenceGeneration > 0 && acknowledged.Select(a => a.PlatformOperatorId).Distinct().Count() >= 2
            ? DestructionAcknowledgedByTwoOperators
            : throw OffboardingDispositionEvidence.Changed("the disposition's destruction acknowledgements are not bound to the case's exclusion inventory");
    }

    private string ReceiptJsonFor(OrganizationOffboardingCase c, OrganizationAuthorizationState state, ReceiptExport exported)
    {
        var exportBlock = new { export_job_id = c.ExportJobId, manifest_sha256 = c.ExportManifestSha256 is null ? null : Convert.ToHexStringLower(c.ExportManifestSha256), exported_on = c.OffboardingExportedOn };

        // BL-DOCSEC-01 DS-2a (OD-DS-11c, C-255): a case with a bound exclusion inventory states the export's fidelity from it (Full only when
        // nothing was withheld or excluded and the retained-version evidence was verified), whether it is a full-fidelity preservation (re-review
        // N2 and round-2 m1: Full, retained versions AuthorityVerified, a complete inventory and nothing destroyed without transfer, so value
        // history or deleted-record content destroyed makes it false), its
        // retained-version evidence state, the withheld document versions (identifiers, level, registration revision and reason), the counts
        // of what was destroyed without transfer, the inventory digest and how the destruction was acknowledged (by both AuthorizeDisposition
        // operators, or not required). A case disposed before C-255 keeps the earlier form: a partial package is labelled Partial with the
        // acknowledgement "not recorded"; otherwise the block is unchanged.
        object export = exported.Bound
            ? new
            {
                exportBlock.export_job_id,
                exportBlock.manifest_sha256,
                exportBlock.exported_on,
                export_fidelity = exported.Fidelity,
                full_fidelity_preservation = exported.FullFidelityPreservation,
                retained_version_evidence = exported.RetainedVersionEvidence,
                document_fidelity = exported.WithheldDocuments.Count > 0 ? ExportManifestJsonV1.PartialFidelity : null,
                withheld_document_count = exported.WithheldDocuments.Count,
                withheld_documents = exported.WithheldDocuments,
                excluded_challenged_record_count = exported.ExcludedChallengedRecordCount,
                record_value_history_revision_count = exported.RecordValueHistoryRevisionCount,
                organization_deleted_record_count = exported.OrganizationDeletedRecordCount,
                destroyed_without_transfer_count = exported.DestroyedWithoutTransferCount,
                exclusion_inventory_sha256 = c.ExclusionInventorySha256 is null ? null : Convert.ToHexStringLower(c.ExclusionInventorySha256),
                destruction_acknowledgement = exported.Acknowledgement,
            }
            : !exported.Partial
                ? exportBlock
                : new
                {
                    exportBlock.export_job_id,
                    exportBlock.manifest_sha256,
                    exportBlock.exported_on,
                    export_fidelity = OffboardingExclusionInventory.PartialFidelity,
                    full_fidelity_preservation = false,
                    document_fidelity = exported.WithheldDocuments.Count > 0 ? ExportManifestJsonV1.PartialFidelity : null,
                    withheld_document_count = exported.WithheldDocuments.Count,
                    withheld_documents = exported.WithheldDocuments,
                    excluded_challenged_record_count = exported.ExcludedChallengedRecordCount,
                    exclusion_inventory_sha256 = (string?)null,
                    destruction_acknowledgement = exported.Acknowledgement,
                };

        var receipt = new
        {
            receipt_format = ReceiptFormat,
            organization_offboarding_case_id = c.OrganizationOffboardingCaseId,
            organization_id = c.OrganizationId,
            organization_display_name = state.OrganizationDisplayName,
            requested_by_authority_user_id = c.RequestedByAuthorityUserId,
            requested_on = c.OffboardingRequestedOn,
            approved_on = c.OffboardingApprovedOn,
            frozen_on = c.OffboardingFrozenOn,
            export,
            legal_hold = new
            {
                determination = c.LegalHoldDeterminationName,
                reference = c.LegalHoldReferenceText,
                evaluated_on = c.HoldsEvaluatedOn,
                authority_hold_snapshot_digest_hex = c.LegalHoldSnapshotDigestHex,
                authority_active_hold_count = c.LegalHoldSnapshotCount,
            },
            revocation = new
            {
                revoked_on = c.AccessRevokedOn,
                security_command_id = c.RevocationSecurityCommandId,
                authorization_revision = c.RevocationAuthorizationRevision,
                removed_relationship_count = c.RemovedRelationshipCount,
                revoked_session_count = c.RevokedSessionCount,
                revoked_unlock_count = c.RevokedUnlockCount,
                revoked_export_authorization_count = c.RevokedExportAuthorizationCount,
            },
            disposition = new
            {
                authorized_on = c.DispositionAuthorizedOn,
                reported_on = c.DispositionReportedOn,
                outcome = c.OffboardingStateName,
                authority_verification_sha256 = c.DispositionVerificationJson is null ? null : Convert.ToHexStringLower(CanonicalJson.Digest(c.DispositionVerificationJson)),
            },
            classes = Classes(c, exported.ExcludedChallengedRecordCount, exported.WithheldDocuments.Count),
        };
        return CanonicalJson.Serialize(receipt);
    }

    /// <summary>
    /// The retained and disposed classes (PB-13 statuses). Business categories come from the disposition report (evidence source named);
    /// immutable evidence and key versions are always retained; the export package is scheduled by its own expiry; backup expiry is
    /// configuration, and unconfigured is reported as such rather than invented.
    /// </summary>
    private List<ReceiptClass> Classes(OrganizationOffboardingCase c, int excludedChallengedRecordCount, int withheldDocumentCount)
    {
        var classes = new List<ReceiptClass>();
        foreach (var category in ReadReport(c.DispositionReportJson))
        {
            if (category.CategoryName == "ImmutableSecurityEvidence")
            {
                // C17-M4 (CLAUDE.md §4D): the business AuditEvents table is a local projection, not immutable evidence; it is not disposed by
                // offboarding V1 and is listed for manual review (the Authority journal and archive below are the immutable evidence).
                classes.Add(new ReceiptClass("Business.AuditEventsProjection", OffboardingReceiptStatuses.ExceptionRequiresManualReview, null, "NotDisposedByOffboardingV1", category.DeletedCount,
                    category.RetainedByLegalHoldCount + category.RetainedByImmutableAuditPolicyCount + category.ExceptionRequiresManualReviewCount, "BUSINESS_AUDIT_PROJECTION_NOT_IMMUTABLE_EVIDENCE"));
                continue;
            }

            var status = category.ExceptionRequiresManualReviewCount > 0 ? OffboardingReceiptStatuses.ExceptionRequiresManualReview
                : category.RetainedByLegalHoldCount > 0 ? OffboardingReceiptStatuses.RetainedByLegalHold
                : category.RetainedByImmutableAuditPolicyCount > 0 ? OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy
                : OffboardingReceiptStatuses.Deleted;
            // C17-M3 / re-review R-2: record, attachment-version and history deletions are the purges the Authority accepted (it verified the
            // content first); they confirm the Authority's acceptance, not the physical removal of business bytes. The other classes exist only
            // in the business database, so their counts are the retention engine's report.
            var source = AuthorityVerifiedCategories.Contains(category.CategoryName) ? "AuthorityAcceptedPurge" : "BusinessDispositionReport";
            classes.Add(new ReceiptClass("Business." + category.CategoryName, status, null, source, category.DeletedCount,
                category.RetainedByLegalHoldCount + category.RetainedByImmutableAuditPolicyCount + category.ExceptionRequiresManualReviewCount, NoteFor(category.CategoryName)));
        }

        classes.Add(new ReceiptClass("AuthoritySecurityJournal", OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, null, "AuthorityPolicy", null, null, "IMMUTABLE_SECURITY_EVIDENCE"));
        classes.Add(new ReceiptClass("IndependentSecurityArchive", OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, null, "AuthorityPolicy", null, null, "IMMUTABLE_SECURITY_EVIDENCE"));
        classes.Add(new ReceiptClass("LedgerCheckpointReceipts", OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, null, "AuthorityPolicy", null, null, "IMMUTABLE_SECURITY_EVIDENCE"));
        classes.Add(new ReceiptClass("AccessRelationshipHistory", OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, null, "AuthorityPolicy", null, c.RemovedRelationshipCount, "REVOKED_RELATIONSHIPS_KEPT_AS_HISTORY"));
        classes.Add(new ReceiptClass("IntegrityAndEncryptionKeyVersions", OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, null, "AuthorityPolicy", null, null, "KEYS_NEVER_DELETED_BY_OFFBOARDING"));
        if (excludedChallengedRecordCount > 0)
        {
            // Not in the portable export (challenge-locked records are never exported for governance): an exception for manual review.
            classes.Add(new ReceiptClass("GovernanceExportExcludedChallengedRecords", OffboardingReceiptStatuses.ExceptionRequiresManualReview, null, "ExportAuthorization", null,
                excludedChallengedRecordCount, "CHALLENGED_RECORDS_EXCLUDED_FROM_EXPORT"));
        }

        if (withheldDocumentCount > 0)
        {
            // BL-DOCSEC-01 DS-2a (OD-DS-11c): Protected documents are never in a governance package (their content is withheld; the
            // manifest lists them with their level): an exception for manual review, never silently "exported".
            classes.Add(new ReceiptClass("GovernanceExportWithheldProtectedDocuments", OffboardingReceiptStatuses.ExceptionRequiresManualReview, null, "ExportAuthorization", null,
                withheldDocumentCount, "PROTECTED_DOCUMENTS_WITHHELD_FROM_EXPORT"));
        }

        // C17 (receipt access): the owners named on the case keep their identity bindings so they can read this receipt and retrieve the bound
        // export until it expires; nothing deletes them automatically afterwards, so they are listed for manual deletion after that date.
        // C17 re-review R-3: registrations that never received accepted content are listed by the Authority itself (the business may have no row).
        if (VerificationCount(c.DispositionVerificationJson, "registrations_without_content_count") is > 0 and var withoutContent)
        {
            classes.Add(new ReceiptClass("AuthorityRegistrationsWithoutContent", OffboardingReceiptStatuses.ExceptionRequiresManualReview, null, "AuthorityRegistry", null, withoutContent,
                "REGISTERED_WITHOUT_ACCEPTED_CONTENT"));
        }

        classes.Add(new ReceiptClass("AuthorityIdentityBindings", OffboardingReceiptStatuses.ExceptionRequiresManualReview, c.ExportArtifactExpiresOn, "AuthorityPolicy", null,
            OffboardingRevocation.Recipients(c).Count, "KEPT_FOR_CASE_OWNERS_RECEIPT_ACCESS_UNTIL_EXPIRY"));

        classes.Add(new ReceiptClass("AuthorityContentManifestsAndLeafDigests", OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, null, "AuthorityPolicy", null, null, "CONTENT_DIGESTS_RETAINED_FOR_VERIFICATION"));
        classes.Add(new ReceiptClass("RevokedAccessGrants", OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, null, "AuthorityPolicy", null,
            c.RevokedGovernanceGrantCount + c.RevokedImportAuthorizationCount + c.WithdrawnPurgeProposalCount + c.RevokedExportAuthorizationCount, "GRANTS_REVOKED_AND_KEPT_AS_HISTORY"));
        // C17 review m9: the bound export stays retrievable by the owners named on the case until it expires.
        // C17 re-review R-8: the bound export's job metadata is kept with its package for the case owners' access; nothing removes it afterwards.
        classes.Add(new ReceiptClass("Business.BoundExportJobMetadata", OffboardingReceiptStatuses.ExceptionRequiresManualReview, c.ExportArtifactExpiresOn, "ExportAuthorization", null, 1,
            "KEPT_WITH_THE_PACKAGE_UNTIL_EXPIRY_THEN_MANUAL_DELETION"));
        classes.Add(new ReceiptClass("PortableExportPackage", OffboardingReceiptStatuses.ScheduledForDeletion, c.ExportArtifactExpiresOn, "ExportAuthorization", null, null,
            c.ExportArtifactExpiresOn is null ? "EXPORT_EXPIRY_UNKNOWN" : "AVAILABLE_TO_CASE_OWNERS_UNTIL_EXPIRY"));
        var backupExpiry = options.ProviderBackupRetentionDays is { } days && c.DispositionReportedOn is { } reported ? reported.AddDays(days) : (DateTimeOffset?)null;
        classes.Add(new ReceiptClass("ProviderBackups", OffboardingReceiptStatuses.ProviderBackupPendingExpiry, backupExpiry, "Configuration", null, null, backupExpiry is null ? "BACKUP_RETENTION_NOT_CONFIGURED" : null));
        return classes;
    }

    /// <summary>C17-M3: the report categories the Authority verifies against its own dispositions and registry.</summary>
    private static readonly HashSet<string> AuthorityVerifiedCategories = new(StringComparer.Ordinal)
    {
        OffboardingDispositionCategories.ArchivedRecords, OffboardingDispositionCategories.DeletedRecords, OffboardingDispositionCategories.SoftDeletedAttachmentVersions,
        OffboardingDispositionCategories.PreEncryptionPlaintextHistory,
    };

    /// <summary>C17-M4: what a disposed class leaves behind, stated on the receipt.</summary>
    private static string? NoteFor(string category) => category switch
    {
        OffboardingDispositionCategories.DirectoryPersonalData => "NAMES_EMAIL_ADDRESSES_PREFERENCES_MEMBERSHIPS_AND_TEAMS",
        OffboardingDispositionCategories.DirectoryIdentifiers => "USER_IDS_AND_SIGN_IN_SUBJECTS_KEPT_FOR_EVIDENCE_AND_RECEIPT_ACCESS",
        OffboardingDispositionCategories.FormDefinitions => "DEFINITIONS_VERSIONS_DRAFTS_FIELDS_AND_RECORD_SHELLS",
        OffboardingDispositionCategories.MigrationImportJobs => "JOBS_PARTS_AND_STAGED_PACKAGE_OBJECTS",
        OffboardingDispositionCategories.OperationalRecords => "DUPLICATE_KEY_MATERIAL_ABANDONMENT_CHECKS_AND_COMMAND_OPERATIONS",
        OffboardingDispositionCategories.OrganizationRecord => "TENANT_ROW_ANCHORS_RETAINED_ROWS",
        OffboardingDispositionCategories.SecurityIncidents => "SECURITY_INCIDENTS_AND_NOTES_NOT_DISPOSED",
        OffboardingDispositionCategories.RetentionAdministration => "DISPOSITION_EVIDENCE_KEPT",
        _ => null,
    };

    private static async Task<OffboardingReceipt> ReceiptAsync(IAuthorityScope scope, OrganizationOffboardingCase c, Guid correlationId, CancellationToken cancellationToken)
    {
        var approvals = await scope.OrganizationOffboarding.GetApprovalsAsync(c.OrganizationOffboardingCaseId, cancellationToken).ConfigureAwait(false);
        var attestations = approvals.Where(a => a.OffboardingStageName == OffboardingStages.Complete && a.ApprovalStateName == OnboardingApprovalStates.Consumed)
            .OrderBy(a => a.ApprovalRecordedOn)
            .Select(a => new OffboardingReceiptAttestation(a.PlatformOperatorId, a.ApprovalEvidenceKindName, Convert.ToHexStringLower(a.ApprovalEvidenceSha256), a.ApprovalRecordedOn)).ToList();
        using var document = JsonDocument.Parse(c.ReceiptJson!);
        var classes = document.RootElement.GetProperty("classes").EnumerateArray().Select(e => new OffboardingReceiptClass(
            e.GetProperty("class_name").GetString()!, e.GetProperty("status").GetString()!,
            e.GetProperty("scheduled_deletion_on").ValueKind == JsonValueKind.Null ? null : e.GetProperty("scheduled_deletion_on").GetDateTimeOffset(),
            e.GetProperty("evidence_source").GetString()!,
            e.GetProperty("deleted_count").ValueKind == JsonValueKind.Null ? null : e.GetProperty("deleted_count").GetInt32(),
            e.GetProperty("retained_count").ValueKind == JsonValueKind.Null ? null : e.GetProperty("retained_count").GetInt32(),
            e.GetProperty("note_code").ValueKind == JsonValueKind.Null ? null : e.GetProperty("note_code").GetString())).ToList();
        return new OffboardingReceipt(c.OrganizationOffboardingCaseId, c.OrganizationId, c.ReceiptJson!, Convert.ToHexStringLower(c.ReceiptSha256!), classes, attestations, c.OffboardingCompletedOn!.Value, correlationId);
    }

    private static string DispositionReport(IReadOnlyList<OffboardingDispositionCategory>? categories)
    {
        if (categories is null || categories.Count is 0 or > MaximumDispositionCategories)
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingDispositionReportInvalid, 422, false, $"1 to {MaximumDispositionCategories} categories are required");
        }

        if (categories.Any(c => c is null || !CategoryPattern().IsMatch(c.CategoryName ?? string.Empty) || c.DeletedCount < 0 || c.RetainedByLegalHoldCount < 0 || c.RetainedByImmutableAuditPolicyCount < 0 || c.ExceptionRequiresManualReviewCount < 0)
            || categories.Select(c => c.CategoryName).Distinct(StringComparer.Ordinal).Count() != categories.Count)
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingDispositionReportInvalid, 422, false, "categories must be distinct names (letters, 3..60) with non-negative counts");
        }

        return CanonicalJson.Serialize(categories.OrderBy(c => c.CategoryName, StringComparer.Ordinal).ToList());
    }

    private static List<OffboardingDispositionCategory> ReadReport(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<OffboardingDispositionCategory>>(json, CanonicalJson.Options) ?? [];

    private sealed record DispositionVerification(string Json, List<string> Mismatches);

    /// <summary>C17 re-review 2 N-1: the sorted ids of a hold snapshot (canonical JSON array).</summary>
    private static string HoldIdsJson(IEnumerable<Domain.Features.Retention.RetentionLegalHold> holds) =>
        CanonicalJson.Serialize(holds.Where(h => h.HoldStatusName == Domain.Features.Retention.RetentionLegalHoldStates.Active).Select(h => h.RetentionLegalHoldId).Order().ToList());

    private static List<Guid> HoldIds(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<Guid>>(json, CanonicalJson.Options) ?? [];

    private static int? VerificationCount(string? json, string property)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;
    }

    /// <summary>
    /// C17-M3: verifies a disposition report against what the Authority itself knows. Records: the registered form records (abandoned
    /// registrations excluded) minus those purged before the case must all be reported, as deleted exactly when the Authority accepted their
    /// purge under the case, otherwise as held (never more than the Active holds cover) or for manual review. Attachment-version and field-history
    /// disposals must equal the dispositions the Authority recorded under the case. The Active holds must still match the evaluated snapshot,
    /// and nothing may be reported deleted while an organization-wide hold is Active. Every required category must be present.
    /// Categories only the business database knows (job metadata, access requests, settings, directory) cannot be counted here; their totals
    /// stay the business engine's report and are named as such on the receipt.
    /// </summary>
    private static async Task<DispositionVerification> VerifyDispositionReportAsync(IAuthorityScope scope, OrganizationOffboardingCase c, IReadOnlyList<OffboardingDispositionCategory> categories,
        string? evidenceMismatch, CancellationToken cancellationToken)
    {
        var mismatches = new List<string>();
        if (evidenceMismatch is not null)
        {
            // BL-DOCSEC-01 DS-2a (C-255): the disposition evidence (export, exclusion inventory, acknowledgements, revocation, holds) changed.
            mismatches.Add("DISPOSITION_EVIDENCE_CHANGED:" + evidenceMismatch);
        }

        var byName = categories.ToDictionary(x => x.CategoryName, StringComparer.Ordinal);
        mismatches.AddRange(OffboardingDispositionCategories.Required.Where(r => !byName.ContainsKey(r)).Select(r => "CATEGORY_MISSING:" + r));

        var organizationId = c.OrganizationId;
        var holds = await scope.Retention.GetLegalHoldsAsync(organizationId, activeOnly: true, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(RetentionPurgeService.LegalHoldSnapshotDigest(holds), c.LegalHoldSnapshotDigestHex, StringComparison.Ordinal))
        {
            mismatches.Add("LEGAL_HOLDS_CHANGED_SINCE_EVALUATION");
        }

        // C17 re-review 2 N-2: a disposal counts against a hold only when it happened after the hold was placed (a hold placed later, while
        // re-evaluating, cannot undo legitimate earlier disposals). Business-only deletions carry no time: they count against an
        // organization hold that existed before the disposition was authorized.
        var organizationHolds = holds.Where(h => h.HoldScopeName == Domain.Features.Retention.RetentionLegalHoldScopes.Organization).ToList();
        var organizationHold = organizationHolds.Count > 0;
        var caseDisposals = new List<Domain.Features.Retention.RecordContentDisposition>();
        foreach (var kind in new[] { Domain.Features.Retention.RecordContentDispositionKinds.RecordPurged, Domain.Features.Retention.RecordContentDispositionKinds.AttachmentVersionDisposed,
                     Domain.Features.Retention.RecordContentDispositionKinds.FieldHistoryDisposed })
        {
            caseDisposals.AddRange((await scope.Retention.GetOrganizationDispositionsAsync(organizationId, kind, cancellationToken).ConfigureAwait(false))
                .Where(d => d.RetentionPurgeAuthorizationId == c.OrganizationOffboardingCaseId));
        }

        if (organizationHolds.Any(h => caseDisposals.Any(d => d.ContentDisposedOn >= h.HoldPlacedOn)
                                       || (c.DispositionAuthorizedOn is { } authorizedOn && h.HoldPlacedOn <= authorizedOn
                                           && categories.Any(x => !AuthorityVerifiedCategories.Contains(x.CategoryName) && x.DeletedCount > 0))))
        {
            mismatches.Add("DELETED_UNDER_ORGANIZATION_HOLD");
        }

        var states = new[]
        {
            ResourceLifecycleStates.Registered, ResourceLifecycleStates.Active, ResourceLifecycleStates.Revoked, ResourceLifecycleStates.Quarantined, ResourceLifecycleStates.Expired,
            ResourceLifecycleStates.Invalidated, ResourceLifecycleStates.Archived,
        };
        var records = await scope.GetResourcesByTypeAsync(organizationId, [ResourceTypeNames.FormRecord], states, cancellationToken).ConfigureAwait(false);
        var purges = await scope.Retention.GetOrganizationDispositionsAsync(organizationId, Domain.Features.Retention.RecordContentDispositionKinds.RecordPurged, cancellationToken).ConfigureAwait(false);
        var purgedByCase = purges.Where(d => d.RetentionPurgeAuthorizationId == c.OrganizationOffboardingCaseId).Select(d => d.FormRecordId).ToHashSet();
        var purgedBefore = purges.Where(d => d.RetentionPurgeAuthorizationId != c.OrganizationOffboardingCaseId && !purgedByCase.Contains(d.FormRecordId)).Select(d => d.FormRecordId).ToHashSet();
        var remainingAll = records.Where(r => !purgedByCase.Contains(r.ResourceEntityId) && !purgedBefore.Contains(r.ResourceEntityId)).ToList();
        // C17 re-review R-3: a registration without accepted content (an interrupted creation) may have no business row at all; the Authority
        // lists it itself for manual review instead of expecting the engine to report it.
        var heads = await scope.GetContentHeadsAsync(organizationId, remainingAll.Select(r => r.ResourceEntityId).ToList(), cancellationToken).ConfigureAwait(false);
        var withContent = heads.Where(h => h.CommittedOperationId is not null && h.CommittedContentRevision > 0).Select(h => h.FormRecordId).ToHashSet();
        var remaining = remainingAll.Where(r => withContent.Contains(r.ResourceEntityId)).ToList();
        var withoutContent = remainingAll.Count - remaining.Count;
        bool Covers(Domain.Features.Retention.RetentionLegalHold h, AuthorityResource r) => h.HoldScopeName == Domain.Features.Retention.RetentionLegalHoldScopes.Organization
            || (h.HoldScopeName == Domain.Features.Retention.RetentionLegalHoldScopes.Form && h.FormDefinitionId == r.ParentResourceEntityId)
            || (h.HoldScopeName == Domain.Features.Retention.RetentionLegalHoldScopes.Record && h.FormRecordId == r.ResourceEntityId);
        bool Held(AuthorityResource r) => holds.Any(h => Covers(h, r));
        var coveredRemaining = remainingAll.Count(Held);
        var purgeTimes = caseDisposals.Where(d => d.DispositionKindName == Domain.Features.Retention.RecordContentDispositionKinds.RecordPurged)
            .GroupBy(d => d.FormRecordId).ToDictionary(g => g.Key, g => g.Min(d => d.ContentDisposedOn));
        var heldDisposed = records.Count(r => purgeTimes.TryGetValue(r.ResourceEntityId, out var purgedOn) && holds.Any(h => Covers(h, r) && purgedOn >= h.HoldPlacedOn));

        OffboardingDispositionCategory Category(string name) => byName.TryGetValue(name, out var found) ? found : new OffboardingDispositionCategory(name, 0, 0, 0, 0);
        var archived = Category(OffboardingDispositionCategories.ArchivedRecords);
        var active = Category(OffboardingDispositionCategories.DeletedRecords);
        var recordsDeleted = archived.DeletedCount + active.DeletedCount;
        var recordsHeld = archived.RetainedByLegalHoldCount + active.RetainedByLegalHoldCount;
        var recordsOpen = recordsHeld + archived.ExceptionRequiresManualReviewCount + active.ExceptionRequiresManualReviewCount
                          + archived.RetainedByImmutableAuditPolicyCount + active.RetainedByImmutableAuditPolicyCount;
        if (recordsDeleted != purgedByCase.Count)
        {
            mismatches.Add("RECORDS_DELETED_COUNT_MISMATCH");
        }

        if (recordsOpen < remaining.Count || recordsOpen > remaining.Count + withoutContent)
        {
            mismatches.Add("RECORDS_REMAINING_COUNT_MISMATCH");
        }

        // C17 re-review R-2: the engine never keeps a record, an attachment version or a history under the immutable-evidence policy.
        foreach (var name in new[] { OffboardingDispositionCategories.ArchivedRecords, OffboardingDispositionCategories.DeletedRecords, OffboardingDispositionCategories.SoftDeletedAttachmentVersions,
                     OffboardingDispositionCategories.PreEncryptionPlaintextHistory })
        {
            if (Category(name).RetainedByImmutableAuditPolicyCount != 0)
            {
                mismatches.Add("IMMUTABLE_POLICY_NOT_APPLICABLE:" + name);
            }
        }

        if (recordsHeld > coveredRemaining)
        {
            mismatches.Add("RECORDS_HELD_COUNT_MISMATCH");
        }

        if (heldDisposed > 0)
        {
            mismatches.Add("HELD_RECORD_DISPOSED");
        }

        var attachmentDisposals = (await scope.Retention.GetOrganizationDispositionsAsync(organizationId, Domain.Features.Retention.RecordContentDispositionKinds.AttachmentVersionDisposed, cancellationToken).ConfigureAwait(false))
            .Count(d => d.RetentionPurgeAuthorizationId == c.OrganizationOffboardingCaseId);
        if (Category(OffboardingDispositionCategories.SoftDeletedAttachmentVersions).DeletedCount != attachmentDisposals)
        {
            mismatches.Add("ATTACHMENT_VERSIONS_DELETED_COUNT_MISMATCH");
        }

        var historyDisposals = (await scope.Retention.GetOrganizationDispositionsAsync(organizationId, Domain.Features.Retention.RecordContentDispositionKinds.FieldHistoryDisposed, cancellationToken).ConfigureAwait(false))
            .Count(d => d.RetentionPurgeAuthorizationId == c.OrganizationOffboardingCaseId);
        if (Category(OffboardingDispositionCategories.PreEncryptionPlaintextHistory).DeletedCount != historyDisposals)
        {
            mismatches.Add("FIELD_HISTORY_DELETED_COUNT_MISMATCH");
        }

        var json = CanonicalJson.Serialize(new
        {
            verification_format = "OffboardingDispositionVerification/v1",
            registered_record_count = records.Count,
            records_purged_by_case_count = purgedByCase.Count,
            records_purged_before_case_count = purgedBefore.Count,
            records_remaining_count = remaining.Count,
            registrations_without_content_count = withoutContent,
            records_remaining_under_hold_count = coveredRemaining,
            attachment_versions_disposed_by_case_count = attachmentDisposals,
            field_histories_disposed_by_case_count = historyDisposals,
            active_legal_hold_count = holds.Count,
            organization_hold_active = organizationHold,
            legal_hold_snapshot_digest_hex = RetentionPurgeService.LegalHoldSnapshotDigest(holds),
            mismatches,
        });
        return new DispositionVerification(json, mismatches);
    }

    /// <summary>
    /// C17 re-review R-4: validates the hold the operators place while re-evaluating (Organization; Form or Record registered in this
    /// organization). Returns whether a hold is placed.
    /// </summary>
    private static async Task<bool> ValidateHoldPlacementAsync(DecisionContext c, CancellationToken cancellationToken)
    {
        var input = c.Input;
        if (input.PlaceHoldScope is null)
        {
            if (input.PlaceHoldFormDefinitionId is not null || input.PlaceHoldFormRecordId is not null)
            {
                throw AuthorityException.Invalid("place_hold_scope is required with a form or record");
            }

            return false;
        }

        var valid = input.PlaceHoldScope switch
        {
            Domain.Features.Retention.RetentionLegalHoldScopes.Organization => input.PlaceHoldFormDefinitionId is null && input.PlaceHoldFormRecordId is null,
            Domain.Features.Retention.RetentionLegalHoldScopes.Form => input.PlaceHoldFormDefinitionId is not null && input.PlaceHoldFormRecordId is null,
            Domain.Features.Retention.RetentionLegalHoldScopes.Record => input.PlaceHoldFormDefinitionId is null && input.PlaceHoldFormRecordId is not null,
            _ => false,
        };
        if (!valid)
        {
            throw AuthorityException.Invalid("place_hold_scope must be Organization, Form with place_hold_form_definition_id, or Record with place_hold_form_record_id");
        }

        var target = input.PlaceHoldFormDefinitionId is { } form
            ? await c.Scope.FindResourceAsync(c.Case.OrganizationId, ResourceTypeNames.FormDefinition, form, cancellationToken).ConfigureAwait(false)
            : input.PlaceHoldFormRecordId is { } record ? await c.Scope.FindResourceAsync(c.Case.OrganizationId, ResourceTypeNames.FormRecord, record, cancellationToken).ConfigureAwait(false) : null;
        if (input.PlaceHoldScope != Domain.Features.Retention.RetentionLegalHoldScopes.Organization && target is null)
        {
            throw AuthorityException.Invalid("the form or record is not registered in this organization");
        }

        return true;
    }

    /// <summary>C17-M5: the Active Authority-held holds still match the snapshot the case bound at EvaluateHolds.</summary>
    private static async Task RequireHoldSnapshotAsync(IAuthorityScope scope, OrganizationOffboardingCase c, CancellationToken cancellationToken)
    {
        var holds = await scope.Retention.GetLegalHoldsAsync(c.OrganizationId, activeOnly: true, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(RetentionPurgeService.LegalHoldSnapshotDigest(holds), c.LegalHoldSnapshotDigestHex, StringComparison.Ordinal))
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, 409, false, "the organization's legal holds changed since they were evaluated; two operators re-evaluate them (ReevaluateHolds) first");
        }
    }

    // ---- shared ----

    /// <summary>An enabled Organization Owner of the organization; a bound non-owner is forbidden; anyone else gets not found.</summary>
    private static async Task<(IdentityBinding Binding, DesiredStateGraph Graph)> RequireOwnerAsync(IAuthorityScope scope, OrganizationAuthorizationState state, VerifiedActor actor, CancellationToken cancellationToken)
    {
        BoundActor bound;
        try
        {
            bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityException ex) when (ex.ErrorCode == AuthorityErrorCodes.ActorNotBound)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        if (!graph.HasOrganizationRole(state.OrganizationId, bound.Binding.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
        {
            throw AuthorityException.Forbidden("only an Organization Owner can request or withdraw offboarding");
        }

        return (bound.Binding, graph);
    }

    /// <summary>An enabled owner (true) or an owner named on <paramref name="offboardingCase"/> when it was requested (false); anyone else: not found.</summary>
    private static async Task<(IdentityBinding Binding, bool IsOwner)> ReaderAsync(IAuthorityScope scope, OrganizationAuthorizationState state, VerifiedActor actor, OrganizationOffboardingCase? offboardingCase, CancellationToken cancellationToken)
    {
        var binding = await scope.FindIdentityBindingAsync(state.OrganizationId, actor.IssuerUri, actor.SubjectIdentifier, cancellationToken).ConfigureAwait(false);
        if (binding is null)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (binding.IdentityBindingEnabled)
        {
            var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
            if (graph.HasOrganizationRole(state.OrganizationId, binding.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
            {
                return (binding, true);
            }
        }

        // C17 review m4: an owner named on the case keeps the read only while their membership stays enabled.
        if (offboardingCase is not null && binding.IdentityBindingEnabled && Recipients(offboardingCase).Contains(binding.AuthorityUserId))
        {
            return (binding, false);
        }

        throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
    }

    private static IReadOnlyList<Guid> Recipients(OrganizationOffboardingCase c) => OffboardingRevocation.Recipients(c);

    private static string EffectiveState(OrganizationOffboardingCase c) =>
        c.OffboardingStateName is OffboardingStates.Paused or OffboardingStates.Failed && c.InterruptedStateName is { } interrupted ? interrupted : c.OffboardingStateName;

    private static string? NextStage(OrganizationOffboardingCase c) => OffboardingStages.Next(c.OffboardingStateName, OffboardingStages.DispositionAuthorized(c));

    private static OffboardingCaseStatus Status(OrganizationOffboardingCase c) => new(
        c.OrganizationOffboardingCaseId, c.OrganizationId, c.OffboardingStateName, c.InterruptedStateName, NextStage(c),
        !OffboardingStates.IsTerminal(c.OffboardingStateName) && c.OffboardingFrozenOn is null,
        c.RequestedByAuthorityUserId, c.OffboardingReasonText, c.OffboardingRequestedOn, c.OffboardingVerifiedOn, c.OffboardingApprovedOn, c.OffboardingFrozenOn, c.OffboardingExportedOn,
        c.ExportJobId, c.HoldsEvaluatedOn, c.LegalHoldDeterminationName, c.AccessRevokedOn, c.DispositionAuthorizedOn, c.DispositionReportedOn, c.OffboardingCompletedOn, c.CaseClosedOn,
        c.CaseClosureReasonName, c.OffboardingStateName == OffboardingStates.Completed && c.ReceiptJson is not null, c.CaseRowRevision);

    private async Task<OffboardingCaseDetail> DetailAsync(IAuthorityScope scope, OrganizationAuthorizationState state, OrganizationOffboardingCase c, PlatformOperator me, Guid correlationId, CancellationToken cancellationToken,
        Guid? exportJobId = null, OffboardingExclusionInventoryView? openStageInventory = null)
    {
        // BL-DOCSEC-01 DS-2a (C-255): the stored preview and binding inventory; for a case exported before C-255 the Authority computes the
        // binding inventory for display (not stored: the AuthorizeDisposition stage binds it), or names why it cannot (fail closed, never zero).
        var preview = c.VerificationInventoryJson is { } previewJson && c.VerificationInventorySha256 is { } previewSha ? InventoryView(previewJson, previewSha, true) : null;
        OffboardingExclusionInventoryView? inventory = null;
        string? inventoryUnavailable = null;
        if (c.ExclusionInventoryJson is { } inventoryJson && c.ExclusionInventorySha256 is { } inventorySha)
        {
            inventory = InventoryView(inventoryJson, inventorySha, true);
        }
        else if (c.ExportJobId is { } jobId && !OffboardingStates.IsTerminal(c.OffboardingStateName) && c.DispositionReportJson is null)
        {
            try
            {
                var evidence = await evidencePort.GetAsync(scope, c.OrganizationId, jobId, cancellationToken).ConfigureAwait(false);
                var computed = await OffboardingExclusionInventory.BindingAsync(scope, c.OrganizationId, c.OrganizationOffboardingCaseId, evidence, cancellationToken).ConfigureAwait(false);
                inventory = InventoryView(computed.Json, computed.Sha256, false);
            }
            catch (AuthorityException ex)
            {
                inventoryUnavailable = ex.ErrorCode;
            }
        }

        // Review B2: the inventory the approvers of the open stage review before they approve (Verify/Freeze preview; Export binding inventory
        // of the named export). Computed from the Authority's state now, never stored by a view; a failure is named, never shown as zero.
        var next = NextStage(c);
        string? openStageUnavailable = null;
        if (openStageInventory is null && c.OffboardingStateName is not (OffboardingStates.Paused or OffboardingStates.Failed))
        {
            try
            {
                if (next is OffboardingStages.Verify or OffboardingStages.Freeze)
                {
                    var computed = await OffboardingExclusionInventory.PreviewAsync(scope, state, c.OrganizationOffboardingCaseId, Now(), cancellationToken).ConfigureAwait(false);
                    openStageInventory = InventoryView(computed.Json, computed.Sha256, false);
                }
                else if (next == OffboardingStages.Export && exportJobId is { } named)
                {
                    var evidence = await evidencePort.GetAsync(scope, c.OrganizationId, named, cancellationToken).ConfigureAwait(false);
                    var computed = await OffboardingExclusionInventory.BindingAsync(scope, c.OrganizationId, c.OrganizationOffboardingCaseId, evidence, cancellationToken).ConfigureAwait(false);
                    openStageInventory = InventoryView(computed.Json, computed.Sha256, false);
                }
            }
            catch (AuthorityException ex)
            {
                openStageUnavailable = ex.ErrorCode;
            }
        }

        var approvals = await scope.OrganizationOffboarding.GetApprovalsAsync(c.OrganizationOffboardingCaseId, cancellationToken).ConfigureAwait(false);
        var operators = (await scope.GetPlatformOperatorsAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(o => o.PlatformOperatorId);
        var revoked = c.AccessRevokedOn is not null;
        return new OffboardingCaseDetail(Status(c), state.OrganizationDisplayName,
            next is null ? 0 : approvals.Count(a => a.OffboardingStageName == next && a.ApprovalStateName == OnboardingApprovalStates.Valid), next is null ? 0 : OffboardingStages.RequiredApprovals(next),
            approvals.OrderBy(a => a.ApprovalRecordedOn).Select(a => new OffboardingApprovalView(a.OrganizationOffboardingApprovalId, a.OffboardingStageName, a.PlatformOperatorId,
                operators.TryGetValue(a.PlatformOperatorId, out var o) ? o.OperatorDisplayName : string.Empty, a.PlatformOperatorId == me.PlatformOperatorId, a.ApprovalJustificationText,
                a.ApprovalRecordedOn, a.ApprovalStateName, a.ApprovalClosureReasonName, a.ApprovalStatementSchemaVersion, a.DestructionAcknowledged,
                a.AcknowledgedExclusionInventorySha256 is null ? null : Convert.ToHexStringLower(a.AcknowledgedExclusionInventorySha256))).ToList(),
            revoked ? c.RevokedSessionCount : null, revoked ? c.RevokedUnlockCount : null, revoked ? c.RevokedExportAuthorizationCount : null, revoked ? c.RemovedRelationshipCount : null,
            c.RevocationSecurityCommandId, c.DispositionReportJson, c.ReceiptSha256 is null ? null : Convert.ToHexStringLower(c.ReceiptSha256), c.LastFailureCode,
            state.OrganizationWriteFenceEnabled, correlationId, preview, inventory, inventoryUnavailable, OffboardingDispositionEvidence.StateOf(c), c.DispositionEvidenceGeneration,
            c.DispositionEvidenceInvalidationCode, openStageInventory, openStageUnavailable);
    }

    private static OffboardingExclusionInventoryView InventoryView(string json, byte[] sha256, bool stored)
    {
        var s = OffboardingExclusionInventory.Summarize(json);
        return new OffboardingExclusionInventoryView(s.InventoryKind, Convert.ToHexStringLower(sha256), stored, s.ExportFidelity, s.IncludedRecordCount, s.IncludedDocumentVersionCount,
            s.WithheldProtectedDocumentCount, s.WithheldProtectedDocumentVersionCount, s.ExcludedChallengedRecordCount, s.QuarantinedRecordCount, s.UnexportableDocumentVersionCount,
            s.OrganizationDeletedRecordCount, s.DestroyedWithoutTransferCount, s.DestructionAcknowledgementRequired, s.RetainedVersionEvidence, json,
            s.IncludedRetainedVersionCount, s.WithheldRetainedVersionCount, s.RecordValueHistoryRecordCount, s.RecordValueHistoryRevisionCount, s.FullFidelityPreservation);
    }

    private static List<OrganizationOffboardingApproval> CloseOpenApprovals(List<OrganizationOffboardingApproval> approvals, string reason, DateTimeOffset now)
    {
        var closing = approvals.Where(a => a.ApprovalStateName == OnboardingApprovalStates.Valid).ToList();
        foreach (var approval in closing)
        {
            Close(approval, OnboardingApprovalStates.Invalidated, reason, now);
        }

        return closing;
    }

    private static void Close(OrganizationOffboardingApproval approval, string state, string reason, DateTimeOffset now)
    {
        approval.ApprovalStateName = state;
        approval.ApprovalClosedOn = now;
        approval.ApprovalClosureReasonName = reason;
    }

    private static async Task<HashSet<Guid>> ActiveOperatorIdsAsync(IAuthorityScope scope, CancellationToken cancellationToken) =>
        (await scope.GetPlatformOperatorsAsync(cancellationToken).ConfigureAwait(false)).Where(o => o.OperatorStatusName == PlatformOperatorStates.Active).Select(o => o.PlatformOperatorId).ToHashSet();

    private static string RequireText(string? text, string message)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length is < 10 or > 500 || trimmed.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\r' or '\t')))
        {
            throw AuthorityException.Invalid(message);
        }

        return trimmed;
    }

    /// <summary>The trusted clock truncated to PostgreSQL's microseconds, so statements recomputed from stored rows are identical.</summary>
    private DateTimeOffset Now()
    {
        var exact = clock.GetUtcNow();
        return new DateTimeOffset(exact.UtcTicks - (exact.UtcTicks % 10), TimeSpan.Zero);
    }

    private static string Cursor(OrganizationOffboardingCase c) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(c.OffboardingRequestedOn.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":" + c.OrganizationOffboardingCaseId.ToString("N")));

    private static (DateTimeOffset, Guid)? ParseCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return null;
        }

        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split(':');
            if (parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && Guid.TryParseExact(parts[1], "N", out var id))
            {
                return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
            }
        }
        catch (FormatException)
        {
        }

        throw new AuthorityException(AuthorityErrorCodes.CursorInvalid, 400, false, "the cursor is not valid");
    }

    private async Task<string> TryDeliverAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await journal.DeliverAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ArchiveUnavailableException)
        {
            return ArchiveDeliveryStates.Pending;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]{8,128}$")]
    private static partial Regex IdempotencyKeyPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9 ._:/#-]{2,99}$")]
    private static partial Regex ReferencePattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256HexPattern();

    [GeneratedRegex("^[A-Za-z]{3,60}$")]
    private static partial Regex CategoryPattern();
}
