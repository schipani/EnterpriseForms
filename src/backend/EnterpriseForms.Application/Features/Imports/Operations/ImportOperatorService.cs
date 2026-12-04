using System.Security.Cryptography;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sweeping;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Operations;

/// <summary>
/// Phase C16 (C13 WP-0 §18 R4 and R14; C-221, C-226): the import operator workflow of an organization's Security Administrators and
/// Organization Owners.
/// <list type="bullet">
/// <item><b>Who and how</b> is decided by the Authority only (<see cref="IImportOperatorAuthority"/>): the role (Security Administrator or
/// Organization Owner; never the importer as such), fresh step-up for a request, an approval and a rejection, the two-person rule (the
/// approver is a different person), one open approval per action and job, and a 24 h expiry. Every page read asks the Authority first, so a
/// caller without the role sees nothing of the organization's imports.</item>
/// <item><b>Release</b> (R4): an approved release is executed by <see cref="ImportSweeperService.ReleaseHeldKeysAsync"/> from the Authority's
/// evidence only; the job id comes from the Authority-held approval, never from the request.</item>
/// <item><b>Rotation</b> (R14): an approved rotation inserts the next duplicate-ledger MAC key version — a fresh random 256-bit key wrapped
/// under the organization's <c>import-duplicate-mac</c> purpose — in one idempotent insert, which is the atomic current-version switch (the
/// highest version is current). In-flight imports keep the version captured at their approval (their rows store it); every earlier version
/// is retained, because ledger entries keep their version and cannot be re-keyed (retirement only after the C16 retention purge removes its
/// entries; not done here). Rewrapping under a new wrapping-key version is a separate key-service operation. Backup and DR (G14): every
/// wrapped version lives in <c>import_duplicate_mac_keys</c> and must be backed up with the KEK versions that wrap it; a leaked MAC key allows
/// brute force of low-entropy source keys, so the compromise response is an immediate rotation plus the retention purge of affected entries.
/// The audit event names the old and new versions, the approval and the reason, never key material.</item>
/// </list>
/// The Authority's <c>Complete</c> records the execution; a crash between the execution and the completion is repaired by
/// <see cref="ExecuteAsync"/> (the release and the rotation are idempotent).
/// </summary>
public sealed class ImportOperatorService(IBusinessStore store, IImportOperatorAuthority authority, ImportSweeperService sweeper, IImportStagingCipher cipher, TimeProvider clock)
{
    private const int MaximumUnresolvedJobs = 50;

    public async Task<ImportOperationsResponse> GetAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // The Authority decides who may see this page (403 IMPORT_OPERATOR_APPROVAL_NOT_ALLOWED otherwise), before anything is read here.
        var approvals = await authority.ListApprovalsAsync(context.ToDelegatedUser(), new AuthorityImportOperatorApprovalsQuery(context.OrganizationId, OpenOnly: false), cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var jobs = await scope.GetUnresolvedImportJobsAsync(context.OrganizationId, MaximumUnresolvedJobs, cancellationToken).ConfigureAwait(false);
        var keys = await scope.GetImportDuplicateMacKeysAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var people = (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId, u => u.DisplayName);
        var current = keys.Count == 0 ? 0 : keys.Max(k => k.DuplicateMacKeyVersion);
        return new ImportOperationsResponse(
            [.. jobs.Select(j => new UnresolvedImportJobResponse(j.ImportJobId, j.TargetFormDefinitionId, j.ImportJobState, j.TerminalOn, j.DuplicateDetectionEnabled, j.OutcomeEvidenceReadOn is null,
                j.DuplicateDetectionEnabled && j.LedgerReconciledOn is null, j.EvidenceReconciliationStoppedOn is not null, j.EvidenceReconciliationAttemptCount, j.ApprovedKeyedItemCount))],
            [.. approvals.Items.Take(50).Select(a => ToResponse(a, people))],
            current,
            [.. keys.OrderByDescending(k => k.DuplicateMacKeyVersion).Select(k => new ImportMacKeyVersionResponse(k.DuplicateMacKeyVersion, k.MacKeyCreatedOn, k.DuplicateMacKeyVersion == current))]);
    }

