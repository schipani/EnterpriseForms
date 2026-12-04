using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Phase C16 (C13 WP-0 §18 R4 and R14; C-221, C-226): two-person import operator approvals, held and decided by the Authority.
/// <list type="bullet">
/// <item>Who: an enabled identity holding <c>system_administrator</c> (administer_security, the organization Security Administrator) or
/// <c>organization_owner</c> in the organization; nobody else, never the importer as such. The decision is the desired-state graph's.</item>
/// <item>Step-up (PB-08 gate) for request, approval and rejection; the approver must be a different person than the requester.</item>
/// <item>One open approval per action (and job); a request and its approval expire 24 h after the request; an approved action is executed
/// once by the business (which reads the Authority's evidence for a release) and reported completed.</item>
/// </list>
/// Every transition is journaled on the audit stream (identifiers, codes, counts and times; never the reason text, a key or a record id);
/// nothing here is a security command or advances the authorization revision. The approval confers no record access and no key access.
/// </summary>
public sealed class ImportOperatorApprovalService(IAuthorityStore store, TimeProvider clock, HumanCommandStepUpGate stepUp)
{
    /// <summary>How long a request (and its approval) stays executable.</summary>
    public static readonly TimeSpan ApprovalLifetime = TimeSpan.FromHours(24);

    public const int MinimumReasonLength = 10;

    public const int MaximumReasonLength = 500;

    private const int MaximumListed = 200;

