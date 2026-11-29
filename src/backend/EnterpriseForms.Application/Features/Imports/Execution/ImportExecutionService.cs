using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormRecords.CreateFormRecord;
using EnterpriseForms.Application.Features.Imports.DryRun;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.SecurityOperations;

namespace EnterpriseForms.Application.Features.Imports.Execution;

/// <summary>
/// Phase C13 WP3 (WP-0 §3.4, §3.6, §3.8, §4; OD-C13-1 A, OD-C13-3 A, OD-C13-4 B, OD-C13-7 A): approval, rebind, the session-driven advance
/// step, and cancellation. Every decision is the Authority's and every item is created by the importer's own trusted commands, exactly as
/// interactively; there is no bulk SQL and no Worker decision for a user.
/// <para>
/// A step: (1) takes the job's 120 s lease; (2) <c>CheckImport</c> (live, own, bound session, permissions on every form, versions and layout
/// digests, owner team) and the re-pointing check; (3) plans again from the source parts, mapping and sealed seed and recomputes the dry-run,
/// approved item set and item candidate digests, which must equal the Authority's (a mismatch is a security failure: <c>Failed</c>, incident);
/// (4) reads the Authority evidence; (5) commits the content of registered items, imports the next document versions in order, then
/// validates, registers just in time (one batch of at most 25 items of which the parents are committed) and commits the next items. Each content
/// commit and each document Begin and Commit is preceded by <c>CheckImport</c>. Security failures end the job; per-item data errors and rejected
/// documents are the only partial outcomes. Nothing is rolled back.
/// </para>
/// </summary>
public sealed class ImportExecutionService(
    IBusinessStore store,
    IImportAuthorizationAuthority imports,
    AuthorityCommandAwaiter awaiter,
    ImportPlanningService planning,
    ImportPlanner planner,
    ImportSourceStore sources,
    ImportEvidenceReconciler reconciler,
    IImportRecordWriter records,
    IImportDocumentWriter documents,
    IImportStagingCipher cipher,
    ISecurityIncidentRecorder incidents,
    TimeProvider clock,
    ImportOptions options)
{
    private static readonly JsonSerializerOptions PayloadOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    // ------------------------------------------------------------------ approval

    /// <summary>
    /// Approve (step-up, If-Match): plans again with the current catalog (the result must reproduce the dry-run digest, otherwise the dry run is
    /// stale), then <c>ApproveImport</c> binds the dry-run digest, parts digest, form versions with their layout digests, owner, seed digest and
    /// the approved item set to this job, user and session. An identical replay returns the same authorization.
    /// </summary>
    public async Task<ImportJobResponse> ApproveAsync(RequestContext context, Guid importJobId, ApproveImportRequest request, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var session = ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        ImportJobLifecycle.RequireIfMatch(job, ifMatch);
        if (job.AuthorityImportAuthorizationId is not null)
        {
            return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        }

        if (job.ImportJobState == ImportJobStates.ReviewRequired)
        {
            throw new BusinessException(ImportErrorCodes.DuplicatesUnresolved, 409, "choose how each duplicate collision is handled before approving");
        }

        if (job.ImportJobState != ImportJobStates.Validated)
        {
            throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "only a validated dry run can be approved");
        }

        if (job.DryRunDigestHex is null || job.ValidItemCount == 0)
        {
            throw new BusinessException(ImportErrorCodes.NothingToImport, 422, "the dry run found no item that can be imported");
        }

        ImportPlanResult plan;
        try
        {
            plan = await planning.PlanAsync(job, scan: false, approvedPaths: null, cancellationToken).ConfigureAwait(false);
        }
        catch (ImportIntegrityException ex)
        {
            await IntegrityAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
            throw IntegrityFailure();
        }
        catch (Exception ex) when (ex is ImportSourceException or BusinessException)
        {
            throw new BusinessException("IMPORT_DRY_RUN_STALE", 409, "the dry run no longer matches the source, mapping or form; run it again");
        }

        if (plan.DryRunDigestHex is null || plan.DryRunDigestHex != job.DryRunDigestHex || plan.ApprovedItemSetDigestHex is null)
        {
            throw new BusinessException("IMPORT_DRY_RUN_STALE", 409, "the dry run no longer matches the source, mapping or form; run it again");
        }

        var mapping = ImportMappingConfiguration.Parse(job.MappingConfigurationJson);
        var approval = new AuthorityApproveImportRequest(context.OrganizationId, session, job.ImportJobId, plan.DryRunDigestHex, job.PartsDigestHex!, job.JobSeedDigestHex!, mapping.OwnerSubjectKind, mapping.OwnerTeamId,
            plan.BoundForms.Select(f => new AuthorityImportFormVersion(f.FormDefinitionId, f.FormVersionId, f.LayoutDigestHex)).ToList(),
            plan.ApprovedItems.Select(i => new AuthorityImportApprovedItem(i.RowNumber, i.ItemPath, i.ParentItemPath, i.FormDefinitionId, i.FormVersionId, i.FormRecordId, i.FormRelationshipDefinitionId,
                i.ItemCandidateDigest, i.Documents.Select(d => new AuthorityImportDocumentEntry(d.AttachmentOrdinal, d.DocumentVersionNumber, d.FileFieldDefinitionId, d.ManifestSha256, d.DocumentSizeBytes)).ToList())).ToList(),
            ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp));
        AuthorityImportAuthorization authorization;
        try
        {
            authorization = await imports.ApproveAsync(context.ToDelegatedUser(), approval, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityImportErrorCodes.FormVersionChanged)
        {
            await MoveAsync(context, importJobId, ImportJobStates.Stale, ex.ErrorCode, AuditActions.ImportStale, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (AuthorityClientException ex)
        {
            throw ImportErrorCodes.Map(ex);
        }

        if (authorization.ImportJobId != job.ImportJobId || authorization.DryRunDigestHex != plan.DryRunDigestHex || authorization.ApprovedItemSetDigestHex != plan.ApprovedItemSetDigestHex
            || authorization.PartsDigestHex != job.PartsDigestHex || authorization.JobSeedDigestHex != job.JobSeedDigestHex)
        {
            throw new BusinessException("AUTHORITY_RESPONSE_INVALID", 502, "the Authority's import authorization did not match the approval");
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
            if (tracked.AuthorityImportAuthorizationId is null)
            {
                var now = clock.GetUtcNow();
                tracked.AuthorityImportAuthorizationId = authorization.ImportAuthorizationId;
                tracked.ApprovedOn = authorization.ApprovedOn;
                tracked.ExpiresOn = authorization.ExpiresOn;
                ImportJobLifecycle.Move(tracked, ImportJobStates.Approved, now);
                reconciler.Record(scope, context, tracked, AuditActions.ImportApproved, "import approved with step-up; the Authority bound the approved item set",
                    new { importJobId, importAuthorizationId = authorization.ImportAuthorizationId, approvedItemCount = authorization.ApprovedItemCount, dryRunDigest = authorization.DryRunDigestHex });
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rebind (step-up): the approval follows the importer to this session after a new sign-in (items, digests unchanged; one bounded extension).</summary>
    public async Task<ImportJobResponse> RebindAsync(RequestContext context, Guid importJobId, RebindImportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var session = ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        if (job.AuthorityImportAuthorizationId is not { } authorizationId || ImportJobStates.IsTerminal(job.ImportJobState))
        {
            throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "only an approved import that has not ended can be rebound");
        }

        AuthorityImportAuthorization rebound;
        try
        {
            rebound = await imports.RebindAsync(context.ToDelegatedUser(), authorizationId, new AuthorityRebindImportRequest(context.OrganizationId, session, ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw ImportErrorCodes.Map(ex);
        }

        if (rebound.ImportJobId != job.ImportJobId || rebound.ImportAuthorizationId != authorizationId)
        {
            await IntegrityAsync(context, job, new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false), cancellationToken).ConfigureAwait(false);
            throw IntegrityFailure();
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
            tracked.ExpiresOn = rebound.ExpiresOn;
            if (tracked.LastErrorCode is AuthorityImportErrorCodes.ResumeRequired or AuthorityImportErrorCodes.SessionInvalid)
            {
                tracked.LastErrorCode = null;
            }

            ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
            reconciler.Record(scope, context, tracked, AuditActions.ImportSessionRebound, "import approval rebound to the importer's new session", new { importJobId, importAuthorizationId = authorizationId });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cancel: the Authority revokes at once (final); the job ends Cancelled with the evidence-derived committed, registered-only and not-started report.</summary>
    public async Task<ImportJobResponse> CancelAsync(RequestContext context, Guid importJobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        if (ImportJobStates.IsTerminal(job.ImportJobState))
        {
            throw new BusinessException(ImportErrorCodes.NotCancellable, 409, "the import has already ended");
        }

        if (job.AuthorityImportAuthorizationId is { } authorizationId)
        {
            try
            {
                await imports.RevokeAsync(context.ToDelegatedUser(), new AuthorityRevokeImportRequest(context.OrganizationId, authorizationId, null, "CANCELLED"), cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw ImportErrorCodes.Map(ex);
            }

            var evidence = await reconciler.EvidenceAsync(context, job, cancellationToken).ConfigureAwait(false);
            await reconciler.FinalizeAsync(context, importJobId, context.OrganizationId, context.LocalUserId, evidence, ImportJobStates.Cancelled, "CANCELLED", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await MoveAsync(context, importJobId, ImportJobStates.Cancelled, "CANCELLED", AuditActions.ImportCancelled, cancellationToken).ConfigureAwait(false);
        }

        return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ advance

    public async Task<ImportJobResponse> AdvanceAsync(RequestContext context, Guid importJobId, AdvanceImportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var session = ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        if (ImportJobStates.IsTerminal(job.ImportJobState))
        {
            return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        }

        if (!ImportJobStates.IsExecutable(job.ImportJobState) || job.AuthorityImportAuthorizationId is null)
        {
            throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "only an approved import can be advanced");
        }

        var owner = Guid.CreateVersion7().ToString("N");
        var now = clock.GetUtcNow();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await scope.TryAcquireImportJobLeaseAsync(importJobId, owner, now, now.AddSeconds(options.LeaseSeconds), cancellationToken).ConfigureAwait(false))
            {
                throw new BusinessException(ImportErrorCodes.StepInProgress, 409, "another step of this import is running; try again shortly");
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
            var lease = new ImportStepLease(store, clock, importJobId, owner, TimeSpan.FromSeconds(options.LeaseSeconds), job.ImportJobRevision);
            if (ImportJobStates.IsTerminal(job.ImportJobState))
            {
                return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
            }

            await StepAsync(context, job, session, lease, cancellationToken).ConfigureAwait(false);
        }
        catch (ImportIntegrityException ex)
        {
            await IntegrityAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
            throw IntegrityFailure();
        }
        catch (ImportSourceException ex)
        {
            await StopAsync(context, job, ImportJobStates.Failed, ex.Code, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ex.Code, 422, ex.Detail);
        }
        catch (IOException)
        {
            throw await PauseAsync(context, job, ImportErrorCodes.StorageUnavailable, cancellationToken).ConfigureAwait(false);
        }
        catch (EncryptionUnavailableException)
        {
            throw await PauseAsync(context, job, ImportErrorCodes.EncryptionUnavailable, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw await PauseAsync(context, job, ImportErrorCodes.AuthorityUnavailable, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
            await scope.ReleaseImportJobLeaseAsync(importJobId, owner, CancellationToken.None).ConfigureAwait(false);
            await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
    }

    private async Task StepAsync(RequestContext context, ImportJob job, string session, ImportStepLease lease, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var authorizationId = job.AuthorityImportAuthorizationId!.Value;
        var check = await CheckAsync(context, job, session, [], cancellationToken).ConfigureAwait(false);
        var evidence = await reconciler.EvidenceAsync(context, job, cancellationToken).ConfigureAwait(false);
        var approvedPaths = evidence.Select(e => e.ItemPath).ToHashSet(StringComparer.Ordinal);
        var plan = await planning.PlanAsync(job, scan: false, approvedPaths, cancellationToken).ConfigureAwait(false);

        // §3.5 "Use at execution" (review 2 B1): the recomputed dry-run and item set digests must equal the Authority-bound ones and the
        // business copies; a BusinessDb rewrite of the mapping, a preset, an exclusion, the owner, a parent or the form lands here.
        if (plan.DryRunDigestHex is null || plan.DryRunDigestHex != check.DryRunDigestHex || plan.DryRunDigestHex != job.DryRunDigestHex
            || plan.ApprovedItemSetDigestHex != check.ApprovedItemSetDigestHex || job.PartsDigestHex != check.PartsDigestHex || job.JobSeedDigestHex != check.JobSeedDigestHex)
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }

        foreach (var bound in check.FormVersions)
        {
            if (!plan.Plan.Catalog.Forms.TryGetValue(bound.FormDefinitionId, out var current) || current.FormVersionId != bound.FormVersionId || current.LayoutDigestHex != bound.LayoutDigestHex)
            {
                await StopAsync(context, job, ImportJobStates.Stale, AuthorityImportErrorCodes.FormVersionChanged, cancellationToken).ConfigureAwait(false);
                throw new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again since the import was approved; a new dry run and approval are needed");
            }
        }

        if (job.ImportJobState is ImportJobStates.Approved or ImportJobStates.Paused)
        {
            var resumed = job.ImportJobState == ImportJobStates.Paused;
            job = await MutateAsync(context, job.ImportJobId, lease, j =>
            {
                j.LastErrorCode = null;
                j.StateReasonCode = null;
                j.ConsecutiveFailureCount = 0;
                ImportJobLifecycle.Move(j, ImportJobStates.Processing, clock.GetUtcNow());
            }, resumed ? (AuditActions.ImportResumed, (object)new { importJobId = job.ImportJobId, idempotencyKeyDigest = job.IdempotencyKeyDigest }) : null, cancellationToken).ConfigureAwait(false);
        }

        var items = plan.Plan.Items.Where(i => approvedPaths.Contains(i.ItemPath)).ToDictionary(i => i.ItemPath, StringComparer.Ordinal);
        var byPath = evidence.ToDictionary(e => e.ItemPath, StringComparer.Ordinal);
        var rows = await RowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
        var dataErrors = rows.Where(r => r.RowOutcomeCode == ImportRowOutcomes.DataError).Select(r => r.ItemPath).ToHashSet(StringComparer.Ordinal);
        var budget = options.StepItemLimit;
        var seed = await sources.OpenSeedAsync(job, cancellationToken).ConfigureAwait(false);
        try
        {
            bool Elapsed() => Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(options.StepTimeLimitSeconds);

            // (a) Registered items without a content head (a crash between registration and content commit): commit them first, in order.
            foreach (var pending in evidence.Where(e => e.Registered && e.CommittedContentRevision == 0 && !dataErrors.Contains(e.ItemPath)).OrderBy(e => e.ItemOrdinal).ToList())
            {
                if (budget <= 0 || Elapsed())
                {
                    return;
                }

                await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
                if (await CommitItemAsync(context, job, session, items[pending.ItemPath], pending, lease, cancellationToken).ConfigureAwait(false))
                {
                    byPath[pending.ItemPath] = pending with { FirstContentCommittedUnderImport = true, CommittedContentRevision = 1 };
                }
                else
                {
                    dataErrors.Add(pending.ItemPath);
                }

                budget--;
            }

            // (b) Documents of committed items, version by version (a version waiting for the Worker ends the step).
            var documentBytes = 0L;
            foreach (var item in items.Values.Where(i => i.Documents.Count > 0 && byPath.GetValueOrDefault(i.ItemPath)?.FirstContentCommittedUnderImport == true).OrderBy(i => i.Ordinal))
            {
                if (Elapsed() || documentBytes >= options.StepByteLimit)
                {
                    return;
                }

                var outcome = await DocumentsAsync(context, job, session, item, seed, lease, cancellationToken).ConfigureAwait(false);
                documentBytes += outcome.Bytes;
                if (outcome.Waiting)
                {
                    return;
                }
            }

            // (c) The next items whose parent is committed: validate, register just in time (one batch), commit.
            var eligible = items.Values
                .Where(i => byPath.GetValueOrDefault(i.ItemPath) is { Registered: false } && !dataErrors.Contains(i.ItemPath)
                    && (i.Parent is null || byPath.GetValueOrDefault(i.Parent.ItemPath)?.FirstContentCommittedUnderImport == true))
                .OrderBy(i => i.Ordinal).ToList();

            // Children of a parent that will not be imported (data error, changed outside the import) are data errors too.
            foreach (var blocked in items.Values.Where(i => byPath.GetValueOrDefault(i.ItemPath) is { Registered: false } && !dataErrors.Contains(i.ItemPath) && i.Parent is { } parent
                && (dataErrors.Contains(parent.ItemPath) || byPath.GetValueOrDefault(parent.ItemPath) is { CommittedContentRevision: > 0, FirstContentCommittedUnderImport: false })).ToList())
            {
                await DataErrorAsync(job, blocked, [new ImportIssue(ImportIssueCodes.ParentNotImported)], cancellationToken).ConfigureAwait(false);
                dataErrors.Add(blocked.ItemPath);
            }

            var batch = new List<ImportPlannedItem>();
            foreach (var item in eligible.Where(i => !dataErrors.Contains(i.ItemPath)))
            {
                if (batch.Count >= Math.Min(budget, 25))
                {
                    break;
                }

                // Review 2 M2: execution-time validation runs before the item enters a batch; a failure (for example an option deactivated
                // after the dry run) is a per-item data error, never registered.
                await planner.ValidateAsync(item, plan.Plan.Catalog.Forms[item.FormDefinitionId], job, cancellationToken).ConfigureAwait(false);
                if (!item.IsValid)
                {
                    await DataErrorAsync(job, item, item.Issues, cancellationToken).ConfigureAwait(false);
                    dataErrors.Add(item.ItemPath);
                    continue;
                }

                batch.Add(item);
            }

            if (batch.Count > 0)
            {
                await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
                var registration = await RegisterAsync(context, job, authorizationId, session, batch, lease, cancellationToken).ConfigureAwait(false);
                foreach (var item in batch)
                {
                    if (Elapsed() && item != batch[0])
                    {
                        return; // registered items are committed first by the next step
                    }

                    await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
                    var registered = new AuthorityImportItemEvidence(0, item.RowNumber, item.ItemPath, item.FormRecordId, true, registration.CommandId, 0, null, false, null, false, []);
                    if (!await CommitItemAsync(context, job, session, item, registered, lease, cancellationToken, registration).ConfigureAwait(false))
                    {
                        dataErrors.Add(item.ItemPath);
                    }
                }

                return;
            }

            // Nothing left to register or commit, and every document settled: the job ends, from Authority evidence.
            if (eligible.Count == 0)
            {
                var final = await reconciler.EvidenceAsync(context, job, cancellationToken).ConfigureAwait(false);
                if (final.Any(e => !dataErrors.Contains(e.ItemPath) && !e.FirstContentCommittedUnderImport && e.CommittedContentRevision == 0))
                {
                    return; // a registration without a head, or an item still waiting for its parent: the next step continues
                }

                await reconciler.FinalizeAsync(context, job.ImportJobId, job.TenantId, job.RequestedByUserId, final, ImportJobStates.Completed, null, cancellationToken).ConfigureAwait(false);
                await RevokeQuietlyAsync(context, job, "COMPLETED", cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    /// <summary>CheckImport for the step or for one item; refusals stop or pause the job (never a row error); the returned job id must be this job's.</summary>
    private async Task<AuthorityImportAuthorization> CheckAsync(RequestContext context, ImportJob job, string session, IReadOnlyList<string> itemPaths, CancellationToken cancellationToken)
    {
        AuthorityImportAuthorization check;
        try
        {
            check = await imports.CheckAsync(context.ToDelegatedUser(), job.AuthorityImportAuthorizationId!.Value, new AuthorityCheckImportRequest(context.OrganizationId, session, itemPaths.Count == 0 ? null : itemPaths), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
        }

        // WP1 note 6: a re-pointed authorization (BusinessDb rewrite of the authorization id) is detected here.
        if (check.ImportJobId != job.ImportJobId || check.ImportAuthorizationId != job.AuthorityImportAuthorizationId)
        {
            throw new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false);
        }

        return check;
    }

    private async Task<Exception> CheckRefusedAsync(RequestContext context, ImportJob job, AuthorityClientException ex, CancellationToken cancellationToken)
    {
        switch (ex.ErrorCode)
        {
            case AuthorityImportErrorCodes.ResumeRequired:
            case AuthorityImportErrorCodes.SessionInvalid:
                return await PauseAsync(context, job, ex.ErrorCode, cancellationToken, status: 409, detail: "the approval belongs to another session; rebind it with step-up to resume").ConfigureAwait(false);
            case AuthorityImportErrorCodes.FormVersionChanged:
                await StopAsync(context, job, ImportJobStates.Stale, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
                return new BusinessException(ex.ErrorCode, 409, "the form was published again since the import was approved; a new dry run and approval are needed");
            case AuthorityImportErrorCodes.AuthorizationRevoked:
            case AuthorityImportErrorCodes.Expired:
            case AuthorityImportErrorCodes.PermissionRequired:
            case AuthorityImportErrorCodes.OwnerNotAvailable:
            case AuthorityImportErrorCodes.AuthorizationNotAvailable:
                await StopAsync(context, job, ImportJobStates.Failed, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
                return new BusinessException(ex.ErrorCode, ex.HttpStatusCode is >= 400 and < 500 ? ex.HttpStatusCode : 409, "the import can no longer continue");
            default:
                return ex.Retryable || ex.HttpStatusCode >= 500
                    ? await PauseAsync(context, job, ex.ErrorCode is "AUTHORITY_NOT_READY" ? ex.ErrorCode : ImportErrorCodes.AuthorityUnavailable, cancellationToken).ConfigureAwait(false)
                    : await StopAndReturnAsync(context, job, ex).ConfigureAwait(false);
        }
    }

    private async Task<Exception> StopAndReturnAsync(RequestContext context, ImportJob job, AuthorityClientException ex)
    {
        await StopAsync(context, job, ImportJobStates.Failed, ex.ErrorCode, CancellationToken.None).ConfigureAwait(false);
        return ex;
    }

    /// <summary>
    /// One RegisterImportedRecords batch (OD-C13-4 B). The attempt number is persisted before the submission (review 2 M1): a refused
    /// attempt (stale revision, Authority not ready) is retried with the next number, and idempotency across attempts and crashes comes from
    /// the Authority rule that an item already registered under the same authorization succeeds again.
    /// </summary>
    private async Task<(Guid CommandId, long AuthorizationRevision)> RegisterAsync(RequestContext context, ImportJob job, Guid authorizationId, string session, IReadOnlyList<ImportPlannedItem> batch, ImportStepLease lease, CancellationToken cancellationToken)
    {
        var registrations = batch.Select(i => new AuthorityImportedRecordRegistration(i.ItemPath, i.FormRecordId, i.FormDefinitionId, i.FormVersionId, i.CandidateDigestHex!, i.Parent?.FormRecordId,
            i.Relationship?.FormRelationshipDefinitionId, i.Parent is null && job.OwnerSubjectKind == ImportOwnerSubjectKinds.Team ? job.OwnerTeamId : null)).ToList();
        var tuples = registrations.Select(r => r.ItemPath + ":" + r.FormRecordId.ToString("D") + ":" + r.ItemCandidateDigestHex).ToList();
        for (var tries = 0; tries < 3; tries++)
        {
            var updated = await MutateAsync(context, job.ImportJobId, lease, j => { j.RegistrationAttemptNumber++; ImportJobLifecycle.Touch(j, clock.GetUtcNow()); }, null, cancellationToken).ConfigureAwait(false);
            var attempt = updated.RegistrationAttemptNumber;
            var key = ImportDigests.BatchIdempotencyKey(authorizationId, tuples, attempt);
            if (attempt > 1)
            {
                await AuditAsync(context, updated, AuditActions.ImportRetried, "import registration batch retried", new { importJobId = job.ImportJobId, attemptNumber = attempt, idempotencyKeyDigest = ImportDigests.Sha256Hex(key) }, cancellationToken).ConfigureAwait(false);
            }

            var payload = JsonSerializer.SerializeToElement(new AuthorityRegisterImportedRecordsPayload(authorizationId, attempt, session, registrations), PayloadOptions);
            try
            {
                var revision = await awaiter.Authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.ManageOrganization), cancellationToken).ConfigureAwait(false);
                var command = await awaiter.SubmitAndAwaitAsync(context.ToDelegatedUser(), new SecurityCommandRequest(context.OrganizationId, SecurityCommandKind.RegisterImportedRecords,
                    new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), revision.AuthorizationRevision, payload, "import records"), key, cancellationToken).ConfigureAwait(false);
                if (command.CommandStatus == SecurityCommandStatus.Effective)
                {
                    return (command.CommandId, command.AuthorizationRevision);
                }

                if (command.CommandStatus == SecurityCommandStatus.Rejected && command.RejectionReasonCode is "STALE_AUTHORIZATION_REVISION" or "AUTHORITY_NOT_READY")
                {
                    continue;
                }

                if (command.CommandStatus == SecurityCommandStatus.Rejected)
                {
                    throw new AuthorityClientException(command.RejectionReasonCode ?? AuthorityImportErrorCodes.BatchInvalid, 409, false, "the registration batch was refused");
                }

                throw new AuthorityClientException("AUTHORITY_NOT_READY", 503, true, "the registration batch is not yet effective");
            }
            catch (AuthorityClientException ex) when (ex.ErrorCode is "STALE_AUTHORIZATION_REVISION" or "AUTHORITY_NOT_READY" && tries < 2)
            {
            }
            catch (AuthorityClientException ex)
            {
                throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
            }
        }

        throw await PauseAsync(context, job, "AUTHORITY_NOT_READY", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The atomic unit (OD-C13-3 A): one record content revision through the existing create or create-child path. CheckImport precedes it and
    /// the presented candidate digest must be the approved one. A validation failure of the create path is a per-item data error (the record
    /// stays an empty registration, RegisteredNotCommitted); every Authority refusal is a job stop.
    /// </summary>
    private async Task<bool> CommitItemAsync(RequestContext context, ImportJob job, string session, ImportPlannedItem item, AuthorityImportItemEvidence evidence, ImportStepLease lease, CancellationToken cancellationToken,
        (Guid CommandId, long AuthorizationRevision)? registration = null)
    {
        var check = await CheckAsync(context, job, session, [item.ItemPath], cancellationToken).ConfigureAwait(false);
        var approved = check.Items.SingleOrDefault(i => i.ItemPath == item.ItemPath);
        if (approved is null || approved.ItemCandidateDigestHex != item.CandidateDigestHex || approved.FormRecordId != item.FormRecordId || approved.FormVersionId != item.FormVersionId
            || approved.ParentFormRecordId != item.Parent?.FormRecordId || evidence.FormRecordId != item.FormRecordId)
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }

        var commandId = registration?.CommandId ?? evidence.RegisteredBySecurityCommandId ?? Guid.Empty;
        try
        {
            await records.CreateAsync(context, new ImportedRecordCreation(job.ImportJobId, item.FormDefinitionId, item.FormVersionId, item.Values, item.GroupRequests(),
                item.Parent is null && job.OwnerSubjectKind == ImportOwnerSubjectKinds.Team ? job.OwnerTeamId : null, item.Parent?.FormRecordId, item.Relationship?.FormRelationshipDefinitionId,
                commandId, registration?.AuthorizationRevision ?? check.AuthorizationRevision, item.IdempotencyKey), cancellationToken).ConfigureAwait(false);
        }
        catch (BusinessException ex) when (ex.ErrorCode == AuthorityImportErrorCodes.FormVersionChanged)
        {
            await StopAsync(context, job, ImportJobStates.Stale, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (BusinessException ex) when (ex.HttpStatusCode == 422)
        {
            await DataErrorAsync(job, item, [new ImportIssue(ex.ErrorCode)], cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (AuthorityClientException ex)
        {
            throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
        }

        await LedgerAsync(job, item, cancellationToken).ConfigureAwait(false);
        await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// §3.8: the item's documents, attachment by attachment, versions strictly in order, through the existing upload sessions under the
    /// importer's context with seed-derived deterministic Begin and Commit keys (a replayed Begin returns the same session; a replayed Commit
    /// is idempotent). The bytes are verified against the signed manifest SHA-256 and size while they stream. A rejected version stops its
    /// chain (DocumentChainStopped) and is reported, never visible.
    /// </summary>
    private async Task<(bool Waiting, long Bytes)> DocumentsAsync(RequestContext context, ImportJob job, string session, ImportPlannedItem item, byte[] seed, ImportStepLease lease, CancellationToken cancellationToken)
    {
        long bytes = 0;
        var rows = await RowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
        var row = rows.Single(r => r.ItemPath == item.ItemPath);
        var issues = ImportRowIssues.Parse(row.RowIssueCodesJson);
        var rejected = (issues.RejectedAttachmentOrdinals ?? []).ToHashSet();
        var committedVersions = 0;
        foreach (var attachment in item.Documents.GroupBy(d => d.AttachmentOrdinal).OrderBy(g => g.Key))
        {
            if (rejected.Contains(attachment.Key))
            {
                continue;
            }

            Guid? attachmentId = null;
            foreach (var version in attachment.OrderBy(d => d.VersionNumber))
            {
                var key = ImportDigests.DocumentKey(seed, job.ImportJobId, item.ItemPath, version.AttachmentOrdinal, version.VersionNumber);
                await CheckAsync(context, job, session, [item.ItemPath], cancellationToken).ConfigureAwait(false);
                var upload = await documents.BeginAsync(context, new BeginUploadRequest(item.FormRecordId, version.FileFieldDefinitionId, version.FileName, version.DeclaredContentType, version.ByteLength,
                    version.VersionNumber == 1 ? null : attachmentId, item.FormVersionId), key, cancellationToken).ConfigureAwait(false);
                if (upload.SessionState == UploadSessionStates.Committed)
                {
                    attachmentId = upload.FileAttachmentId;
                    committedVersions++;
                    continue;
                }

                if (upload.SessionState == UploadSessionStates.Open)
                {
                    bytes += await StreamAsync(context, job, upload, version, lease, cancellationToken).ConfigureAwait(false);
                    upload = await documents.CompleteAsync(context, upload.UploadSessionId, cancellationToken).ConfigureAwait(false);
                }

                if (upload.SessionState is UploadSessionStates.Completed or UploadSessionStates.Processing)
                {
                    return (true, bytes); // the Worker scans and encrypts; the next step continues
                }

                if (upload.SessionState == UploadSessionStates.Processed)
                {
                    await CheckAsync(context, job, session, [item.ItemPath], cancellationToken).ConfigureAwait(false);
                    upload = await documents.CommitAsync(context, upload.UploadSessionId, key, cancellationToken).ConfigureAwait(false);
                    attachmentId = upload.FileAttachmentId;
                    committedVersions++;
                    continue;
                }

                // Rejected (malware, type), failed or expired: never visible; the later versions of this document are not imported.
                rejected.Add(attachment.Key);
                await RejectedDocumentAsync(context, job, item, rejected, cancellationToken).ConfigureAwait(false);
                break;
            }
        }

        await UpdateRowAsync(job.ImportJobId, item.ItemPath, r => r.CommittedDocumentVersionCount = committedVersions, cancellationToken).ConfigureAwait(false);
        return (false, bytes);
    }

    private async Task<long> StreamAsync(RequestContext context, ImportJob job, UploadSessionResponse upload, ImportPlannedDocument version, ImportStepLease lease, CancellationToken cancellationToken)
    {
        List<ImportJobPart> parts;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = (await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).ToList();
        }

        var bytes = sources.Open(job, parts);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var received = upload.ReceivedChunkIndexes.ToHashSet();
        var chunks = new List<(int Index, byte[] Data)>();
        for (long offset = 0, index = 0; offset < version.ByteLength; offset += upload.ChunkSizeBytes, index++)
        {
            await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
            var length = Math.Min(upload.ChunkSizeBytes, version.ByteLength - offset);
            await using var chunk = await bytes.OpenAsync(version.DataOffset + offset, length, cancellationToken).ConfigureAwait(false);
            var data = new byte[length];
            await chunk.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
            hash.AppendData(data);
            chunks.Add(((int)index, data));
        }

        // The entry's bytes must be the signed manifest's (SHA-256 and size) before any chunk reaches the document pipeline.
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != version.Sha256Hex)
        {
            throw new ImportIntegrityException(ImportErrorCodes.DocumentTampered, quarantine: false);
        }

        foreach (var (index, data) in chunks.Where(c => !received.Contains(c.Index)))
        {
            using var content = new MemoryStream(data, writable: false);
            await documents.AcceptChunkAsync(context, upload.UploadSessionId, index, content, data.Length, cancellationToken).ConfigureAwait(false);
        }

        return version.ByteLength;
    }

    private async Task RejectedDocumentAsync(RequestContext context, ImportJob job, ImportPlannedItem item, HashSet<int> rejected, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var row = (await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Single(r => r.ItemPath == item.ItemPath);
        var issues = ImportRowIssues.Parse(row.RowIssueCodesJson);
        if ((issues.RejectedAttachmentOrdinals ?? []).Count == rejected.Count)
        {
            return;
        }

        row.RowIssueCodesJson = (issues with
        {
            Codes = issues.Codes.Union(["DocumentRejected", "DocumentChainStopped"], StringComparer.Ordinal).ToList(),
            RejectedAttachmentOrdinals = rejected.Order().ToList(),
        }).Serialize();
        row.RowModifiedOn = clock.GetUtcNow();
        reconciler.Record(scope, context, job, AuditActions.ImportDocumentRejected, "an imported document version was rejected and is never visible",
            new { importJobId = job.ImportJobId, formRecordId = item.FormRecordId, reasonCode = "DOCUMENT_REJECTED" }, "Denied");
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>§3.9: the ledger is written only on commit (record key MAC under the current organization key version; the source digest once).</summary>
    private async Task LedgerAsync(ImportJob job, ImportPlannedItem item, CancellationToken cancellationToken)
    {
        await UpdateRowAsync(job.ImportJobId, item.ItemPath, r => r.RowOutcomeCode = ImportRowOutcomes.Committed, cancellationToken).ConfigureAwait(false);
        if (!job.DuplicateDetectionEnabled)
        {
            return;
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var keys = await scope.GetImportDuplicateMacKeysAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
        ImportDuplicateMacKey current;
        if (keys.Count == 0)
        {
            var macKey = RandomNumberGenerator.GetBytes(32);
            try
            {
                var wrapped = await cipher.WrapDuplicateMacKeyAsync(job.TenantId, macKey, cancellationToken).ConfigureAwait(false);
                current = new ImportDuplicateMacKey { ImportDuplicateMacKeyId = Guid.CreateVersion7(), TenantId = job.TenantId, DuplicateMacKeyVersion = 1, WrappedMacKeyBytes = wrapped.WrappedKeyBytes, MacKeyReference = wrapped.KeyReference, MacKeyCreatedOn = clock.GetUtcNow() };
                if (!await scope.TryAddImportDuplicateMacKeyAsync(current, cancellationToken).ConfigureAwait(false))
                {
                    current = (await scope.GetImportDuplicateMacKeysAsync(job.TenantId, cancellationToken).ConfigureAwait(false)).OrderByDescending(k => k.DuplicateMacKeyVersion).First();
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(macKey);
            }
        }
        else
        {
            current = keys.OrderByDescending(k => k.DuplicateMacKeyVersion).First();
        }

        var key = await cipher.UnwrapDuplicateMacKeyAsync(job.TenantId, current.MacKeyReference, current.WrappedMacKeyBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            if (item.SourceRecordKey is { Length: > 0 } sourceKey)
            {
                await scope.AddImportDuplicateKeyIfAbsentAsync(new ImportDuplicateKey
                {
                    ImportDuplicateKeyId = Guid.CreateVersion7(), TenantId = job.TenantId, TargetFormDefinitionId = item.FormDefinitionId, DuplicateKeyKindName = ImportDuplicateKeyKinds.RecordKey,
                    DuplicateMacKeyVersion = current.DuplicateMacKeyVersion, SourceKeyMacHex = ImportDigests.RecordKeyMac(key, item.FormDefinitionId, sourceKey), ImportJobId = job.ImportJobId,
                    FormRecordId = item.FormRecordId, DuplicateKeyCreatedOn = clock.GetUtcNow(),
                }, cancellationToken).ConfigureAwait(false);
            }

            List<ImportJobPart> parts = await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
            await scope.AddImportDuplicateKeyIfAbsentAsync(new ImportDuplicateKey
            {
                ImportDuplicateKeyId = Guid.CreateVersion7(), TenantId = job.TenantId, TargetFormDefinitionId = job.TargetFormDefinitionId, DuplicateKeyKindName = ImportDuplicateKeyKinds.SourceDigest,
                DuplicateMacKeyVersion = current.DuplicateMacKeyVersion, SourceKeyMacHex = await planning.SourceDigestAsync(job, parts, key, cancellationToken).ConfigureAwait(false), ImportJobId = job.ImportJobId,
                DuplicateKeyCreatedOn = clock.GetUtcNow(),
            }, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private async Task DataErrorAsync(ImportJob job, ImportPlannedItem item, IEnumerable<ImportIssue> issues, CancellationToken cancellationToken) =>
        await UpdateRowAsync(job.ImportJobId, item.ItemPath, r =>
        {
            if (r.RowOutcomeCode != ImportRowOutcomes.Committed)
            {
                r.RowOutcomeCode = ImportRowOutcomes.DataError;
                r.RowIssueCodesJson = ImportRowIssues.From(issues).Serialize();
            }
        }, cancellationToken).ConfigureAwait(false);

    private async Task UpdateRowAsync(Guid importJobId, string itemPath, Action<ImportJobRow> change, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var row = (await scope.GetImportJobRowsAsync(importJobId, cancellationToken).ConfigureAwait(false)).SingleOrDefault(r => r.ItemPath == itemPath);
        if (row is null)
        {
            return;
        }

        change(row);
        row.RowModifiedOn = clock.GetUtcNow();
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<ImportJobRow>> RowsAsync(Guid importJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return await scope.GetImportJobRowsAsync(importJobId, cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ state helpers

    private async Task<ImportJob> MutateAsync(RequestContext context, Guid importJobId, ImportStepLease lease, Action<ImportJob> change, (string Action, object Metadata)? audit, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false);
        lease.Require(job);
        change(job!);
        if (audit is { } a)
        {
            reconciler.Record(scope, context, job!, a.Action, "import processing resumed", a.Metadata);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        lease.Committed(job!);
        return job!;
    }

    private async Task AuditAsync(RequestContext context, ImportJob job, string action, string description, object metadata, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        reconciler.Record(scope, context, job, action, description, metadata);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A retryable pause (outage, session to rebind): Processing/Approved → Paused; after 5 in a row the job fails.</summary>
    private async Task<Exception> PauseAsync(RequestContext context, ImportJob job, string code, CancellationToken cancellationToken, int status = 503, string? detail = null)
    {
        var failed = false;
        await using (var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false))
        {
            var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, job.ImportJobId, CancellationToken.None).ConfigureAwait(false);
            if (tracked is not null && !ImportJobStates.IsTerminal(tracked.ImportJobState))
            {
                tracked.LastErrorCode = code;
                tracked.ConsecutiveFailureCount++;
                failed = tracked.ConsecutiveFailureCount >= options.MaximumConsecutiveFailures && code is not (AuthorityImportErrorCodes.ResumeRequired or AuthorityImportErrorCodes.SessionInvalid);
                if (!failed && tracked.ImportJobState != ImportJobStates.Paused && ImportJobStates.CanTransition(tracked.ImportJobState, ImportJobStates.Paused))
                {
                    ImportJobLifecycle.Move(tracked, ImportJobStates.Paused, clock.GetUtcNow(), code);
                    reconciler.Record(scope, context, tracked, AuditActions.ImportPaused, "import processing paused (retryable)", new { importJobId = job.ImportJobId, reasonCode = code });
                }
                else
                {
                    ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
                }

                await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (failed)
        {
            await StopAsync(context, job, ImportJobStates.Failed, code, CancellationToken.None).ConfigureAwait(false);
            return new BusinessException(code, 409, "the import failed after repeated outages");
        }

        _ = cancellationToken;
        return new BusinessException(code, status, detail ?? "the import paused; it resumes from the last committed item when the service is available");
    }

    /// <summary>A final stop (Failed, Stale, Quarantined): the Authority revokes, and the evidence-derived report is written.</summary>
    private async Task StopAsync(RequestContext context, ImportJob job, string to, string code, CancellationToken cancellationToken)
    {
        await RevokeQuietlyAsync(context, job, code, CancellationToken.None).ConfigureAwait(false);
        List<AuthorityImportItemEvidence> evidence;
        try
        {
            evidence = job.AuthorityImportAuthorizationId is null ? [] : await reconciler.EvidenceAsync(context, job, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or ImportIntegrityException)
        {
            evidence = [];
        }

        await reconciler.FinalizeAsync(context, job.ImportJobId, job.TenantId, job.RequestedByUserId, evidence, to, code, CancellationToken.None).ConfigureAwait(false);
        _ = cancellationToken;
    }

    private async Task RevokeQuietlyAsync(RequestContext context, ImportJob job, string reasonCode, CancellationToken cancellationToken)
    {
        if (job.AuthorityImportAuthorizationId is not { } authorizationId)
        {
            return;
        }

        try
        {
            await imports.RevokeAsync(context.ToDelegatedUser(), new AuthorityRevokeImportRequest(context.OrganizationId, authorizationId, null, RevocationReason(reasonCode)), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
        {
            // Best effort: the sweeper revokes it as the workload, and the Authority expiry bounds it regardless.
        }
    }

    private async Task IntegrityAsync(RequestContext context, ImportJob job, ImportIntegrityException ex, CancellationToken cancellationToken)
    {
        await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, null, "ImportExecution", ex.ReasonCode), CancellationToken.None).ConfigureAwait(false);
        await StopAsync(context, job, ex.Quarantine ? ImportJobStates.Quarantined : ImportJobStates.Failed, ex.ReasonCode, cancellationToken).ConfigureAwait(false);
    }

    private async Task MoveAsync(RequestContext context, Guid importJobId, string to, string code, string auditAction, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false);
        if (job is null || ImportJobStates.IsTerminal(job.ImportJobState) || !ImportJobStates.CanTransition(job.ImportJobState, to))
        {
            return;
        }

        job.LastErrorCode = code;
        ImportJobLifecycle.Move(job, to, clock.GetUtcNow(), code);
        reconciler.Record(scope, context, job, auditAction, "import ended", new { importJobId, reasonCode = code, committedItemCount = 0 });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The Authority accepts upper-case reason codes; anything else is reported as STOPPED.</summary>
    private static string RevocationReason(string code) => code.Length is > 0 and <= 64 && code.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_') ? code : "STOPPED";

    private static BusinessException IntegrityFailure() => new("INTEGRITY_VERIFICATION_FAILED", 423, "the import failed a security or integrity verification and stopped; nothing further is created");

    private async Task<ImportJob> LoadAsync(RequestContext context, Guid importJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
    }

    private async Task<ImportJobResponse> ResponseAsync(RequestContext context, Guid importJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
        return await ImportJobHandlers.ToResponseAsync(scope, job, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The lease of one advance step and the job revision it works from (the C12 ExportStepLease pattern).</summary>
public sealed class ImportStepLease(IBusinessStore store, TimeProvider clock, Guid importJobId, string owner, TimeSpan duration, long revision)
{
    private long renewedAt = clock.GetTimestamp();

    public long ExpectedRevision { get; private set; } = revision;

    public async Task HeartbeatAsync(CancellationToken cancellationToken)
    {
        if (clock.GetElapsedTime(renewedAt) < duration / 3)
        {
            return;
        }

        var now = clock.GetUtcNow();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        if (!await scope.RenewImportJobLeaseAsync(importJobId, owner, now, now + duration, cancellationToken).ConfigureAwait(false))
        {
            throw Lost();
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        renewedAt = clock.GetTimestamp();
    }

    public void Require(ImportJob? current)
    {
        if (current is null || current.JobLeaseOwnerText != owner || current.JobLeaseExpiresOn is not { } until || until <= clock.GetUtcNow() || current.ImportJobRevision != ExpectedRevision)
        {
            throw Lost();
        }
    }

    public void Committed(ImportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        ExpectedRevision = job.ImportJobRevision;
    }

    private static BusinessException Lost() => new(ImportErrorCodes.StepConflict, 409, "this step of the import lost its lease or the import changed meanwhile");
}