    /// <summary>Requests a two-person release of the job's held keys (the job must be an ended import of the organization that still holds keys).</summary>
    public async Task<ImportOperatorApprovalResponse> RequestReleaseAsync(RequestContext context, Guid importJobId, RequestImportKeyReleaseRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var job = await scope.FindImportJobOfTenantAsync(context.OrganizationId, importJobId, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                // The Authority still decides the role; an absent job is refused after its check so a non-operator learns nothing.
                await authority.ListApprovalsAsync(context.ToDelegatedUser(), new AuthorityImportOperatorApprovalsQuery(context.OrganizationId), cancellationToken).ConfigureAwait(false);
                throw new BusinessException(ImportErrorCodes.NotFound, 404, "import job not found");
            }

            if (!ImportJobStates.IsTerminal(job.ImportJobState) || (job.OutcomeEvidenceReadOn is not null && (!job.DuplicateDetectionEnabled || job.LedgerReconciledOn is not null)))
            {
                throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "only an ended import that still holds its source keys can be released");
            }
        }

        var approval = await authority.RequestApprovalAsync(context.ToDelegatedUser(), new AuthorityRequestImportOperatorApprovalRequest(context.OrganizationId, AuthorityImportOperatorActions.ReleaseImportSourceKeys,
            importJobId, null, request.ApprovalRequestReason ?? string.Empty, ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), cancellationToken).ConfigureAwait(false);
        await RecordAsync(context, AuditActions.ImportOperatorApprovalRequested, "an import operator approval was requested", approval, cancellationToken, withReason: true).ConfigureAwait(false);
        return await ResponseAsync(context, approval, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Requests a two-person rotation of the organization's duplicate-ledger MAC key (bound to the current version as a concurrency token).</summary>
    public async Task<ImportOperatorApprovalResponse> RequestMacKeyRotationAsync(RequestContext context, RequestImportMacKeyRotationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        int current;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var keys = await scope.GetImportDuplicateMacKeysAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
            current = keys.Count == 0 ? 0 : keys.Max(k => k.DuplicateMacKeyVersion);
        }

        var approval = await authority.RequestApprovalAsync(context.ToDelegatedUser(), new AuthorityRequestImportOperatorApprovalRequest(context.OrganizationId, AuthorityImportOperatorActions.RotateImportDuplicateMacKey,
            null, current, request.ApprovalRequestReason ?? string.Empty, ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), cancellationToken).ConfigureAwait(false);
        await RecordAsync(context, AuditActions.ImportOperatorApprovalRequested, "an import operator approval was requested", approval, cancellationToken, withReason: true).ConfigureAwait(false);
        return await ResponseAsync(context, approval, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Approves (a different person, step-up, decided by the Authority) and executes the approved action at once.</summary>
    public async Task<ImportOperatorApprovalResponse> ApproveAsync(RequestContext context, Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var approval = await authority.ApproveAsync(context.ToDelegatedUser(), importOperatorApprovalId, new AuthorityDecideImportOperatorApprovalRequest(context.OrganizationId, ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp)),
            cancellationToken).ConfigureAwait(false);
        await RecordAsync(context, AuditActions.ImportOperatorApprovalApproved, "an import operator approval was approved", approval, cancellationToken).ConfigureAwait(false);
        return await ExecuteApprovedAsync(context, approval, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImportOperatorApprovalResponse> RejectAsync(RequestContext context, Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var approval = await authority.RejectAsync(context.ToDelegatedUser(), importOperatorApprovalId, new AuthorityDecideImportOperatorApprovalRequest(context.OrganizationId, ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp)),
            cancellationToken).ConfigureAwait(false);
        await RecordAsync(context, AuditActions.ImportOperatorApprovalRejected, "an import operator approval was rejected", approval, cancellationToken).ConfigureAwait(false);
        return await ResponseAsync(context, approval, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImportOperatorApprovalResponse> WithdrawAsync(RequestContext context, Guid importOperatorApprovalId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var approval = await authority.WithdrawAsync(context.ToDelegatedUser(), importOperatorApprovalId, new AuthorityDecideImportOperatorApprovalRequest(context.OrganizationId), cancellationToken).ConfigureAwait(false);
        await RecordAsync(context, AuditActions.ImportOperatorApprovalWithdrawn, "an import operator approval was withdrawn", approval, cancellationToken).ConfigureAwait(false);
        return await ResponseAsync(context, approval, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Executes an Approved, unexpired approval again (after a crash between its execution and its completion); idempotent.</summary>
    public async Task<ImportOperatorApprovalResponse> ExecuteAsync(RequestContext context, Guid importOperatorApprovalId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var approval = await authority.GetApprovalAsync(context.ToDelegatedUser(), importOperatorApprovalId, context.OrganizationId, cancellationToken).ConfigureAwait(false);
        return await ExecuteApprovedAsync(context, approval, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The execution of an approval the Authority reports Approved (its own record, read as the caller): the action and its target come from
    /// the Authority-held approval. The Authority's Complete re-checks the state, the expiry and that the caller is its requester or approver.
    /// </summary>
    private async Task<ImportOperatorApprovalResponse> ExecuteApprovedAsync(RequestContext context, AuthorityImportOperatorApproval approval, CancellationToken cancellationToken)
    {
        if (approval.ApprovalStatusName == AuthorityImportOperatorApprovalStates.Completed)
        {
            return await ResponseAsync(context, approval, cancellationToken).ConfigureAwait(false);
        }

        if (approval.ApprovalStatusName != AuthorityImportOperatorApprovalStates.Approved || approval.ApprovalExpiresOn <= clock.GetUtcNow())
        {
            throw new BusinessException(AuthorityImportOperatorErrorCodes.Conflict, 409, "the approval is not approved, or it expired");
        }

        // C16-AIR-09: only the requester or the approver executes, checked before anything runs (the Authority's Complete checks it again).
        // Both facts come from the Authority's own approval record read as the caller.
        if (!approval.IsCallerRequester && !approval.IsCallerDecider)
        {
            throw new BusinessException(AuthorityImportOperatorErrorCodes.NotAllowed, 403, "only the requester or the approver may execute an approved operator action");
        }

        AuthorityCompleteImportOperatorApprovalRequest completion;
        if (approval.OperatorActionName == AuthorityImportOperatorActions.ReleaseImportSourceKeys && approval.ImportJobId is { } jobId)
        {
            var release = await sweeper.ReleaseHeldKeysAsync(context, jobId, approval.ImportOperatorApprovalId, cancellationToken).ConfigureAwait(false);
            completion = new AuthorityCompleteImportOperatorApprovalRequest(context.OrganizationId, null, release.LedgerEntryCount);
        }
        else if (approval.OperatorActionName == AuthorityImportOperatorActions.RotateImportDuplicateMacKey && approval.ExpectedMacKeyVersion is { } expected)
        {
            var version = await RotateAsync(context, approval, expected, cancellationToken).ConfigureAwait(false);
            completion = new AuthorityCompleteImportOperatorApprovalRequest(context.OrganizationId, version, null);
        }
        else
        {
            throw new BusinessException(AuthorityImportOperatorErrorCodes.Invalid, 422, "unknown import operator action");
        }

        var completed = await authority.CompleteAsync(context.ToDelegatedUser(), approval.ImportOperatorApprovalId, completion, cancellationToken).ConfigureAwait(false);
        return await ResponseAsync(context, completed, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// R14: creates exactly version <paramref name="expected"/> + 1 (idempotent: a version already created by this approval's earlier attempt,
    /// at or after its decision, is reused; a different current version is a conflict). Returns the new version.
    /// </summary>
    private async Task<int> RotateAsync(RequestContext context, AuthorityImportOperatorApproval approval, int expected, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        // Under the organization's import lock: no import step derives or stores MACs while the current version changes.
        await scope.AcquireImportOrganizationLockAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var keys = await scope.GetImportDuplicateMacKeysAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var current = keys.Count == 0 ? 0 : keys.Max(k => k.DuplicateMacKeyVersion);
        var next = expected + 1;
        if (current == next && keys.Single(k => k.DuplicateMacKeyVersion == next).MacKeyCreatedOn >= (approval.ApprovalDecidedOn ?? approval.ApprovalRequestedOn))
        {
            return next; // created by an earlier attempt of this approved rotation (crash before its completion)
        }

        if (current != expected)
        {
            throw new BusinessException(ImportErrorCodes.MacKeyVersionChanged, 409, "the duplicate-ledger MAC key version changed since the rotation was requested; request a new rotation");
        }

        var macKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            var wrapped = await cipher.WrapDuplicateMacKeyAsync(context.OrganizationId, macKey, cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            if (!await scope.TryAddImportDuplicateMacKeyAsync(new ImportDuplicateMacKey
                {
                    ImportDuplicateMacKeyId = Guid.CreateVersion7(), TenantId = context.OrganizationId, DuplicateMacKeyVersion = next, WrappedMacKeyBytes = wrapped.WrappedKeyBytes,
                    MacKeyReference = wrapped.KeyReference, MacKeyCreatedOn = now,
                }, cancellationToken).ConfigureAwait(false))
            {
                throw new BusinessException(ImportErrorCodes.MacKeyVersionChanged, 409, "the duplicate-ledger MAC key version changed since the rotation was requested; request a new rotation");
            }

            AuditRecorder.Record(scope, context, clock, AuditCategories.Security, AuditActions.ImportMacKeyRotated, "the organization's duplicate-ledger MAC key was rotated (two-person approval)",
                targetEntityType: "ImportOperatorApproval", targetEntityId: approval.ImportOperatorApprovalId,
                metadata: new { importOperatorApprovalId = approval.ImportOperatorApprovalId, previousMacKeyVersion = expected, newMacKeyVersion = next, changeReason = approval.ApprovalRequestReason });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return next;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(macKey);
        }
    }

    private async Task RecordAsync(RequestContext context, string action, string description, AuthorityImportOperatorApproval approval, CancellationToken cancellationToken, bool withReason = false)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        object metadata = withReason
            ? new { importOperatorApprovalId = approval.ImportOperatorApprovalId, operatorAction = approval.OperatorActionName, importJobId = approval.ImportJobId, expectedMacKeyVersion = approval.ExpectedMacKeyVersion, changeReason = approval.ApprovalRequestReason }
            : new { importOperatorApprovalId = approval.ImportOperatorApprovalId, operatorAction = approval.OperatorActionName, importJobId = approval.ImportJobId };
        AuditRecorder.Record(scope, context, clock, AuditCategories.Security, action, description, targetEntityType: "ImportOperatorApproval", targetEntityId: approval.ImportOperatorApprovalId, metadata: metadata);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<ImportOperatorApprovalResponse> ResponseAsync(RequestContext context, AuthorityImportOperatorApproval approval, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var people = (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId, u => u.DisplayName);
        return ToResponse(approval, people);
    }

    private static ImportOperatorApprovalResponse ToResponse(AuthorityImportOperatorApproval a, IReadOnlyDictionary<Guid, string> people) =>
        new(a.ImportOperatorApprovalId, a.OperatorActionName, a.ImportJobId, a.ExpectedMacKeyVersion, a.RequestedByUserId, people.GetValueOrDefault(a.RequestedByUserId), a.ApprovalRequestReason, a.ApprovalRequestedOn,
            a.ApprovalExpiresOn, a.ApprovalStatusName, a.DecidedByUserId, a.DecidedByUserId is { } decider ? people.GetValueOrDefault(decider) : null, a.ApprovalDecidedOn, a.ApprovalCompletedOn,
            a.CompletedMacKeyVersion, a.ReleasedLedgerEntryCount, a.IsCallerRequester);
}