    public async Task<ImportOperatorApprovalState> RequestAsync(VerifiedActor actor, RequestImportOperatorApprovalRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reason = request.ApprovalRequestReason?.Trim() ?? string.Empty;
        if (!ImportOperatorActions.IsKnown(request.OperatorActionName) || reason.Length is < MinimumReasonLength or > MaximumReasonLength
            || (request.OperatorActionName == ImportOperatorActions.ReleaseImportSourceKeys && (request.ImportJobId is not { } job || job == Guid.Empty || request.ExpectedMacKeyVersion is not null))
            || (request.OperatorActionName == ImportOperatorActions.RotateImportDuplicateMacKey && (request.ImportJobId is not null || request.ExpectedMacKeyVersion is not >= 0)))
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalInvalid, 422, false,
                $"a known operator action, the import job (release) or the current MAC key version (rotation), and a reason of {MinimumReasonLength}..{MaximumReasonLength} characters are required");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound) = await RequireOperatorAsync(scope, request.OrganizationId, actor, lockOrganization: true, cancellationToken).ConfigureAwait(false);
        stepUp.RequireStepUp(request.StepUpEvidence);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var now = clock.GetUtcNow();
        var open = (await scope.ImportAuthorizations.GetOperatorApprovalsAsync(state.OrganizationId, openOnly: true, MaximumListed, cancellationToken).ConfigureAwait(false))
            .Where(a => a.OperatorActionName == request.OperatorActionName && a.ImportJobId == request.ImportJobId).ToList();
        foreach (var stale in open.Where(a => now >= a.ApprovalExpiresOn))
        {
            stale.ApprovalStatusName = ImportOperatorApprovalStates.Expired; // lazily recorded; the expiry itself is derivable from the row
        }

        if (open.Any(a => now < a.ApprovalExpiresOn))
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalConflict, 409, false, "an open approval of this operator action already exists");
        }

        var approval = new ImportOperatorApproval
        {
            ImportOperatorApprovalId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            OperatorActionName = request.OperatorActionName,
            ImportJobId = request.ImportJobId,
            ExpectedMacKeyVersion = request.ExpectedMacKeyVersion,
            RequestedByAuthorityUserId = bound.AuthorityUserId,
            ApprovalRequestReason = reason,
            ApprovalRequestedOn = now,
            ApprovalExpiresOn = now.Add(ApprovalLifetime),
            ApprovalStatusName = ImportOperatorApprovalStates.Requested,
        };
        scope.ImportAuthorizations.AddOperatorApproval(approval);
        Journal(scope, state, ImportOperatorJournalKinds.Requested, approval, bound.AuthorityUserId, correlationId);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(approval, bound.AuthorityUserId, now, correlationId);
    }

    public async Task<ImportOperatorApprovalList> ListAsync(VerifiedActor actor, ImportOperatorApprovalsQuery query, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound) = await RequireOperatorAsync(scope, query.OrganizationId, actor, lockOrganization: false, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var items = await scope.ImportAuthorizations.GetOperatorApprovalsAsync(state.OrganizationId, query.OpenOnly, MaximumListed, cancellationToken).ConfigureAwait(false);
        return new ImportOperatorApprovalList([.. items.Select(a => ToState(a, bound.AuthorityUserId, now, correlationId)).Where(a => !query.OpenOnly || ImportOperatorApprovalStates.IsOpen(a.ApprovalStatusName))],
            true, correlationId);
    }

    /// <summary>The approval as the requester or another authorized person sees it (404 for another organization's or an absent one).</summary>
    public async Task<ImportOperatorApprovalState> GetAsync(VerifiedActor actor, Guid importOperatorApprovalId, Guid organizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound) = await RequireOperatorAsync(scope, organizationId, actor, lockOrganization: false, cancellationToken).ConfigureAwait(false);
        var approval = await FindAsync(scope, state.OrganizationId, importOperatorApprovalId, cancellationToken).ConfigureAwait(false);
        return ToState(approval, bound.AuthorityUserId, clock.GetUtcNow(), correlationId);
    }

    public Task<ImportOperatorApprovalState> ApproveAsync(VerifiedActor actor, Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, Guid correlationId, CancellationToken cancellationToken) =>
        DecideAsync(actor, importOperatorApprovalId, request, ImportOperatorApprovalStates.Approved, correlationId, cancellationToken);

    public Task<ImportOperatorApprovalState> RejectAsync(VerifiedActor actor, Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, Guid correlationId, CancellationToken cancellationToken) =>
        DecideAsync(actor, importOperatorApprovalId, request, ImportOperatorApprovalStates.Rejected, correlationId, cancellationToken);

    /// <summary>The requester withdraws an open approval (no step-up: it only removes a pending permission).</summary>
    public async Task<ImportOperatorApprovalState> WithdrawAsync(VerifiedActor actor, Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound) = await RequireOperatorAsync(scope, request.OrganizationId, actor, lockOrganization: true, cancellationToken).ConfigureAwait(false);
        var approval = await FindAsync(scope, state.OrganizationId, importOperatorApprovalId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (approval.RequestedByAuthorityUserId != bound.AuthorityUserId)
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalNotAllowed, 403, false, "only the requester may withdraw an approval");
        }

        RequireOpen(approval, now);
        approval.ApprovalStatusName = ImportOperatorApprovalStates.Withdrawn;
        approval.ApprovalDecidedOn = now;
        Journal(scope, state, ImportOperatorJournalKinds.Withdrawn, approval, bound.AuthorityUserId, correlationId);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(approval, bound.AuthorityUserId, now, correlationId);
    }

    /// <summary>
    /// The business reports that it executed an approved, unexpired action (the requester's or the approver's session). Idempotent: a
    /// completed approval is returned unchanged. Only counts are recorded.
    /// </summary>
    public async Task<ImportOperatorApprovalState> CompleteAsync(VerifiedActor actor, Guid importOperatorApprovalId, CompleteImportOperatorApprovalRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CompletedMacKeyVersion is < 1 || request.ReleasedLedgerEntryCount is < 0)
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalInvalid, 422, false, "completion counts must not be negative");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound) = await RequireOperatorAsync(scope, request.OrganizationId, actor, lockOrganization: true, cancellationToken).ConfigureAwait(false);
        var approval = await FindAsync(scope, state.OrganizationId, importOperatorApprovalId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (bound.AuthorityUserId != approval.RequestedByAuthorityUserId && bound.AuthorityUserId != approval.DecidedByAuthorityUserId)
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalNotAllowed, 403, false, "only the requester or the approver may complete an approval");
        }

        if (approval.ApprovalStatusName == ImportOperatorApprovalStates.Completed)
        {
            return ToState(approval, bound.AuthorityUserId, now, correlationId);
        }

        RequireExecutable(approval, now);
        if ((approval.OperatorActionName == ImportOperatorActions.RotateImportDuplicateMacKey) != (request.CompletedMacKeyVersion is not null)
            || (approval.OperatorActionName == ImportOperatorActions.ReleaseImportSourceKeys) != (request.ReleasedLedgerEntryCount is not null))
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalInvalid, 422, false, "a rotation reports the new key version; a release reports its ledger entry count");
        }

        // C16-AIR-10: a rotation creates exactly the next key version; anything else would journal evidence that misstates it.
        if (approval.OperatorActionName == ImportOperatorActions.RotateImportDuplicateMacKey && request.CompletedMacKeyVersion != approval.ExpectedMacKeyVersion + 1)
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalInvalid, 422, false, "a rotation completes with the expected key version plus one");
        }

        approval.ApprovalStatusName = ImportOperatorApprovalStates.Completed;
        approval.ApprovalCompletedOn = now;
        approval.CompletedMacKeyVersion = request.CompletedMacKeyVersion;
        approval.ReleasedLedgerEntryCount = request.ReleasedLedgerEntryCount;
        Journal(scope, state, ImportOperatorJournalKinds.Completed, approval, bound.AuthorityUserId, correlationId);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(approval, bound.AuthorityUserId, now, correlationId);
    }

    /// <summary>
    /// Whether an approval is executable now: Approved and unexpired (also checked by the business before executing, and again by
    /// <see cref="CompleteAsync"/>). Throws the typed conflict otherwise.
    /// </summary>
    public static void RequireExecutable(ImportOperatorApproval approval, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (approval.ApprovalStatusName != ImportOperatorApprovalStates.Approved || now >= approval.ApprovalExpiresOn)
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalConflict, 409, false, "the approval is not approved, or it expired");
        }
    }

    private async Task<ImportOperatorApprovalState> DecideAsync(VerifiedActor actor, Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, string decision, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound) = await RequireOperatorAsync(scope, request.OrganizationId, actor, lockOrganization: true, cancellationToken).ConfigureAwait(false);
        stepUp.RequireStepUp(request.StepUpEvidence);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var approval = await FindAsync(scope, state.OrganizationId, importOperatorApprovalId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (approval.RequestedByAuthorityUserId == bound.AuthorityUserId)
        {
            // Two-person rule: the requester can never decide their own request.
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalNotAllowed, 403, false, "a different Security Administrator or Organization Owner must decide this request");
        }

        if (approval.ApprovalStatusName != ImportOperatorApprovalStates.Requested || now >= approval.ApprovalExpiresOn)
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalConflict, 409, false, "the approval is no longer awaiting a decision");
        }

        approval.ApprovalStatusName = decision;
        approval.DecidedByAuthorityUserId = bound.AuthorityUserId;
        approval.ApprovalDecidedOn = now;
        Journal(scope, state, decision == ImportOperatorApprovalStates.Approved ? ImportOperatorJournalKinds.Approved : ImportOperatorJournalKinds.Rejected, approval, bound.AuthorityUserId, correlationId);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(approval, bound.AuthorityUserId, now, correlationId);
    }

    /// <summary>The caller bound and holding Security Administrator or Organization Owner in the organization (403 otherwise).</summary>
    private static async Task<(OrganizationAuthorizationState State, BoundActor Bound)> RequireOperatorAsync(IAuthorityScope scope, Guid organizationId, VerifiedActor actor, bool lockOrganization, CancellationToken cancellationToken)
    {
        var state = (lockOrganization ? await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false) : await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false))
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        if (!IsOperator(graph, state.OrganizationId, bound.AuthorityUserId))
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalNotAllowed, 403, false, "import operator approvals require a Security Administrator or an Organization Owner");
        }

        return (state, bound);
    }

    internal static bool IsOperator(DesiredStateGraph graph, Guid organizationId, Guid userId) =>
        graph.HasOrganizationRole(organizationId, userId, OrganizationRoleNames.SystemAdministrator) || graph.HasOrganizationRole(organizationId, userId, OrganizationRoleNames.OrganizationOwner);

    private static async Task<ImportOperatorApproval> FindAsync(IAuthorityScope scope, Guid organizationId, Guid importOperatorApprovalId, CancellationToken cancellationToken)
    {
        var approval = await scope.ImportAuthorizations.FindOperatorApprovalAsync(importOperatorApprovalId, cancellationToken).ConfigureAwait(false);
        return approval is not null && approval.OrganizationId == organizationId
            ? approval
            : throw new AuthorityException(ImportErrorCodes.OperatorApprovalNotFound, 404, false, "the import operator approval is not available");
    }

    private static void RequireOpen(ImportOperatorApproval approval, DateTimeOffset now)
    {
        if (!ImportOperatorApprovalStates.IsOpen(approval.ApprovalStatusName) || now >= approval.ApprovalExpiresOn)
        {
            throw new AuthorityException(ImportErrorCodes.OperatorApprovalConflict, 409, false, "the approval is no longer open");
        }
    }

    private void Journal(IAuthorityScope scope, OrganizationAuthorizationState state, string kind, ImportOperatorApproval approval, Guid actorUserId, Guid correlationId) =>
        AuditJournal.Append(scope, state, kind, new OperatorApprovalBody(approval.ImportOperatorApprovalId, approval.OperatorActionName, approval.ImportJobId, approval.ExpectedMacKeyVersion, actorUserId,
            approval.RequestedByAuthorityUserId, approval.DecidedByAuthorityUserId, approval.ApprovalStatusName, approval.ApprovalExpiresOn, approval.CompletedMacKeyVersion, approval.ReleasedLedgerEntryCount,
            correlationId), clock);

    private static ImportOperatorApprovalState ToState(ImportOperatorApproval a, Guid callerUserId, DateTimeOffset now, Guid correlationId) =>
        new(a.ImportOperatorApprovalId, a.OperatorActionName, a.ImportJobId, a.ExpectedMacKeyVersion, a.RequestedByAuthorityUserId, a.ApprovalRequestReason, a.ApprovalRequestedOn, a.ApprovalExpiresOn,
            ImportOperatorApprovalStates.IsOpen(a.ApprovalStatusName) && now >= a.ApprovalExpiresOn ? ImportOperatorApprovalStates.Expired : a.ApprovalStatusName,
            a.DecidedByAuthorityUserId, a.ApprovalDecidedOn, a.ApprovalCompletedOn, a.CompletedMacKeyVersion, a.ReleasedLedgerEntryCount, a.RequestedByAuthorityUserId == callerUserId, correlationId,
            a.DecidedByAuthorityUserId == callerUserId);

    // Journal body: identifiers, codes, counts and times only (never the reason text, a key, a source key or a record id).
    private sealed record OperatorApprovalBody(Guid ImportOperatorApprovalId, string OperatorAction, Guid? ImportJobId, int? ExpectedMacKeyVersion, Guid AuthorityUserId, Guid RequestedByAuthorityUserId,
        Guid? DecidedByAuthorityUserId, string ApprovalStatus, DateTimeOffset ExpiresOn, int? CompletedMacKeyVersion, int? ReleasedLedgerEntryCount, Guid CorrelationId);
}

/// <summary>Phase C16: the import operator approval journal event kinds on the audit stream (allowlisted in SecurityCommandTimelineCatalog).</summary>
public static class ImportOperatorJournalKinds
{
    public const string Requested = "ImportOperatorApprovalRequested";
    public const string Approved = "ImportOperatorApprovalApproved";
    public const string Rejected = "ImportOperatorApprovalRejected";
    public const string Withdrawn = "ImportOperatorApprovalWithdrawn";
    public const string Completed = "ImportOperatorApprovalCompleted";
}
