using System.Diagnostics;
using System.Runtime.ExceptionServices;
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
/// digests, owner team) and the re-pointing check; (3) reads the Authority evidence and plans again from the source parts, mapping and sealed
/// seed under the Authority's binding: the import's own inputs must reproduce the Authority's dry-run digest (a mismatch is a security failure:
/// <c>Failed</c>, incident), and a business catalog that no longer reproduces the approved item set makes the job <c>Stale</c>; (4) commits
/// the content of registered items, imports the next document versions in order from the Authority's evidence head, then validates, paces,
/// registers just in time (one batch of at most 25 items of which the parents are committed) and commits the next items. Each content commit
/// and each document Begin and Commit is preceded by <c>CheckImport</c>. Security failures end the job; per-item data errors, per-item
/// refusals of the existing create and upload paths and rejected documents are the only partial outcomes. Nothing is rolled back.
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
    ImportOptions options,
    FormRecords.Values.IOptionAvailabilitySource? availabilitySource = null)
{
    /// <summary>Upload attempts of one document version (a new attempt only after the previous attempt's session expired; AI review M7).</summary>
    public const int MaximumDocumentAttempts = 5;

    /// <summary>The largest registration batch (OD-C13-4 B), which is also the pacing burst.</summary>
    public const int MaximumBatchItems = 25;

    private static readonly JsonSerializerOptions PayloadOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    // ------------------------------------------------------------------ approval

    /// <summary>
    /// Approve (step-up, If-Match): plans again with the current catalog (the result must reproduce the dry-run digest, otherwise the dry run is
    /// stale), then <c>ApproveImport</c> binds the dry-run digest, parts digest, form versions with their layout digests, owner, seed digest and
    /// the approved item set to this job, user and session. An identical replay returns the same authorization. The final write rechecks the
    /// job (AI review m2): a dry run, mapping or duplicate choice that changed meanwhile never receives the approval.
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

        // Stage B fix (Phase C14b, WP-0 §3.6): the approval re-plans with the SAME effective option availability as the dry run, so the
        // reproduced dry-run digest matches it (designer-only validation would turn a disabled-option row valid and make every such approval
        // stale). An unverified or pending catalogue is the caller's retryable refusal, not a stale dry run; a policy change since the dry run
        // does change the digest and is reported as a stale dry run (run it again).
        var availability = availabilitySource is null ? null : await availabilitySource.GetAsync(context, cancellationToken).ConfigureAwait(false);
        ImportPlanResult plan;
        try
        {
            plan = await planning.PlanAsync(job, scan: false, execution: null, cancellationToken, availability).ConfigureAwait(false);
        }
        catch (ImportIntegrityException ex)
        {
            await IntegrityAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
            throw IntegrityFailure();
        }
        catch (BusinessException ex) when (FormRecords.Values.CatalogPolicyCodes.IsRetryable(ex.ErrorCode) || ex.ErrorCode == FormRecords.Values.CatalogPolicyCodes.IntegrityUnverified)
        {
            // An unverified or pending catalogue head: retryable, never a stale dry run.
            throw;
        }
        catch (Exception ex) when (ex is ImportSourceException or BusinessException)
        {
            throw DryRunStale();
        }

        if (plan.DryRunDigestHex is null || plan.DryRunDigestHex != job.DryRunDigestHex || plan.ApprovedItemSetDigestHex is null)
        {
            throw DryRunStale();
        }

        var mapping = ImportMappingConfiguration.Parse(job.MappingConfigurationJson);

        // BL-DOCSEC-01 DS-2a review M1 (owner decision): a partial package (the verified signed manifest withheld document versions) is approved
        // only with the importer's explicit acknowledgement of exactly its manifest digest; the Authority checks it against its own publication
        // (withheld count and manifest digest) and keeps it in the authorization, and every execution step requires it there.
        var archive = plan.Archive;
        var withheld = archive?.WithheldDocumentCount ?? 0;
        if (withheld > 0 && request.AcknowledgedPartialSourceManifestSha256Hex != archive!.ManifestSha256)
        {
            throw new BusinessException(ImportErrorCodes.PartialSourceNotAcknowledged, 422,
                "the archive is a partial package: document versions were withheld from it; acknowledge exactly its manifest digest to approve the import");
        }

        // Owner decision 2026-11-29 (item 4): the keyed source-key MAC of every approved keyed item and the keyed source digest are computed now,
        // under the organization's current duplicate-ledger MAC key, and stored with the approval, so the ledger entry of a record this import
        // commits can always be written from Authority evidence alone (after a crash, a cancellation, an expiry or the source's erasure).
        LedgerMacs? ledgerMacs = null;
        if (job.DuplicateDetectionEnabled)
        {
            try
            {
                ledgerMacs = await ApprovalLedgerMacsAsync(job, plan, cancellationToken).ConfigureAwait(false);
            }
            catch (ImportIntegrityException ex)
            {
                // A MAC key version that refuses authentication, or source parts that fail verification while the source digest is computed:
                // the Authority is not asked, nothing is bound; the job fails with an integrity incident.
                await IntegrityAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
                throw IntegrityFailure();
            }
            catch (EncryptionUnavailableException)
            {
                throw new BusinessException(ImportErrorCodes.EncryptionUnavailable, 503, "encryption is unavailable; approve the import again");
            }
            catch (IOException)
            {
                throw new BusinessException(ImportErrorCodes.StorageUnavailable, 503, "storage is unavailable; approve the import again");
            }
        }

        var approval = new AuthorityApproveImportRequest(context.OrganizationId, session, job.ImportJobId, plan.DryRunDigestHex, job.PartsDigestHex!, job.JobSeedDigestHex!, mapping.OwnerSubjectKind, mapping.OwnerTeamId,
            plan.BoundForms.Select(f => new AuthorityImportFormVersion(f.FormDefinitionId, f.FormVersionId, f.LayoutDigestHex)).ToList(),
            plan.ApprovedItems.Select(i => new AuthorityImportApprovedItem(i.RowNumber, i.ItemPath, i.ParentItemPath, i.FormDefinitionId, i.FormVersionId, i.FormRecordId, i.FormRelationshipDefinitionId,
                i.ItemCandidateDigest, i.Documents.Select(d => new AuthorityImportDocumentEntry(d.AttachmentOrdinal, d.DocumentVersionNumber, d.FileFieldDefinitionId, d.ManifestSha256, d.DocumentSizeBytes)).ToList())).ToList(),
            ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp), archive?.ExportAuthorizationId, archive?.ManifestSha256, withheld > 0 ? archive!.ManifestSha256 : null);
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
            || authorization.PartsDigestHex != job.PartsDigestHex || authorization.JobSeedDigestHex != job.JobSeedDigestHex
            || authorization.SourceWithheldDocumentCount != withheld || authorization.SourceExcludedChallengedRecordCount != 0 || authorization.AcknowledgedPartialSourceManifestSha256Hex != (withheld > 0 ? archive!.ManifestSha256 : null))
        {
            throw new BusinessException("AUTHORITY_RESPONSE_INVALID", 502, "the Authority's import authorization did not match the approval");
        }

        var stale = false;
        ImportIntegrityException? approvalIntegrity = null;
        try
        {
            await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                if (ledgerMacs is not null)
                {
                    // Third AI review M-C: the MACs become visible to other imports' commit checks in this transaction, under the organization's
                    // import lock (taken first), so the yield order below and at every commit is decided over one serialized view.
                    await scope.AcquireImportOrganizationLockAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
                }

                var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
                if (tracked.AuthorityImportAuthorizationId is null)
                {
                    if (tracked.ImportJobState != ImportJobStates.Validated || tracked.DryRunDigestHex != authorization.DryRunDigestHex || tracked.PartsDigestHex != authorization.PartsDigestHex
                        || tracked.JobSeedDigestHex != authorization.JobSeedDigestHex)
                    {
                        // A dry run, mapping or duplicate choice changed while the Authority approved: the approval binds inputs the job no longer
                        // has, and the Authority admits one approval per job, so the job can never run. It ends Stale (a new job is needed).
                        stale = true;
                    }
                    else if (tracked.ImportJobRevision != job.ImportJobRevision)
                    {
                        // Something else touched the job but its bound inputs are the approved ones: approving again replays the identical
                        // Authority approval and binds it.
                        throw new BusinessException(ImportErrorCodes.StepConflict, 409, "the import changed while it was being approved; approve it again");
                    }
                    else
                    {
                        var now = clock.GetUtcNow();
                        var yieldedAtApproval = 0;
                        if (ledgerMacs is not null)
                        {
                            var approvalRows = await scope.GetImportJobRowsAsync(importJobId, cancellationToken).ConfigureAwait(false);
                            foreach (var row in approvalRows)
                            {
                                if (row.SourceKeyMacHex is null && ledgerMacs.Items.TryGetValue(row.ItemPath, out var mac))
                                {
                                    row.DuplicateMacKeyVersion = ledgerMacs.KeyVersion;
                                    row.SourceKeyMacHex = mac;
                                    row.RowModifiedOn = now;
                                }
                            }

                            // Fourth AI review F2, F3: every retained MAC key version, and the approval time at storage precision.
                            var keyedItems = plan.Plan.Items.Where(i => ledgerMacs.Items.ContainsKey(i.ItemPath)).ToList();
                            yieldedAtApproval = await YieldToLaterVisibleImportsAsync(scope, tracked, StoredPrecision(authorization.ApprovedOn), approvalRows, keyedItems, now, cancellationToken).ConfigureAwait(false);

                            if (tracked.SourceKeyedDigestHex is null && ledgerMacs.SourceDigestHex is not null)
                            {
                                tracked.SourceKeyedDigestHex = ledgerMacs.SourceDigestHex;
                                tracked.SourceDigestMacKeyVersion = ledgerMacs.KeyVersion;
                            }

                            // Review minor 1: how many rows must hold a MAC, frozen with the approval (the guard's approval binding keeps it).
                            tracked.ApprovedKeyedItemCount = ledgerMacs.Items.Count;
                        }

                        tracked.AuthorityImportAuthorizationId = authorization.ImportAuthorizationId;
                        tracked.ApprovedOn = StoredPrecision(authorization.ApprovedOn); // fourth AI review F3: the value PostgreSQL stores
                        tracked.ExpiresOn = authorization.ExpiresOn;
                        ImportJobLifecycle.Move(tracked, ImportJobStates.Approved, now);
                        reconciler.Record(scope, context, tracked, AuditActions.ImportApproved, "import approved with step-up; the Authority bound the approved item set",
                            new { importJobId, importAuthorizationId = authorization.ImportAuthorizationId, approvedItemCount = authorization.ApprovedItemCount, dryRunDigest = authorization.DryRunDigestHex, yieldedItemCount = yieldedAtApproval,
                                withheldDocumentCount = authorization.SourceWithheldDocumentCount });
                        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (ImportIntegrityException ex)
        {
            // Fourth AI review F2: a retained MAC key version refused authentication (or none is left) while the approval's yield check ran
            // under the lock: nothing was bound (the transaction rolled back); the Authority's approval is revoked and the job fails with an
            // integrity incident, as when the approval's own MAC key fails before the Authority is asked.
            approvalIntegrity = ex;
        }
        catch (EncryptionUnavailableException)
        {
            // Nothing was bound; approving again replays the identical Authority approval and binds it.
            throw new BusinessException(ImportErrorCodes.EncryptionUnavailable, 503, "encryption is unavailable; approve the import again");
        }

        if (approvalIntegrity is not null)
        {
            try
            {
                // Sixth AI review M1: by job, and the answer must be of the authorization the Authority just approved for this job.
                await RevokeApprovalAsync(context, job, authorization).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or ImportIntegrityException)
            {
                // The Authority's expiry bounds an unbound approval regardless; nothing can be registered under it without this job's binding (an
                // answer of another authorization is this integrity failure's incident, recorded below).
            }

            await IntegrityAsync(context, job, approvalIntegrity, CancellationToken.None).ConfigureAwait(false);
            throw IntegrityFailure();
        }

        if (stale)
        {
            try
            {
                await RevokeApprovalAsync(context, job, authorization).ConfigureAwait(false);
            }
            catch (ImportIntegrityException ex)
            {
                // Sixth AI review M1: the Authority answered the revocation of this job with another authorization than the one it approved.
                await IntegrityAsync(context, job, ex, CancellationToken.None).ConfigureAwait(false);
                throw IntegrityFailure();
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
            {
                // The Authority's expiry bounds an unbound approval regardless; nothing can be registered under it without this job's binding.
            }

            await MoveAsync(context, importJobId, ImportJobStates.Stale, "IMPORT_DRY_RUN_STALE", AuditActions.ImportStale, CancellationToken.None).ConfigureAwait(false);
            throw DryRunStale();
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

        if (ImportRevocations.MayHoldAuthorization(job))
        {
            // Sixth AI review M1: by job (seventh AI review F6: also when the business-held id was cleared); the Authority's answer must be of the
            // job and of its bound authorization. Seventh AI review F1: a refusal (for example 403 ACTOR_NOT_BOUND, the importer's identity
            // binding disabled) is the caller's answer, never an integrity failure: nothing was revoked and the job is not cancelled.
            AuthorityImportRevocation revocation;
            try
            {
                revocation = await imports.RevokeAsync(context.ToDelegatedUser(), ImportRevocations.ForJob(context.OrganizationId, job, ImportRevocations.Cancelled), CancellationToken.None).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex) when (!ex.Retryable && (ex.HttpStatusCode == 403 || (ex.HttpStatusCode == 404 && ex.ErrorCode == AuthorityImportErrorCodes.AuthorizationNotAvailable)))
            {
                // Eighth AI review 5: the job is on the importer's screen, so a refusal is not "import not found": nothing was cancelled, and the
                // approval expires by itself (the sweeper's workload revocation, which needs no identity binding, revokes it at the latest then).
                throw ImportErrorCodes.CancelRefused(ex);
            }
            catch (AuthorityClientException ex)
            {
                throw ImportErrorCodes.Map(ex);
            }

            try
            {
                ImportRevocations.RequireOwn(job, revocation, job.AuthorityImportAuthorizationId);
            }
            catch (ImportIntegrityException ex)
            {
                await IntegrityAsync(context, job, ex, CancellationToken.None).ConfigureAwait(false);
                throw IntegrityFailure();
            }

            // Seventh AI review F5: the job's own completing step had already revoked it (its answer or its terminal transaction was lost): the
            // job completed, it is not cancelled.
            var completed = ImportRevocations.RevokedByCompletion(revocation) && ImportJobStates.CanTransition(job.ImportJobState, ImportJobStates.Completed);
            ImportEvidenceItems evidence;
            try
            {
                evidence = await reconciler.EvidenceAsync(context, job, cancellationToken).ConfigureAwait(false);
            }
            catch (ImportIntegrityException ex)
            {
                // Eighth AI review 5: evidence of another authorization than the bound one, after the revocation: the incident and a stop.
                await IntegrityAsync(context, job, ex, CancellationToken.None).ConfigureAwait(false);
                throw IntegrityFailure();
            }

            await reconciler.FinalizeAsync(context, importJobId, context.OrganizationId, context.LocalUserId, evidence, completed ? ImportJobStates.Completed : ImportJobStates.Cancelled,
                completed ? null : "CANCELLED", cancellationToken, revocationConfirmed: true).ConfigureAwait(false);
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

        // Second AI review B6: when the organization's pacing budget has no room for even one record and the job's next work is registering
        // records, the step does nothing; this is decided before the lease, CheckImport, the evidence read and the re-plan, and the answer
        // tells the runner when the next step can register the records it needs.
        if (await PacingWaitAsync(job, cancellationToken).ConfigureAwait(false) is { } wait)
        {
            return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false) with { RetryAfterMilliseconds = wait };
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

        Exception? paused = null;
        try
        {
            job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
            var lease = new ImportStepLease(store, clock, importJobId, owner, TimeSpan.FromSeconds(options.LeaseSeconds), job.ImportJobRevision);
            if (ImportJobStates.IsTerminal(job.ImportJobState))
            {
                return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
            }

            await StepAsync(context, job, session, lease, cancellationToken).ConfigureAwait(false);
            await ResetFailuresAsync(context, importJobId, lease, cancellationToken).ConfigureAwait(false);
        }
        catch (ImportCompletedByRevocationException)
        {
            // Sixth AI review m1: the job ended (completed) from the Authority-held COMPLETED revocation; the step has nothing left to do.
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
            paused = await PauseAsync(context, job, ImportErrorCodes.StorageUnavailable, cancellationToken).ConfigureAwait(false);
        }
        catch (EncryptionUnavailableException)
        {
            paused = await PauseAsync(context, job, ImportErrorCodes.EncryptionUnavailable, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            paused = await PauseAsync(context, job, ImportErrorCodes.AuthorityUnavailable, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
            await scope.ReleaseImportJobLeaseAsync(importJobId, owner, CancellationToken.None).ConfigureAwait(false);
            await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        // Seventh AI review F5: a pause that reached the failure limit may have completed the job instead (its completing revocation was
        // found); only a real pause or failure is the caller's error.
        if (paused is not null and not ImportCompletedByRevocationException)
        {
            throw paused;
        }

        return await ResponseAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
    }

    private async Task StepAsync(RequestContext context, ImportJob job, string session, ImportStepLease lease, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        // Eighth AI review 7 (F6 on the stop path): a binding cleared after the step was admitted is an integrity failure; the stop that follows
        // revokes by job (the job is approved, so it may hold an authorization).
        var authorizationId = job.AuthorityImportAuthorizationId ?? throw new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false);
        var check = await CheckAsync(context, job, session, [], cancellationToken).ConfigureAwait(false);
        var evidence = await reconciler.EvidenceAsync(context, job, cancellationToken).ConfigureAwait(false);
        var approvedPaths = evidence.Select(e => e.ItemPath).ToHashSet(StringComparer.Ordinal);

        // §3.5 "Use at execution" (review 2 B1; AI review M1): the import's own inputs must reproduce the Authority-bound digests (else Failed,
        // incident); a business catalog that no longer reproduces the approved item set is Stale; the live duplicate ledger is not consulted.
        ImportPlanResult plan;
        try
        {
            plan = await planning.PlanAsync(job, scan: false, new ImportExecutionBinding(approvedPaths, check.DryRunDigestHex, check.ApprovedItemSetDigestHex, check.PartsDigestHex, check.JobSeedDigestHex,
                check.OwnerSubjectKind, check.OwnerTeamId, check.FormVersions.Select(f => new ImportBoundFormVersion(f.FormDefinitionId, f.FormVersionId, f.LayoutDigestHex)).ToList(),
                check.SourceWithheldDocumentCount, check.AcknowledgedPartialSourceManifestSha256Hex), cancellationToken).ConfigureAwait(false);
        }
        catch (ImportCatalogChangedException ex)
        {
            await StopAsync(context, job, ImportJobStates.Stale, ex.ReasonCode, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ex.ReasonCode, 409, ex.ReasonCode == AuthorityImportErrorCodes.FormVersionChanged
                ? "the form was published again since the import was approved; a new dry run and approval are needed"
                : "the form's fields, options or related lists changed since the import was approved; a new dry run and approval are needed");
        }

        var items = plan.Plan.Items.Where(i => approvedPaths.Contains(i.ItemPath)).ToDictionary(i => i.ItemPath, StringComparer.Ordinal);

        // Second AI review B2, owner decision 2026-11-29 (item 4): every record the Authority's evidence shows committed by this import has its
        // duplicate-ledger entry before anything else is committed (a crash or a ledger failure after a record's commit left it without one),
        // written from the MACs stored at approval; every approved keyed item must have one.
        var ledgerRows = job.DuplicateDetectionEnabled ? (await RowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.ItemPath, StringComparer.Ordinal) : [];
        RequireLedgerMacs(job, items.Values, ledgerRows.Values.ToList());
        await BackfillLedgerAsync(job, evidence, cancellationToken).ConfigureAwait(false);

        if (job.ImportJobState is ImportJobStates.Approved or ImportJobStates.Paused)
        {
            var resumed = job.ImportJobState == ImportJobStates.Paused;
            job = await MutateAsync(context, job.ImportJobId, lease, j =>
            {
                j.LastErrorCode = null;
                j.StateReasonCode = null;
                ImportJobLifecycle.Move(j, ImportJobStates.Processing, clock.GetUtcNow());
            }, resumed ? (AuditActions.ImportResumed, (object)new { importJobId = job.ImportJobId, idempotencyKeyDigest = job.IdempotencyKeyDigest }) : null, cancellationToken).ConfigureAwait(false);
        }

        var byPath = evidence.ToDictionary(e => e.ItemPath, StringComparer.Ordinal);
        var rows = (await RowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.ItemPath, StringComparer.Ordinal);

        // Sixth AI review m5: a data error that the Authority's evidence shows committed under this import (a create path that refused after the
        // Authority committed, for an item that holds no source key or of a job without duplicate detection, whose refusal reads no evidence)
        // is the commit it is, as the job's end would derive it: the row is corrected before the step plans its documents and its children, so
        // the children are not blocked as ParentNotImported although the parent was imported. Its ledger entry, when it has a key, was written
        // above (BackfillLedgerAsync). The evidence's record must be the planned one.
        foreach (var refused in rows.Values.Where(r => r.RowOutcomeCode == ImportRowOutcomes.DataError && byPath.GetValueOrDefault(r.ItemPath) is { FirstContentCommittedUnderImport: true }).ToList())
        {
            if (!items.TryGetValue(refused.ItemPath, out var planned) || byPath[refused.ItemPath].FormRecordId != planned.FormRecordId)
            {
                throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
            }

            await UpdateRowAsync(job.ImportJobId, refused.ItemPath, r =>
            {
                if (r.RowOutcomeCode == ImportRowOutcomes.DataError)
                {
                    r.RowOutcomeCode = ImportRowOutcomes.Committed;
                }
            }, cancellationToken).ConfigureAwait(false);
            refused.RowOutcomeCode = ImportRowOutcomes.Committed;
        }

        var dataErrors = rows.Values.Where(r => r.RowOutcomeCode == ImportRowOutcomes.DataError).Select(r => r.ItemPath).ToHashSet(StringComparer.Ordinal);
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
                var pendingItem = items[pending.ItemPath];
                var parentCommitted = pendingItem.Parent is { } pendingParent && byPath.GetValueOrDefault(pendingParent.ItemPath)?.FirstContentCommittedUnderImport == true;
                if (await CommitItemAsync(context, job, session, pendingItem, pending, parentCommitted, ledgerRows.GetValueOrDefault(pending.ItemPath), lease, cancellationToken).ConfigureAwait(false))
                {
                    byPath[pending.ItemPath] = pending with { FirstContentCommittedUnderImport = true, CommittedContentRevision = 1 };
                }
                else
                {
                    dataErrors.Add(pending.ItemPath);
                }

                budget--;
            }

            // (b) Documents of committed items, version by version from the Authority's evidence head (a version waiting for the Worker ends
            // the step). An item whose documents all settled at the evidence total it still shows costs no call (AI review M2).
            var documentBytes = 0L;
            foreach (var item in items.Values.Where(i => i.Documents.Count > 0 && byPath.GetValueOrDefault(i.ItemPath) is { FirstContentCommittedUnderImport: true, ContentHeadQuarantined: false }).OrderBy(i => i.Ordinal))
            {
                if (Elapsed() || documentBytes >= options.StepByteLimit)
                {
                    return;
                }

                var outcome = await DocumentsAsync(context, job, session, item, byPath[item.ItemPath], rows[item.ItemPath], seed, check.ApprovedItemSetDigestHex, lease, cancellationToken).ConfigureAwait(false);
                documentBytes += outcome.Bytes;
                if (outcome.Waiting)
                {
                    return;
                }
            }

            // (c) The next items whose parent is committed: validate, pace, register just in time (one batch), commit.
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

            var candidates = eligible.Where(i => !dataErrors.Contains(i.ItemPath)).ToList();
            if (candidates.Count > 0)
            {
                // Phase C14b (WP-0 §3.6, §3.7.3; OD-C14b-4 A): execution-time validation uses the organization's effective option availability,
                // and the registration batch is fenced on the head revisions it used (the option heads of the import's forms and the
                // interpretation TIME_ZONE). A pending or unverified head pauses the job (retried); a disabled interpretation zone is Stale.
                var (availability, catalogFence) = await ExecutionAvailabilityAsync(context, job, plan.Plan.Catalog, cancellationToken).ConfigureAwait(false);
                // §3.6/§8 pacing (AI review M8): the organization's budget, reserved under its import lock; none left means this step does
                // less and the runner continues with the next one.
                var allowed = await PaceAsync(context, job, lease, Math.Min(Math.Min(budget, MaximumBatchItems), candidates.Count), cancellationToken).ConfigureAwait(false);
                var batch = new List<ImportPlannedItem>();
                foreach (var item in candidates)
                {
                    if (batch.Count >= allowed)
                    {
                        break;
                    }

                    // Review 2 M2: execution-time validation runs before the item enters a batch; a failure (for example an option deactivated
                    // after the dry run) is a per-item data error, never registered.
                    await planner.ValidateAsync(item, plan.Plan.Catalog.Forms[item.FormDefinitionId], job, cancellationToken, availability).ConfigureAwait(false);
                    if (!item.IsValid)
                    {
                        await DataErrorAsync(job, item, item.Issues, cancellationToken).ConfigureAwait(false);
                        dataErrors.Add(item.ItemPath);
                        continue;
                    }

                    // AI review M1, review M2: a record key another import committed after this approval, or that another import must be left
                    // to import (third AI review M-C: the deterministic yield of CollisionAsync), is not registered. The check and the yielding
                    // row's data error are one transaction under the organization's import lock, as at commit, so another import's check sees the
                    // yield (the commit checks again under the lock).
                    if (job.DuplicateDetectionEnabled && item.SourceRecordKey is { Length: > 0 })
                    {
                        string? collision;
                        await using (var probe = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
                        {
                            await probe.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
                            collision = await CollisionAsync(probe, job, item, ledgerRows.GetValueOrDefault(item.ItemPath), cancellationToken).ConfigureAwait(false);
                            if (collision is not null)
                            {
                                await YieldRowAsync(probe, job, item.ItemPath, collision, cancellationToken).ConfigureAwait(false);
                            }
                        }

                        if (collision is not null)
                        {
                            dataErrors.Add(item.ItemPath);
                            continue;
                        }
                    }

                    batch.Add(item);
                }

                if (batch.Count > 0)
                {
                    await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
                    var registration = await RegisterAsync(context, job, authorizationId, session, batch, lease, cancellationToken, catalogFence).ConfigureAwait(false);
                    foreach (var item in batch)
                    {
                        if (Elapsed() && item != batch[0])
                        {
                            return; // registered items are committed first by the next step
                        }

                        await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
                        var registered = new AuthorityImportItemEvidence(byPath.GetValueOrDefault(item.ItemPath)?.ItemOrdinal ?? 0, item.RowNumber, item.ItemPath, item.FormRecordId, true, registration.CommandId, 0, null, false, null, false, [],
                            item.Documents.Count);
                        if (!await CommitItemAsync(context, job, session, item, registered, item.Parent is not null, ledgerRows.GetValueOrDefault(item.ItemPath), lease, cancellationToken, registration).ConfigureAwait(false))
                        {
                            dataErrors.Add(item.ItemPath);
                        }
                    }
                }

                return;
            }

            // Nothing left to register or commit, and every document settled: the job ends, from Authority evidence (the document counts each
            // committed item must hold come from the verified plan, whose document entries are bound in the Authority's approved item set).
            if (eligible.Count == 0)
            {
                var final = await reconciler.EvidenceAsync(context, job, cancellationToken).ConfigureAwait(false);
                if (final.Any(e => !dataErrors.Contains(e.ItemPath) && !e.FirstContentCommittedUnderImport && e.CommittedContentRevision == 0))
                {
                    return; // a registration without a head, or an item still waiting for its parent: the next step continues
                }

                // Fifth AI review F1-4: the Authority revokes the authorization before the evidence the job ends with is read, as StopAsync
                // does. A first content head is committed only under a live authorization, checked under the Authority's organization lock that
                // the revocation also takes, so after it no step whose lease expired while it was still inside the create path can commit a
                // record that the final evidence, the outcomes and the ledger reconciliation would miss. Sixth AI review m1: a revocation whose
                // answer is an outage pauses the job with its outcome unknown (the Authority may have committed it); the next step revokes again
                // and completes the job, or meets the revocation and completes it from the Authority-held COMPLETED reason.
                await RevokeForCompletionAsync(context, job, cancellationToken).ConfigureAwait(false);
                ImportEvidenceItems closed;
                try
                {
                    closed = await reconciler.EvidenceAsync(context, job, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
                {
                    // C-221 (delta review M1): revoked, but the evidence could not be read. The job is not ended Completed from BusinessDb rows: the
                    // end is deferred (the job pauses; its authorization is revoked, so nothing more can be committed), and the next step meets the
                    // revocation, recognises the completion's own reason and ends the job from its complete evidence (CompletedRevocationAsync).
                    _ = ex;
                    await DeferStopAsync(context, job.ImportJobId).ConfigureAwait(false);
                    throw Deferred();
                }

                // B2 and item 4: FinalizeAsync writes the final evidence's committed records, and the source digest entry, to the ledger in the
                // same transaction as the terminal state.
                await reconciler.FinalizeAsync(context, job.ImportJobId, job.TenantId, job.RequestedByUserId, closed, ImportJobStates.Completed, null, CancellationToken.None,
                    revocationConfirmed: true).ConfigureAwait(false);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    /// <summary>
    /// §3.6/§8 (AI review M8): reserves up to <paramref name="desired"/> records of the organization's import budget (at most
    /// <see cref="ImportOptions.MaximumRecordsPerSecond"/> sustained, a burst of one batch) under the organization's import lock, against the
    /// latest reservation of any of its jobs; returns how many this step may register and commit (0: none now).
    /// </summary>
    private async Task<int> PaceAsync(RequestContext context, ImportJob job, ImportStepLease lease, int desired, CancellationToken cancellationToken)
    {
        if (desired <= 0)
        {
            return 0;
        }

        var rate = (double)options.MaximumRecordsPerSecond;
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var horizon = await scope.GetImportPacingHorizonAsync(job.TenantId, now, cancellationToken).ConfigureAwait(false);
        var start = horizon is { } busy && busy > now ? busy : now;
        var room = now + TimeSpan.FromSeconds(MaximumBatchItems / rate) - start;
        var allowed = Math.Min(desired, (int)Math.Floor((room.TotalSeconds * rate) + 1e-9));
        if (allowed <= 0)
        {
            return 0; // nothing staged: the scope ends without a commit and the lock is released
        }

        var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
        lease.Require(tracked);
        tracked!.PacingReservedUntil = start + TimeSpan.FromSeconds(allowed / rate);
        ImportJobLifecycle.Touch(tracked, now);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        lease.Committed(tracked);
        return allowed;
    }

    /// <summary>
    /// Second AI review B6: the milliseconds to wait before a step of a <c>Processing</c> job can register anything, or null when a step is
    /// worth running now. It is null unless (from the job's rows) records remain to be registered and no committed record has documents
    /// still to import, and the organization's pacing reservation (<see cref="PaceAsync"/>'s formula) leaves room for no record at all. The
    /// wait is until there is room for the records the next step would register (at most one batch). The rows only schedule work: a wrong
    /// hint delays a step by at most one pacing burst, and every decision is still the step's own.
    /// </summary>
    private async Task<int?> PacingWaitAsync(ImportJob job, CancellationToken cancellationToken)
    {
        if (job.ImportJobState != ImportJobStates.Processing)
        {
            return null; // the first step after approval or a resume always runs (state change, rebind, outage recovery)
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var rows = await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
        var pending = rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.Valid);
        if (pending == 0 || rows.Any(r => r.RowOutcomeCode == ImportRowOutcomes.Committed && r.DocumentEntryCount > 0 && !ImportRowIssues.Parse(r.RowIssueCodesJson).DocumentsSettled))
        {
            return null;
        }

        var now = clock.GetUtcNow();
        if (await scope.GetImportPacingHorizonAsync(job.TenantId, now, cancellationToken).ConfigureAwait(false) is not { } busy || busy <= now)
        {
            return null;
        }

        var rate = (double)options.MaximumRecordsPerSecond;
        var burst = TimeSpan.FromSeconds(MaximumBatchItems / rate);
        if (Math.Floor(((now + burst - busy).TotalSeconds * rate) + 1e-9) >= 1)
        {
            return null; // room for at least one record: the step runs and reserves what it can
        }

        var desired = Math.Min(Math.Min(options.StepItemLimit, MaximumBatchItems), pending);
        var wait = busy - (now + TimeSpan.FromSeconds((MaximumBatchItems - desired) / rate));
        return (int)Math.Clamp(Math.Ceiling(wait.TotalMilliseconds), 1, burst.TotalMilliseconds);
    }

    /// <summary>A successful step clears the consecutive-failure count, so only outages in a row fail a job (never a reset on resume alone).</summary>
    private async Task ResetFailuresAsync(RequestContext context, Guid importJobId, ImportStepLease lease, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false);
        if (tracked is null || ImportJobStates.IsTerminal(tracked.ImportJobState) || tracked.ConsecutiveFailureCount == 0)
        {
            return;
        }

        tracked.ConsecutiveFailureCount = 0;
        ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        lease.Committed(tracked);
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
        // Sixth AI review m1: a revocation the job's own completing step made (its answer, or its terminal transaction, was lost) completes the
        // job from the Authority's evidence instead of failing it.
        if (ex.ErrorCode == AuthorityImportErrorCodes.AuthorizationRevoked)
        {
            try
            {
                if (await CompletedRevocationAsync(context, job).ConfigureAwait(false))
                {
                    return new ImportCompletedByRevocationException();
                }
            }
            catch (AuthorityClientException outage) when (outage.Retryable || outage.HttpStatusCode >= 500)
            {
                // Seventh AI review F4: the evidence that would tell a completion's revocation from another one is unreadable: the step pauses
                // (counted), and the next one asks again; the job never fails on an outage here.
                return await PauseAsync(context, job, outage.ErrorCode is "AUTHORITY_NOT_READY" ? outage.ErrorCode : ImportErrorCodes.AuthorityUnavailable, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return await PauseAsync(context, job, ImportErrorCodes.AuthorityUnavailable, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException)
            {
                // Eighth AI review 4: a refusal of the user's evidence read (403 ACTOR_NOT_BOUND, IMPORT_AUTHORIZATION_NOT_AVAILABLE) falls through
                // to the revoked case below: the job stops, and the stop's revocation answer still recognises a completion's revocation (F5).
            }
        }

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
                return await StopAsync(context, job, ImportJobStates.Failed, ex.ErrorCode, cancellationToken).ConfigureAwait(false) switch
                {
                    StopOutcome.Completed => new ImportCompletedByRevocationException(),
                    StopOutcome.Deferred => Deferred(),
                    _ => new BusinessException(ex.ErrorCode, ex.HttpStatusCode is >= 400 and < 500 ? ex.HttpStatusCode : 409, "the import can no longer continue"),
                };
            default:
                return ex.Retryable || ex.HttpStatusCode >= 500
                    ? await PauseAsync(context, job, ex.ErrorCode is "AUTHORITY_NOT_READY" ? ex.ErrorCode : ImportErrorCodes.AuthorityUnavailable, cancellationToken).ConfigureAwait(false)
                    : await StopAndReturnAsync(context, job, ex).ConfigureAwait(false);
        }
    }

    private async Task<Exception> StopAndReturnAsync(RequestContext context, ImportJob job, AuthorityClientException ex) =>
        await StopAsync(context, job, ImportJobStates.Failed, ex.ErrorCode, CancellationToken.None).ConfigureAwait(false) switch
        {
            StopOutcome.Completed => new ImportCompletedByRevocationException(),
            StopOutcome.Deferred => Deferred(),
            _ => ex,
        };

    /// <summary>The Authority's converging answer (its gate is closed or its state moved during a check); retryable, never a job failure.</summary>
    private const string AuthorityNotReady = "AUTHORITY_NOT_READY";

    /// <summary>Final AI review F1: the answer of a stop that was deferred (the job paused until its evidence can be read completely).</summary>
    private static BusinessException Deferred() =>
        new(ImportErrorCodes.AuthorityUnavailable, 503, "the import paused; it resumes from the last committed item when the service is available");

    /// <summary>What a stop did (final AI review F1).</summary>
    private enum StopOutcome
    {
        /// <summary>The job ended in the requested state (or was already terminal).</summary>
        Stopped,

        /// <summary>The job ended Completed: its own completion had revoked the authorization and its complete evidence was read.</summary>
        Completed,

        /// <summary>
        /// Its own completion had revoked the authorization, but the evidence could not be read completely: the job is paused (not ended), so its
        /// outcomes are never decided from BusinessDb rows; the next step reads the evidence again.
        /// </summary>
        Deferred,
    }

    /// <summary>
    /// One RegisterImportedRecords batch (OD-C13-4 B). The attempt number is persisted before the submission (review 2 M1): a refused
    /// attempt (stale revision, Authority not ready) is retried with the next number, and idempotency across attempts and crashes comes from
    /// the Authority rule that an item already registered under the same authorization succeeds again. The number counts the attempts of the
    /// current batch and is reset when a batch is effective (AI review m3), so it stays far inside the Authority's 1..1000.
    /// </summary>
    private async Task<(Guid CommandId, long AuthorizationRevision)> RegisterAsync(RequestContext context, ImportJob job, Guid authorizationId, string session, IReadOnlyList<ImportPlannedItem> batch, ImportStepLease lease, CancellationToken cancellationToken,
        IReadOnlyList<Common.Authority.CatalogPolicyFenceEntry>? catalogFence = null)
    {
        var registrations = batch.Select(i => new AuthorityImportedRecordRegistration(i.ItemPath, i.FormRecordId, i.FormDefinitionId, i.FormVersionId, i.CandidateDigestHex!, i.Parent?.FormRecordId,
            i.Relationship?.FormRelationshipDefinitionId, i.Parent is null && job.OwnerSubjectKind == ImportOwnerSubjectKinds.Team ? job.OwnerTeamId : null)).ToList();
        var tuples = registrations.Select(r => r.ItemPath + ":" + r.FormRecordId.ToString("D") + ":" + r.ItemCandidateDigestHex).ToList();
        for (var tries = 0; tries < 3; tries++)
        {
            var updated = await MutateAsync(context, job.ImportJobId, lease, j => { j.RegistrationAttemptNumber++; ImportJobLifecycle.Touch(j, clock.GetUtcNow()); }, null, cancellationToken).ConfigureAwait(false);
            var attempt = updated.RegistrationAttemptNumber;
            if (attempt > 1000)
            {
                // C-221 re-review M-1: the attempt number only grows (it is part of the idempotency key and is reset only by an effective batch, which
                // can no longer happen past the Authority's 1..1000), so the job can never register again: it fails now instead of pausing for ever
                // as a converging Authority would.
                throw await PauseAsync(context, job, ImportErrorCodes.AuthorityUnavailable, cancellationToken, failNow: true).ConfigureAwait(false);
            }

            var key = ImportDigests.BatchIdempotencyKey(authorizationId, tuples, attempt);
            if (attempt > 1)
            {
                await AuditAsync(context, updated, AuditActions.ImportRetried, "import registration batch retried", new { importJobId = job.ImportJobId, attemptNumber = attempt, idempotencyKeyDigest = ImportDigests.Sha256Hex(key) }, cancellationToken).ConfigureAwait(false);
            }

            var payload = JsonSerializer.SerializeToElement(new AuthorityRegisterImportedRecordsPayload(authorizationId, attempt, session, registrations, catalogFence is { Count: > 0 } ? catalogFence : null), PayloadOptions);
            try
            {
                var revision = await awaiter.Authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.ManageOrganization), cancellationToken).ConfigureAwait(false);
                var command = await awaiter.SubmitAndAwaitAsync(context.ToDelegatedUser(), new SecurityCommandRequest(context.OrganizationId, SecurityCommandKind.RegisterImportedRecords,
                    new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), revision.AuthorizationRevision, payload, "import records"), key, cancellationToken).ConfigureAwait(false);
                if (command.CommandStatus == SecurityCommandStatus.Effective)
                {
                    await MutateAsync(context, job.ImportJobId, lease, j => { j.RegistrationAttemptNumber = 0; ImportJobLifecycle.Touch(j, clock.GetUtcNow()); }, null, cancellationToken).ConfigureAwait(false);
                    return (command.CommandId, command.AuthorizationRevision);
                }

                if (command.CommandStatus == SecurityCommandStatus.Rejected && command.RejectionReasonCode is "STALE_AUTHORIZATION_REVISION" or "AUTHORITY_NOT_READY")
                {
                    continue;
                }

                if (command.CommandStatus == SecurityCommandStatus.Rejected && FormRecords.Values.CatalogPolicyCodes.IsRetryable(command.RejectionReasonCode ?? string.Empty))
                {
                    // Phase C14b (OD-C14b-4 A): a catalogue head the validation used advanced; nothing was registered. The job pauses and the
                    // next step validates every unregistered item again against the new state (never a per-item data error).
                    throw await PauseAsync(context, job, FormRecords.Values.CatalogPolicyCodes.PolicyChanged, cancellationToken, status: 409).ConfigureAwait(false);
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
            catch (AuthorityClientException ex) when (FormRecords.Values.CatalogPolicyCodes.IsRetryable(ex.ErrorCode))
            {
                throw await PauseAsync(context, job, FormRecords.Values.CatalogPolicyCodes.PolicyChanged, cancellationToken, status: 409).ConfigureAwait(false);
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
    /// the presented candidate digest must be the approved one. With duplicate detection, the organization's ledger is checked and written under
    /// the organization's import lock around the commit (AI review M1), so a record key another import committed after this approval is a
    /// per-item outcome, never a second record. A refusal of the create path for this item (validation, a parent that is no longer editable,
    /// a cardinality or a permission of the item; AI review M6) is a per-item data error with the path's code: the record stays an empty
    /// registration (RegisteredNotCommitted) and the job goes on. An outage pauses, an integrity refusal and every Authority refusal stop the job.
    /// </summary>
    /// <param name="parentCommittedUnderImport">The Authority's evidence shows this import committed the item's parent (always so for a child the
    /// step reaches: children are registered only after their parent's commit).</param>
    /// <param name="ledgerRow">The item's row as the step read it, with its stored source-key MAC (review minor 4: not read again per commit).</param>
    /// <remarks>
    /// Review M1: a refusal of the create path is captured and handled only after the guard scope, and with it the organization's import lock,
    /// is released, because a stop or a pause ends the job through <see cref="ImportEvidenceReconciler.FinalizeAsync"/>, which takes that lock
    /// on a connection of its own.
    /// </remarks>
    private async Task<bool> CommitItemAsync(RequestContext context, ImportJob job, string session, ImportPlannedItem item, AuthorityImportItemEvidence evidence, bool parentCommittedUnderImport,
        ImportJobRow? ledgerRow, ImportStepLease lease, CancellationToken cancellationToken, (Guid CommandId, long AuthorizationRevision)? registration = null)
    {
        var check = await CheckAsync(context, job, session, [item.ItemPath], cancellationToken).ConfigureAwait(false);
        var approved = check.Items.SingleOrDefault(i => i.ItemPath == item.ItemPath);
        if (approved is null || approved.ItemCandidateDigestHex != item.CandidateDigestHex || approved.FormRecordId != item.FormRecordId || approved.FormVersionId != item.FormVersionId
            || approved.ParentFormRecordId != item.Parent?.FormRecordId || evidence.FormRecordId != item.FormRecordId)
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }

        string? collision = null;
        Exception? refusal = null;
        IBusinessScope? guard = null;
        try
        {
            if (job.DuplicateDetectionEnabled && item.SourceRecordKey is { Length: > 0 })
            {
                guard = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
                await guard.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
                collision = await CollisionAsync(guard, job, item, ledgerRow, cancellationToken).ConfigureAwait(false);
                if (collision is not null)
                {
                    // Third AI review M-C: the yielding row's data error commits in the guard transaction, before the lock is released, so the
                    // next import's check under the lock sees that this one gave the key up.
                    await YieldRowAsync(guard, job, item.ItemPath, collision, cancellationToken).ConfigureAwait(false);
                }
            }

            if (collision is null)
            {
                var commandId = registration?.CommandId ?? evidence.RegisteredBySecurityCommandId ?? Guid.Empty;
                try
                {
                    await records.CreateAsync(context, new ImportedRecordCreation(job.ImportJobId, item.FormDefinitionId, item.FormVersionId, item.Values, item.GroupRequests(),
                        item.Parent is null && job.OwnerSubjectKind == ImportOwnerSubjectKinds.Team ? job.OwnerTeamId : null, item.Parent?.FormRecordId, item.Relationship?.FormRelationshipDefinitionId,
                        commandId, registration?.AuthorizationRevision ?? check.AuthorizationRevision, item.IdempotencyKey,
                        availabilitySource is null ? null : ImportMappingConfiguration.Parse(job.MappingConfigurationJson).Presets.TimeZone), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is BusinessException or AuthorityClientException)
                {
                    refusal = ex; // handled below, once the organization's import lock is released (review M1)
                }

                if (refusal is null)
                {
                    await UpdateRowAsync(job.ImportJobId, item.ItemPath, r => r.RowOutcomeCode = ImportRowOutcomes.Committed, cancellationToken).ConfigureAwait(false);

                    // A crash or a failure here (a lost connection, a database failure) leaves the record committed without its ledger entry; the
                    // next step, the job's end, a cancellation, a stop or the sweeper writes it from the MAC stored at approval (B2; item 4), and
                    // meanwhile another import's commit of the same key meets this job's stored MAC (review M2).
                    await LedgerAsync(job, item, ledgerRow, guard, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (guard is not null)
            {
                await guard.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (collision is not null)
        {
            return false; // the data error was written under the lock
        }

        if (refusal is not null)
        {
            return await CreateRefusedAsync(context, job, item, evidence.ItemOrdinal, refusal, parentCommittedUnderImport, cancellationToken).ConfigureAwait(false);
        }

        await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// A refusal of the create path for one item, handled outside the guard scope (review M1): a republished form makes the job Stale, an outage
    /// pauses, an integrity refusal and every Authority refusal stop the job, and any other refusal of this item is a per-item data error
    /// (false) — unless the Authority committed the record before the refusal (fourth AI review F1; <see cref="RefusedItemAsync"/>), when it is
    /// the commit it is (true). A stop rethrows the original error.
    /// </summary>
    private async Task<bool> CreateRefusedAsync(RequestContext context, ImportJob job, ImportPlannedItem item, int evidenceOrdinal, Exception refusal, bool parentCommittedUnderImport, CancellationToken cancellationToken)
    {
        try
        {
            ExceptionDispatchInfo.Capture(refusal).Throw();
        }
        catch (BusinessException ex) when (ex.ErrorCode == AuthorityImportErrorCodes.FormVersionChanged)
        {
            await StopAsync(context, job, ImportJobStates.Stale, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (BusinessException ex) when (ex.HttpStatusCode >= 500)
        {
            throw await PauseAsync(context, job, RetryableCode(ex.ErrorCode), cancellationToken).ConfigureAwait(false);
        }
        catch (BusinessException ex) when (FormRecords.Values.CatalogPolicyCodes.IsRetryable(ex.ErrorCode))
        {
            // Phase C14b (OD-C14b-4 A): the create path's content commit was fenced out by a catalogue change (or a pending one); nothing was
            // committed for the item. The job pauses and the next step revalidates the item: a retryable condition, never a data error.
            throw await PauseAsync(context, job, FormRecords.Values.CatalogPolicyCodes.PolicyChanged, cancellationToken, status: 409).ConfigureAwait(false);
        }
        catch (BusinessException ex) when (ex.HttpStatusCode == 423)
        {
            // The create path's own integrity verification failed (it recorded its incident): the job stops, nothing further is created.
            await IntegrityRefusalAsync(context, job, ex).ConfigureAwait(false);
            throw;
        }
        catch (BusinessException ex) when (ex.ErrorCode == "IDEMPOTENCY_CONFLICT")
        {
            // Second AI review B3: the creation request is deterministic and digest-bound (values, groups, owner, parent and relationship
            // come from the verified plan), so a sealed creation fingerprint that no longer matches it means the business rows were
            // rewritten: a security failure, never a per-item data error.
            throw new ImportIntegrityException(ImportErrorCodes.CreationFingerprintMismatch, quarantine: false, ex);
        }
        catch (BusinessException ex) when (ex.ErrorCode == "NOT_FOUND" && item.Parent is not null && parentCommittedUnderImport)
        {
            // Second AI review B3: the Authority's evidence shows this import committed the parent, so a create-child path that cannot
            // find it (its row, its relationship or the importer's Edit on it) means business rows changed underneath: a security failure.
            throw new ImportIntegrityException(ImportErrorCodes.ParentMissing, quarantine: false, ex);
        }
        catch (BusinessException ex)
        {
            return await RefusedItemAsync(context, job, item, evidenceOrdinal, [new ImportIssue(CreatePathIssueCode(ex.ErrorCode))], cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
        }

        throw new UnreachableException();
    }

    /// <summary>
    /// Fourth AI review F1 (b): a per-item refusal of the create path with duplicate detection. The create path may have refused after the
    /// Authority committed the record (for example its read-back answered 403 or 404), so under the organization's import lock the item's
    /// Authority evidence is read before the outcome is written: a first content head committed under this import makes the row
    /// <c>Committed</c> and writes its ledger entry from the MAC stored at approval, in the same transaction (true); otherwise the row is a data
    /// error with the create path's code (false). Either is visible to other imports' checks before the lock is released. When the evidence
    /// cannot be read (an outage), the row is a data error, which is not a yield and so still holds its key for other imports while this import
    /// is open or unreconciled (F1 a); the job's next step, its end or the sweeper derive the commit from the evidence later. Without duplicate
    /// detection the refusal is a data error, corrected from the evidence at the job's end (third AI review minor 3).
    /// </summary>
    private async Task<bool> RefusedItemAsync(RequestContext context, ImportJob job, ImportPlannedItem item, int evidenceOrdinal, IReadOnlyList<ImportIssue> issues, CancellationToken cancellationToken)
    {
        if (!job.DuplicateDetectionEnabled || item.SourceRecordKey is not { Length: > 0 })
        {
            // Fifth AI review F1-2: an item without a source record key holds no key for other imports (it has no stored MAC), so, as at
            // CommitItemAsync, its refusal takes no organization lock and asks the Authority nothing.
            await DataErrorAsync(job, item, issues, cancellationToken).ConfigureAwait(false);
            return false;
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
        AuthorityImportItemEvidence? evidence = null;
        try
        {
            evidence = await reconciler.ItemEvidenceAsync(context, job, evidenceOrdinal, item.ItemPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
        {
            // Unreadable evidence: the data error below still holds the key for other imports (F1 a).
        }

        if (evidence is { FirstContentCommittedUnderImport: true } && evidence.FormRecordId != item.FormRecordId)
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }

        var committed = false;
        var row = await scope.FindImportJobRowAsync(job.ImportJobId, item.ItemPath, cancellationToken).ConfigureAwait(false);
        if (row is not null)
        {
            var now = clock.GetUtcNow();
            if (evidence is { FirstContentCommittedUnderImport: true } || row.RowOutcomeCode == ImportRowOutcomes.Committed)
            {
                committed = true;
                if (row.RowOutcomeCode != ImportRowOutcomes.Committed)
                {
                    row.RowOutcomeCode = ImportRowOutcomes.Committed;
                    row.RowModifiedOn = now;
                }

                if (evidence is not null)
                {
                    await ImportEvidenceReconciler.StageLedgerEntriesAsync(scope, job, [row], [evidence], now, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                row.RowOutcomeCode = ImportRowOutcomes.DataError;
                row.RowIssueCodesJson = ImportRowIssues.From(issues).Serialize();
                row.RowModifiedOn = now;
            }
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return committed;
    }

    /// <summary>
    /// A record key collision that appeared after approval, or null. AI review M1: an entry of another import for the same form and key under
    /// any retained MAC key version (<see cref="ImportErrorCodes.DuplicateDetectedAtCommit"/>); entries that were already there at approval are
    /// the ones the importer chose to import anyway (an ImportAsNew ledger group of this row), so only those are accepted, and for any other row
    /// every entry of another import is a collision. Review M2 (a), third AI review M-C: the stored MAC of another import for the same form and
    /// key, on a row that may hold a commit (not Invalid or Excluded, and not a yield; fourth AI review F1), that this import must yield to
    /// (<see cref="ImportErrorCodes.DuplicateInActiveImport"/>, or <see cref="ImportErrorCodes.DuplicateHeldByStoppedImport"/> when that
    /// import's reconciliation stopped on an integrity failure, F5; <see cref="MustYieldTo"/>): the other import may have committed the key at
    /// the Authority without having written its ledger entry yet (a crash, or a create path that refused after the commit). The yield is
    /// deterministic: a row of an import that ended without a reconciled ledger, or that the business rows show registered, committed or a
    /// data error that is not a yield, is always yielded to; a row not yet registered only when its import comes first in the total order
    /// (approval time at storage precision, then job id). The checks run under the organization's import lock (at the pre-registration check
    /// and at commit) and the yielding row's data error is written in the same transaction, so they are serialized with every other import's
    /// check, commit, refusal outcome and ledger write; the key is imported at most once.
    /// </summary>
    private async Task<string?> CollisionAsync(IBusinessScope scope, ImportJob job, ImportPlannedItem item, ImportJobRow? row, CancellationToken cancellationToken)
    {
        // Item 4: the MAC stored at approval is the one this commit's ledger entry is written from; it must be the item's own (the rows' guard
        // keeps it once set, so a missing or another value means the rows were rewritten outside the runtime role).
        if (row is not { SourceKeyMacHex: { Length: 64 } stored, DuplicateMacKeyVersion: { } storedVersion })
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }

        var macs = (await ItemMacsAsync(scope, job.TenantId, [(item.ItemPath, item.FormDefinitionId, item.SourceRecordKey!)], cancellationToken).ConfigureAwait(false))[item.ItemPath];
        if (!macs.Contains((storedVersion, stored)))
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }

        var others = (await scope.FindImportDuplicateKeysAsync(job.TenantId, item.FormDefinitionId, ImportDuplicateKeyKinds.RecordKey, macs, cancellationToken).ConfigureAwait(false))
            .Where(k => k.ImportJobId != job.ImportJobId).ToList();
        if (others.Count > 0)
        {
            var acceptedAtApproval = ImportJobHandlers.CollisionGroups(job).Any(g => g.CollisionKind == ImportCollisionKinds.Ledger && g.Choice == ImportDuplicateChoices.ImportAsNew && g.RowNumbers.Contains(item.RowNumber));
            if (!acceptedAtApproval || others.Any(k => job.ApprovedOn is not { } approvedOn || k.DuplicateKeyCreatedOn >= approvedOn))
            {
                return ImportErrorCodes.DuplicateDetectedAtCommit;
            }
        }

        var holders = (await scope.FindImportRowsHoldingLedgerMacAsync(job.TenantId, item.FormDefinitionId, macs, job.ImportJobId, cancellationToken).ConfigureAwait(false))
            .Where(h => MustYieldTo(job.ApprovedOn, job.ImportJobId, h)).ToList();
        if (holders.Count == 0)
        {
            return null;
        }

        // Fourth AI review F5: an import whose reconciliation stopped on an integrity failure keeps the key until a security administrator
        // resolves it (Phase C16); waiting for that import to finish would never help.
        return holders.Any(h => h.ReconciliationStopped) ? ImportErrorCodes.DuplicateHeldByStoppedImport : ImportErrorCodes.DuplicateInActiveImport;
    }

    /// <summary>
    /// The keyed source-key MAC of each of <paramref name="items"/> (item path, form, source record key) under every retained duplicate-ledger
    /// MAC key version of the organization, read in <paramref name="scope"/> (finding M3: every lookup checks every retained version; fourth AI
    /// review F2: the approval's yield check too). No retained version means the organization's ledger keys were removed: an integrity failure
    /// (review minor 2: fail closed rather than skip the check). A version that refuses authentication is an integrity failure with an incident.
    /// </summary>
    private async Task<Dictionary<string, List<(int MacKeyVersion, string MacHex)>>> ItemMacsAsync(IBusinessScope scope, Guid tenantId, IReadOnlyCollection<(string ItemPath, Guid FormDefinitionId, string SourceRecordKey)> items,
        CancellationToken cancellationToken)
    {
        var macKeys = await scope.GetImportDuplicateMacKeysAsync(tenantId, cancellationToken).ConfigureAwait(false);
        if (macKeys.Count == 0)
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }

        var macs = new Dictionary<string, List<(int MacKeyVersion, string MacHex)>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            macs.TryAdd(item.ItemPath, []);
        }

        foreach (var macKey in macKeys)
        {
            byte[] key;
            try
            {
                key = await cipher.UnwrapDuplicateMacKeyAsync(tenantId, macKey.MacKeyReference, macKey.WrappedMacKeyBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (ImportStagingAuthenticationException ex)
            {
                throw ImportErrorCodes.MacKeyTampered(ex); // the step or the approval stops as an integrity failure, with an incident
            }

            try
            {
                foreach (var item in items)
                {
                    macs[item.ItemPath].Add((macKey.DuplicateMacKeyVersion, ImportDigests.RecordKeyMac(key, item.FormDefinitionId, item.SourceRecordKey)));
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        return macs;
    }

    /// <summary>
    /// Third AI review M-C: whether a job approved at <paramref name="approvedOn"/> with id <paramref name="importJobId"/> must leave a source key
    /// to the other import's row <paramref name="holder"/>. Always to an import that ended without a reconciled ledger (any of its rows may hold a
    /// commit), to a row the business shows registered or committed and (fourth AI review F1) to a data error that is not a yield (the store
    /// never returns a yield): its create path may have refused after the Authority committed the record, and such a row is never committed by
    /// its import again, so yielding to it can only leave the key not imported, never imported twice. To a row not yet registered (<c>Valid</c>,
    /// <c>NotStarted</c>) of an open import only when that import comes first in the total order (approval time, then job id): the later one
    /// yields, so exactly one of two such open imports keeps the key whatever order their steps run in. The earlier import's row cannot already
    /// hold a commit of the later one: a later import yields at every check while the earlier one's row is open and not yet registered, and the
    /// approval of the earlier one yields to a later import whose approval became visible first (<see cref="YieldToLaterVisibleImportsAsync"/>).
    /// Without an approval time it yields (fail closed).
    /// </summary>
    internal static bool MustYieldTo(DateTimeOffset? approvedOn, Guid importJobId, ImportLedgerMacHolder holder)
    {
        ArgumentNullException.ThrowIfNull(holder);
        if (!holder.JobOpen || holder.RowOutcomeCode is ImportRowOutcomes.Committed or ImportRowOutcomes.RegisteredNotCommitted or ImportRowOutcomes.ChangedOutsideImport or ImportRowOutcomes.DataError)
        {
            return true;
        }

        return Precedes(holder.ApprovedOn, holder.ImportJobId, approvedOn, importJobId);
    }

    /// <summary>
    /// The total order of approved imports: approval time, then job id; a job without an approval time comes first (fail closed). Fourth AI
    /// review F3: both times are compared at storage precision (<see cref="StoredPrecision"/>), so an approval time still held in memory (100 ns
    /// ticks) and one read back from PostgreSQL (microseconds) order the same two imports the same way.
    /// </summary>
    internal static bool Precedes(DateTimeOffset? firstApprovedOn, Guid firstJobId, DateTimeOffset? secondApprovedOn, Guid secondJobId)
    {
        if (firstApprovedOn is not { } firstValue || secondApprovedOn is not { } secondValue)
        {
            return true;
        }

        var first = StoredPrecision(firstValue);
        var second = StoredPrecision(secondValue);
        return first < second || (first == second && firstJobId.CompareTo(secondJobId) < 0);
    }

    /// <summary>
    /// Fourth AI review F3: an instant truncated to PostgreSQL <c>timestamptz</c> precision (whole microseconds; Npgsql drops the sub-microsecond
    /// ticks when it writes), the precision every stored approval time has.
    /// </summary>
    internal static DateTimeOffset StoredPrecision(DateTimeOffset value) => value.AddTicks(-(value.UtcTicks % 10));

    /// <summary>
    /// Third AI review M-C, at approval under the organization's import lock: an open import that comes later in the total order but whose
    /// stored MACs were visible before this approval's (its business approval committed first, while this one was being approved at the
    /// Authority) may have checked this key before this import's rows existed and committed it; so this import yields each keyed row that such
    /// an import holds not yet registered (a per-item <c>IMPORT_DUPLICATE_IN_ACTIVE_IMPORT</c>, written now). Fourth AI review F2: the other
    /// import's MAC may be under another retained key version (a version added between the two approvals), so each keyed item's MAC is computed
    /// under every retained version, as at commit. Rows of imports that come first, or that are registered, committed, data errors or ended
    /// unreconciled, are decided at commit. Returns the number of rows yielded.
    /// </summary>
    private async Task<int> YieldToLaterVisibleImportsAsync(IBusinessScope scope, ImportJob job, DateTimeOffset approvedOn, IReadOnlyList<ImportJobRow> rows, List<ImportPlannedItem> keyedItems,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (keyedItems.Count == 0)
        {
            return 0;
        }

        var macs = await ItemMacsAsync(scope, job.TenantId, keyedItems.Select(i => (i.ItemPath, i.FormDefinitionId, i.SourceRecordKey!)).ToList(), cancellationToken).ConfigureAwait(false);
        var byPath = rows.ToDictionary(r => r.ItemPath, StringComparer.Ordinal);
        var yielded = 0;
        foreach (var form in keyedItems.GroupBy(i => i.FormDefinitionId))
        {
            var candidates = form.SelectMany(i => macs[i.ItemPath]).Distinct().ToList();
            var holders = await scope.FindImportRowsHoldingLedgerMacAsync(job.TenantId, form.Key, candidates, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            var inverted = holders.Where(h => h.JobOpen && h.RowOutcomeCode is ImportRowOutcomes.Valid or ImportRowOutcomes.NotStarted && !Precedes(h.ApprovedOn, h.ImportJobId, approvedOn, job.ImportJobId))
                .Select(h => (h.MacKeyVersion, h.MacHex)).ToHashSet();
            foreach (var item in form.Where(i => macs[i.ItemPath].Any(inverted.Contains)))
            {
                if (byPath.TryGetValue(item.ItemPath, out var row) && row.RowOutcomeCode != ImportRowOutcomes.Committed)
                {
                    MarkYielded(row, ImportErrorCodes.DuplicateInActiveImport, now);
                    yielded++;
                }
            }
        }

        return yielded;
    }

    /// <summary>
    /// Third AI review M-C: the yielding row's data error, written in <paramref name="scope"/> (the transaction that holds the organization's import
    /// lock and made the check) and committed with it, so the lock is released only once the yield is visible. Fourth AI review F6: only that
    /// row is loaded (by job and item path).
    /// </summary>
    private async Task YieldRowAsync(IBusinessScope scope, ImportJob job, string itemPath, string code, CancellationToken cancellationToken)
    {
        if (await scope.FindImportJobRowAsync(job.ImportJobId, itemPath, cancellationToken).ConfigureAwait(false) is { } row)
        {
            MarkYielded(row, code, clock.GetUtcNow());
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void MarkYielded(ImportJobRow row, string code, DateTimeOffset now)
    {
        if (row.RowOutcomeCode == ImportRowOutcomes.Committed)
        {
            return;
        }

        row.RowOutcomeCode = ImportRowOutcomes.DataError;
        row.RowIssueCodesJson = ImportRowIssues.From([new ImportIssue(code)]).Serialize();
        row.RowModifiedOn = now;
    }

    // ------------------------------------------------------------------ documents (§3.8)

    private enum VersionOutcome
    {
        Committed,
        Waiting,
        ChainStopped,
    }

    /// <summary>
    /// §3.8 (AI review M2, M3, M7): the item's documents, attachment by attachment, versions strictly in order, through the existing upload
    /// sessions under the importer's context with seed-derived deterministic Begin and Commit keys. Where each document stands comes from the
    /// <b>Authority's evidence head</b> (one leaf per attachment with its committed version): a document resumes at its committed version + 1
    /// and is never added twice. Business upload sessions only name the attachment a deterministic key produced; any disagreement with the
    /// evidence (a committed session the head does not hold, a head leaf no session of this import accounts for, a session of another record,
    /// field, attachment or version) is an integrity failure, so a deleted or rewritten upload_sessions row can neither duplicate nor misdirect
    /// a version. Settled documents cost no call; CheckImport precedes every new Begin and every Commit only.
    /// </summary>
    private async Task<(bool Waiting, long Bytes)> DocumentsAsync(RequestContext context, ImportJob job, string session, ImportPlannedItem item, AuthorityImportItemEvidence evidence, ImportJobRow row, byte[] seed,
        string approvedItemSetDigestHex, ImportStepLease lease, CancellationToken cancellationToken)
    {
        var issues = ImportRowIssues.Parse(row.RowIssueCodesJson);
        var head = evidence.AttachmentVersions.GroupBy(a => a.AttachmentVersionItemId).ToDictionary(g => g.Key, g => g.Max(a => a.AttachmentVersionNumber));
        if (issues.DocumentsSettled && row.CommittedDocumentVersionCount == head.Values.Sum())
        {
            return (false, 0);
        }

        var rejected = (issues.RejectedAttachmentOrdinals ?? []).ToHashSet();
        var stopped = (issues.StoppedAttachmentOrdinals ?? []).ToHashSet();
        var mapped = new Dictionary<Guid, int>();
        long bytes = 0;
        foreach (var attachment in item.Documents.GroupBy(d => d.AttachmentOrdinal).OrderBy(g => g.Key))
        {
            var versions = attachment.OrderBy(d => d.VersionNumber).ToList();
            var ordinal = attachment.Key;

            // The attachment this import's version-1 key produced (business hint), accepted only when the Authority's head holds it.
            var (first, _) = await FindSessionAsync(context, seed, job, item, versions[0], cancellationToken).ConfigureAwait(false);
            Guid? attachmentId = null;
            if (first is not null)
            {
                RequireSessionOf(first, item, versions[0]);
                if (first.FileAttachmentId is { } produced && head.ContainsKey(produced))
                {
                    if (!mapped.TryAdd(produced, ordinal))
                    {
                        throw EvidenceMismatch();
                    }

                    attachmentId = produced;
                }
                else if (first.SessionState == UploadSessionStates.Committed)
                {
                    throw EvidenceMismatch(); // committed by business record, absent from the Authority's head
                }
            }

            if (rejected.Contains(ordinal) || stopped.Contains(ordinal))
            {
                continue;
            }

            var committedVersion = attachmentId is { } known ? head[known] : 0;
            if (committedVersion > versions.Count)
            {
                throw EvidenceMismatch();
            }

            if (committedVersion == 0 && head.Keys.Any(k => !mapped.ContainsKey(k)))
            {
                // A new document is started only when every attachment the head holds is accounted for by an earlier document of this item.
                throw EvidenceMismatch();
            }

            for (var next = committedVersion + 1; next <= versions.Count; next++)
            {
                var (outcome, produced, sent) = await VersionAsync(context, job, session, item, versions[next - 1], attachmentId, head, mapped, seed, approvedItemSetDigestHex, lease, cancellationToken).ConfigureAwait(false);
                bytes += sent;
                if (outcome == VersionOutcome.Waiting)
                {
                    return (true, bytes);
                }

                if (outcome == VersionOutcome.ChainStopped)
                {
                    break;
                }

                attachmentId = produced;
                mapped[produced] = ordinal;
                head[produced] = next;
            }
        }

        if (head.Keys.Any(k => !mapped.ContainsKey(k)))
        {
            throw EvidenceMismatch(); // the head holds an attachment no document of this import produced
        }

        var total = head.Values.Sum();
        await UpdateRowAsync(job.ImportJobId, item.ItemPath, r =>
        {
            r.CommittedDocumentVersionCount = total;
            r.RowIssueCodesJson = (ImportRowIssues.Parse(r.RowIssueCodesJson) with { DocumentsSettled = true }).Serialize();
        }, cancellationToken).ConfigureAwait(false);
        return (false, bytes);
    }

    /// <summary>One document version: Begin (or the session its deterministic key already opened), the bytes, the Worker, the commit.</summary>
    private async Task<(VersionOutcome Outcome, Guid Attachment, long Bytes)> VersionAsync(RequestContext context, ImportJob job, string session, ImportPlannedItem item, ImportPlannedDocument version, Guid? attachmentId,
        Dictionary<Guid, int> head, Dictionary<Guid, int> mapped, byte[] seed, string approvedItemSetDigestHex, ImportStepLease lease, CancellationToken cancellationToken)
    {
        if (version.VersionNumber > 1 && attachmentId is null)
        {
            throw EvidenceMismatch();
        }

        var (upload, attempt) = await FindSessionAsync(context, seed, job, item, version, cancellationToken).ConfigureAwait(false);
        if (attempt > MaximumDocumentAttempts)
        {
            throw await DocumentFailureAsync(context, job, cancellationToken).ConfigureAwait(false);
        }

        var key = ImportDigests.DocumentKey(seed, job.ImportJobId, item.ItemPath, version.AttachmentOrdinal, version.VersionNumber, attempt);
        long bytes = 0;
        if (upload is null)
        {
            await CheckAsync(context, job, session, [item.ItemPath], cancellationToken).ConfigureAwait(false);
            try
            {
                // BL-DOCSEC-01 DS-1 (§11.1): every version's intent is an Import intent under the live import authorization and its approved
                // item-set digest. The Authority checks the approved manifest lists these bytes: as version 1 for a first version; for a later
                // version, as the next version of the document whose current accepted version an import intent of the same authorization
                // produced. The Authority refuses the Commit if the processed bytes differ. The document's manifest ordinal binds every version
                // of one attachment to the same approved document (a first version claims it once).
                var binding = new ServerDocumentContentBinding(version.Sha256Hex,
                    new DocumentImportBinding(job.AuthorityImportAuthorizationId ?? throw EvidenceMismatch(), approvedItemSetDigestHex, version.Sha256Hex, version.AttachmentOrdinal));
                upload = await documents.BeginAsync(context, new BeginUploadRequest(item.FormRecordId, version.FileFieldDefinitionId, version.FileName, version.DeclaredContentType, version.ByteLength,
                    version.VersionNumber == 1 ? null : attachmentId, item.FormVersionId), key, binding, cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessException ex) when (ex.HttpStatusCode == 423)
            {
                // Second AI review B1: Begin reads the record through the verified reader; a 423 is that integrity verification failing (it
                // recorded its incident), never a per-document refusal: the job stops, nothing further is imported.
                await IntegrityRefusalAsync(context, job, ex).ConfigureAwait(false);
                throw;
            }
            catch (BusinessException ex) when (ex.HttpStatusCode is >= 400 and < 500 && ex.HttpStatusCode is not (401 or 423))
            {
                // The existing Begin checks refused this version for this record (no longer editable, the Edit check, a policy, MaxFiles):
                // the document's chain stops with that code (AI review M6).
                await StoppedDocumentAsync(job, item, version.AttachmentOrdinal, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
                return (VersionOutcome.ChainStopped, Guid.Empty, 0);
            }
            catch (BusinessException ex) when (ex.HttpStatusCode >= 500)
            {
                throw await PauseAsync(context, job, CodeOf(ex.ErrorCode), cancellationToken).ConfigureAwait(false);
            }
        }

        RequireSessionOf(upload, item, version);
        try
        {
            if (upload.SessionState == UploadSessionStates.Open)
            {
                bytes = await StreamAsync(context, job, upload, version, lease, cancellationToken).ConfigureAwait(false);
                upload = await documents.CompleteAsync(context, upload.UploadSessionId, cancellationToken).ConfigureAwait(false);
            }

            switch (upload.SessionState)
            {
                case UploadSessionStates.Completed or UploadSessionStates.Processing:
                    return (VersionOutcome.Waiting, Guid.Empty, bytes); // the Worker scans and encrypts; the next step continues

                case UploadSessionStates.Processed:
                    {
                        // The processed version must be exactly this document's next version (a rewritten session is never committed).
                        var produced = upload.FileAttachmentId ?? throw EvidenceMismatch();
                        if (upload.VersionNumber != version.VersionNumber || (version.VersionNumber == 1 ? head.ContainsKey(produced) || mapped.ContainsKey(produced) : produced != attachmentId))
                        {
                            throw EvidenceMismatch();
                        }

                        await CheckAsync(context, job, session, [item.ItemPath], cancellationToken).ConfigureAwait(false);
                        upload = await documents.CommitAsync(context, upload.UploadSessionId, key, cancellationToken).ConfigureAwait(false);
                        if (upload.FileAttachmentId != produced)
                        {
                            throw EvidenceMismatch();
                        }

                        return (VersionOutcome.Committed, produced, bytes);
                    }

                case UploadSessionStates.Committed:
                    // Committed by business record, but the Authority's head (read at the start of this step) does not hold this version.
                    throw EvidenceMismatch();

                case UploadSessionStates.Rejected:
                    // Malware or a type the content sniffing refused: never visible; the later versions of this document are not imported.
                    await RejectedDocumentAsync(context, job, item, version.AttachmentOrdinal, cancellationToken).ConfigureAwait(false);
                    return (VersionOutcome.ChainStopped, Guid.Empty, bytes);

                default:
                    // Failed (a permanent processing error after the Worker's retries) or Cancelled: never a partial success (§3.8); the job
                    // fails and the report comes from the Authority evidence.
                    throw await DocumentFailureAsync(context, job, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (BusinessException ex) when (ex.HttpStatusCode == 423 && !IsJobStop(ex))
        {
            // Second AI review B1: a chunk, Complete or Commit refused by an integrity verification (Commit reads the record again through the
            // verified reader): the job stops Failed here rather than escaping the step and staying Processing until it expires.
            await IntegrityRefusalAsync(context, job, ex).ConfigureAwait(false);
            throw;
        }
        catch (BusinessException ex) when (ex.ErrorCode is "UPLOAD_SESSION_NOT_OPEN" or "UPLOAD_SESSION_EXPIRED" or "UPLOAD_NOT_PROCESSED")
        {
            // The session moved on meanwhile (the Worker, or the document sweeper expiring it): the next step reads its state again and, for
            // an expired session, begins the version again under the next attempt's key.
            return (VersionOutcome.Waiting, Guid.Empty, bytes);
        }
        catch (BusinessException ex) when (ex.HttpStatusCode is >= 400 and < 500 && ex.HttpStatusCode is not (401 or 423) && ex.ErrorCode is not (ImportErrorCodes.StepConflict or "INTEGRITY_VERIFICATION_FAILED") && !IsJobStop(ex))
        {
            // The existing upload path refused this version for this record (no longer editable, a version accepted meanwhile, a policy):
            // the document's chain stops with that code; the record stays committed without it (AI review M6).
            await StoppedDocumentAsync(job, item, version.AttachmentOrdinal, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
            return (VersionOutcome.ChainStopped, Guid.Empty, bytes);
        }
        catch (BusinessException ex) when (ex.HttpStatusCode >= 500 && !IsJobStop(ex))
        {
            throw await PauseAsync(context, job, CodeOf(ex.ErrorCode), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The session a deterministic key opened for this version: the first attempt whose session has not expired (an expired session is begun
    /// again under the next attempt's key, AI review M7), or null with the attempt number to begin under.
    /// </summary>
    private async Task<(UploadSessionResponse? Session, int Attempt)> FindSessionAsync(RequestContext context, byte[] seed, ImportJob job, ImportPlannedItem item, ImportPlannedDocument version, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt <= MaximumDocumentAttempts; attempt++)
        {
            var found = await documents.FindAsync(context, ImportDigests.DocumentKey(seed, job.ImportJobId, item.ItemPath, version.AttachmentOrdinal, version.VersionNumber, attempt), cancellationToken).ConfigureAwait(false);
            var expired = found is not null && (found.SessionState == UploadSessionStates.Expired || (found.SessionState == UploadSessionStates.Open && found.SessionExpiresOn <= clock.GetUtcNow()));
            if (!expired)
            {
                return (found, attempt);
            }
        }

        return (null, MaximumDocumentAttempts + 1);
    }

    /// <summary>A session found under one of this item's keys must be of this record, field and size (a rewritten row is never used).</summary>
    private static void RequireSessionOf(UploadSessionResponse upload, ImportPlannedItem item, ImportPlannedDocument version)
    {
        if (upload.FormRecordId != item.FormRecordId || upload.FieldDefinitionId != version.FileFieldDefinitionId || upload.DeclaredSizeBytes != version.ByteLength)
        {
            throw EvidenceMismatch();
        }
    }

    /// <summary>
    /// §3.8 step 1 and §3.10 (AI review M5): two bounded passes over the archive entry, one upload chunk held at a time. The first verifies the
    /// bytes against the signed manifest's SHA-256 before any chunk reaches the document pipeline; the second sends the chunks the session does
    /// not hold yet and hashes every chunk again, so the upload is completed only when the bytes sent are the verified ones.
    /// </summary>
    private async Task<long> StreamAsync(RequestContext context, ImportJob job, UploadSessionResponse upload, ImportPlannedDocument version, ImportStepLease lease, CancellationToken cancellationToken)
    {
        List<ImportJobPart> parts;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = (await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).ToList();
        }

        // Second AI review B5: the window size is the upload pipeline's fixed chunk size, never the business upload_sessions row's value (a
        // rewritten row would otherwise choose the allocation); any other value is an evidence mismatch and the job fails closed.
        if (upload.ChunkSizeBytes != IImportDocumentWriter.ChunkSizeBytes)
        {
            throw EvidenceMismatch();
        }

        var source = sources.Open(job, parts);
        await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
        if (!await ImportDocumentTransfer.MatchesAsync(source, version.DataOffset, version.ByteLength, version.Sha256Hex, IImportDocumentWriter.ChunkSizeBytes, cancellationToken).ConfigureAwait(false))
        {
            throw new ImportIntegrityException(ImportErrorCodes.DocumentTampered, quarantine: false);
        }

        var sent = await ImportDocumentTransfer.SendAsync(source, version.DataOffset, version.ByteLength, IImportDocumentWriter.ChunkSizeBytes, upload.ReceivedChunkIndexes.ToHashSet(),
            async (index, window) =>
            {
                // The plaintext copy handed to the pipeline is zeroed after the call (the window itself is zeroed by the transfer).
                var copy = window.ToArray();
                try
                {
                    using var content = new MemoryStream(copy, writable: false);
                    await documents.AcceptChunkAsync(context, upload.UploadSessionId, index, content, copy.Length, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(copy);
                }
            },
            () => lease.HeartbeatAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!string.Equals(sent, version.Sha256Hex, StringComparison.Ordinal))
        {
            throw new ImportIntegrityException(ImportErrorCodes.DocumentTampered, quarantine: false);
        }

        return version.ByteLength;
    }

    private async Task RejectedDocumentAsync(RequestContext context, ImportJob job, ImportPlannedItem item, int ordinal, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var row = (await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Single(r => r.ItemPath == item.ItemPath);
        var issues = ImportRowIssues.Parse(row.RowIssueCodesJson);
        if ((issues.RejectedAttachmentOrdinals ?? []).Contains(ordinal))
        {
            return;
        }

        row.RowIssueCodesJson = (issues with
        {
            Codes = issues.Codes.Union(["DocumentRejected", "DocumentChainStopped"], StringComparer.Ordinal).ToList(),
            RejectedAttachmentOrdinals = (issues.RejectedAttachmentOrdinals ?? []).Append(ordinal).Order().ToList(),
            DocumentsSettled = false,
        }).Serialize();
        row.RowModifiedOn = clock.GetUtcNow();
        reconciler.Record(scope, context, job, AuditActions.ImportDocumentRejected, "an imported document version was rejected and is never visible",
            new { importJobId = job.ImportJobId, formRecordId = item.FormRecordId, reasonCode = "DOCUMENT_REJECTED" }, "Denied");
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A document chain stopped by a refusal of the existing upload path (AI review M6): reported with that code, never visible.</summary>
    private async Task StoppedDocumentAsync(ImportJob job, ImportPlannedItem item, int ordinal, string code, CancellationToken cancellationToken) =>
        await UpdateRowAsync(job.ImportJobId, item.ItemPath, r =>
        {
            var issues = ImportRowIssues.Parse(r.RowIssueCodesJson);
            r.RowIssueCodesJson = (issues with
            {
                Codes = issues.Codes.Union(["DocumentChainStopped", CodeOf(code)], StringComparer.Ordinal).ToList(),
                StoppedAttachmentOrdinals = (issues.StoppedAttachmentOrdinals ?? []).Append(ordinal).Distinct().Order().ToList(),
                DocumentsSettled = false,
            }).Serialize();
        }, cancellationToken).ConfigureAwait(false);

    private async Task<Exception> DocumentFailureAsync(RequestContext context, ImportJob job, CancellationToken cancellationToken)
    {
        await StopAsync(context, job, ImportJobStates.Failed, ImportErrorCodes.DocumentProcessingFailed, cancellationToken).ConfigureAwait(false);
        return new BusinessException(ImportErrorCodes.DocumentProcessingFailed, 409, "a document of the import could not be processed; the import stopped and reports what was committed");
    }

    private static ImportIntegrityException EvidenceMismatch() => new(ImportErrorCodes.DocumentEvidenceMismatch, quarantine: false);

    /// <summary>
    /// A 423 of the existing create or upload path: its own integrity verification failed and it recorded its incident (VerifiedRecordReader).
    /// The job stops Failed with that code; the caller rethrows (second AI review B1).
    /// </summary>
    private async Task IntegrityRefusalAsync(RequestContext context, ImportJob job, BusinessException ex) =>
        _ = await StopAsync(context, job, ImportJobStates.Failed, CodeOf(ex.ErrorCode), CancellationToken.None).ConfigureAwait(false);

    /// <summary>Exceptions a job stop or pause already produced (they pass through the per-version refusal handling unchanged).</summary>
    private static bool IsJobStop(BusinessException ex) => ex.ErrorCode is ImportErrorCodes.DocumentProcessingFailed or AuthorityImportErrorCodes.ResumeRequired or AuthorityImportErrorCodes.SessionInvalid
        or AuthorityImportErrorCodes.FormVersionChanged or AuthorityImportErrorCodes.AuthorizationRevoked or AuthorityImportErrorCodes.Expired or AuthorityImportErrorCodes.PermissionRequired
        or AuthorityImportErrorCodes.OwnerNotAvailable or AuthorityImportErrorCodes.AuthorizationNotAvailable || ImportErrorCodes.IsRetryable(ex.ErrorCode);

    /// <summary>A code as the job and report columns hold them (upper-case letters, digits and underscores); anything else is reported generically.</summary>
    private static string CodeOf(string? code) =>
        code is { Length: > 0 and <= 64 } && code.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_') ? code : ImportErrorCodes.ItemRefused;

    /// <summary>
    /// Fifth AI review F1-3: the issue code of a create path's refusal (<see cref="CodeOf"/>), except that a duplicate yield code
    /// (<see cref="ImportErrorCodes.DuplicateYieldCodes"/>) becomes <see cref="ImportErrorCodes.ItemRefused"/>: only the import's own yield
    /// writes those codes, so a row whose create path refused (possibly after the Authority committed) can never pose as a yield and stop
    /// holding its key for other imports.
    /// </summary>
    internal static string CreatePathIssueCode(string? code) => CodeOf(code) is var known && ImportErrorCodes.DuplicateYieldCodes.Contains(known) ? ImportErrorCodes.ItemRefused : known;

    private static string RetryableCode(string? code) => CodeOf(code) is var known && known != ImportErrorCodes.ItemRefused ? known : ImportErrorCodes.StorageUnavailable;

    /// <summary>The approval's ledger MACs (item 4): the key version, the MAC of every approved keyed item by item path, and the source digest.</summary>
    private sealed record LedgerMacs(int KeyVersion, IReadOnlyDictionary<string, string> Items, string? SourceDigestHex);

    /// <summary>
    /// Owner decision 2026-11-29 (item 4): at approval, under the organization's current duplicate-ledger MAC key (version 1 is created here if
    /// the organization has none yet, as the first commit used to), the keyed source-key MAC of every approved item that carries a source record
    /// key and, when the dry run computed none, the keyed digest of the source. Nothing is written to the ledger itself; the key row is
    /// insert-only and needed by the first commit anyway.
    /// </summary>
    private async Task<LedgerMacs> ApprovalLedgerMacsAsync(ImportJob job, ImportPlanResult plan, CancellationToken cancellationToken)
    {
        var approved = plan.ApprovedItems.Select(i => i.ItemPath).ToHashSet(StringComparer.Ordinal);
        ImportDuplicateMacKey current;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
            bool created;
            (current, created) = await CurrentMacKeyAsync(scope, job, cancellationToken).ConfigureAwait(false);
            if (created)
            {
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        byte[] key;
        try
        {
            key = await cipher.UnwrapDuplicateMacKeyAsync(job.TenantId, current.MacKeyReference, current.WrappedMacKeyBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (ImportStagingAuthenticationException ex)
        {
            throw ImportErrorCodes.MacKeyTampered(ex);
        }

        try
        {
            var items = plan.Plan.Items.Where(i => approved.Contains(i.ItemPath) && i.SourceRecordKey is { Length: > 0 })
                .ToDictionary(i => i.ItemPath, i => ImportDigests.RecordKeyMac(key, i.FormDefinitionId, i.SourceRecordKey!), StringComparer.Ordinal);
            var source = job.SourceKeyedDigestHex is null
                ? await planning.SourceDigestAsync(job, await PartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false), key, cancellationToken).ConfigureAwait(false)
                : null;
            return new LedgerMacs(current.DuplicateMacKeyVersion, items, source);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>The organization's current (highest) duplicate-ledger MAC key version, creating version 1 (random 256 bits, wrapped) when there is none.</summary>
    private async Task<(ImportDuplicateMacKey Key, bool Created)> CurrentMacKeyAsync(IBusinessScope scope, ImportJob job, CancellationToken cancellationToken)
    {
        var keys = await scope.GetImportDuplicateMacKeysAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
        if (keys.Count > 0)
        {
            return (keys.OrderByDescending(k => k.DuplicateMacKeyVersion).First(), false);
        }

        var macKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            var wrapped = await cipher.WrapDuplicateMacKeyAsync(job.TenantId, macKey, cancellationToken).ConfigureAwait(false);
            var current = new ImportDuplicateMacKey
            {
                ImportDuplicateMacKeyId = Guid.CreateVersion7(), TenantId = job.TenantId, DuplicateMacKeyVersion = 1, WrappedMacKeyBytes = wrapped.WrappedKeyBytes, MacKeyReference = wrapped.KeyReference,
                MacKeyCreatedOn = clock.GetUtcNow(),
            };
            if (await scope.TryAddImportDuplicateMacKeyAsync(current, cancellationToken).ConfigureAwait(false))
            {
                return (current, true);
            }

            return ((await scope.GetImportDuplicateMacKeysAsync(job.TenantId, cancellationToken).ConfigureAwait(false)).OrderByDescending(k => k.DuplicateMacKeyVersion).First(), false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(macKey);
        }
    }

    private async Task<List<ImportJobPart>> PartsAsync(Guid importJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return await scope.GetImportJobPartsAsync(importJobId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 4; second AI review B2): <c>records.CreateAsync</c> commits at the Authority before the ledger entry is
    /// written, so a crash or a failure in between leaves a committed record without one. Every step, before it commits anything, writes under the
    /// organization's import lock the entry of every record the Authority's evidence shows committed by this import, from the MAC stored on its
    /// row at approval (<see cref="ImportEvidenceReconciler.StageLedgerEntriesAsync"/>). It needs no MAC key and no source; the job's end, a
    /// cancellation, a stop and the sweeper do the same.
    /// </summary>
    private async Task BackfillLedgerAsync(ImportJob job, IReadOnlyCollection<AuthorityImportItemEvidence> evidence, CancellationToken cancellationToken)
    {
        if (!job.DuplicateDetectionEnabled || !evidence.Any(e => e.FirstContentCommittedUnderImport))
        {
            return;
        }

        var rows = await RowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
        if (!ImportEvidenceReconciler.LedgerEvidenceIntact(job, rows))
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
        if (await ImportEvidenceReconciler.StageLedgerEntriesAsync(scope, job, rows, evidence, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false) > 0)
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Item 4: every approved item that carries a source record key has its keyed MAC stored on its row at approval, and the job its keyed source
    /// digest (the guard triggers keep both once set), and exactly the number of rows frozen with the approval hold one (review minor 1). A
    /// missing or extra one means rows were rewritten outside the runtime role: the job stops (integrity failure) instead of committing a record
    /// whose duplicate-prevention evidence could not be preserved.
    /// </summary>
    private static void RequireLedgerMacs(ImportJob job, IEnumerable<ImportPlannedItem> items, IReadOnlyList<ImportJobRow> rows)
    {
        if (!job.DuplicateDetectionEnabled)
        {
            return;
        }

        var stored = rows.Where(r => r.SourceKeyMacHex is { Length: 64 } && r.DuplicateMacKeyVersion is >= 1).Select(r => r.ItemPath).ToHashSet(StringComparer.Ordinal);
        if (!ImportEvidenceReconciler.LedgerEvidenceIntact(job, rows) || items.Any(i => i.SourceRecordKey is { Length: > 0 } && !stored.Contains(i.ItemPath)))
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }
    }

    /// <summary>
    /// §3.9: the ledger is written only on commit, from the MAC stored on the item's row at approval and the job's stored source digest (item 4),
    /// in <paramref name="guard"/> (which holds the organization's import lock) or a scope of its own under that lock. No MAC key is needed
    /// after a commit. An item without a source record key (no row MAC; <paramref name="row"/> null) still writes the source digest entry at its
    /// commit (review minor 3). The entry's evidence is this commit's success (the derived record id the create path just committed), not a
    /// fresh <c>GetImportEvidence</c> read; the later backfills use the Authority's evidence.
    /// </summary>
    private async Task LedgerAsync(ImportJob job, ImportPlannedItem item, ImportJobRow? row, IBusinessScope? guard, CancellationToken cancellationToken)
    {
        if (!job.DuplicateDetectionEnabled)
        {
            return;
        }

        IBusinessScope? owned = null;
        var scope = guard ?? (owned = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false));
        try
        {
            if (guard is null)
            {
                await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
            }

            var committed = new AuthorityImportItemEvidence(row?.ItemOrdinal ?? item.Ordinal, item.RowNumber, item.ItemPath, item.FormRecordId, true, null, 1, null, true, null, false, [], item.Documents.Count);
            await ImportEvidenceReconciler.StageLedgerEntriesAsync(scope, job, row is null ? [] : [row], [committed], clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (owned is not null)
            {
                await owned.DisposeAsync().ConfigureAwait(false);
            }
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

    /// <summary>
    /// A retryable pause (outage, session to rebind): Processing/Approved → Paused; after 5 in a row the job fails. C-221: an Authority that is
    /// converging (<c>AUTHORITY_NOT_READY</c>: its organization gate is closed until the projection catches up after a security command, or its
    /// state moved during the check — the normal condition while another import of the organization registers a batch) pauses but never fails
    /// the job, as a session to rebind does not; nothing is committed while it lasts, and the approval's expiry bounds it.
    /// </summary>
    /// <remarks>C-221 re-review M-2: a converging Authority answered, so it ends a run of outages (the count restarts at 0) instead of adding to
    /// it; only consecutive outages fail a job. <paramref name="failNow"/>: the job can never progress (registration attempts exhausted).</remarks>
    private async Task<Exception> PauseAsync(RequestContext context, ImportJob job, string code, CancellationToken cancellationToken, int status = 503, string? detail = null, bool failNow = false)
    {
        var failed = false;
        await using (var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false))
        {
            var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, job.ImportJobId, CancellationToken.None).ConfigureAwait(false);
            if (tracked is not null && !ImportJobStates.IsTerminal(tracked.ImportJobState))
            {
                tracked.LastErrorCode = code;
                tracked.ConsecutiveFailureCount = code is AuthorityNotReady ? 0 : tracked.ConsecutiveFailureCount + 1;
                failed = failNow || (tracked.ConsecutiveFailureCount >= options.MaximumConsecutiveFailures
                    && code is not (AuthorityImportErrorCodes.ResumeRequired or AuthorityImportErrorCodes.SessionInvalid or AuthorityNotReady));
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
            return await StopAsync(context, job, ImportJobStates.Failed, code, CancellationToken.None).ConfigureAwait(false) switch
            {
                StopOutcome.Completed => new ImportCompletedByRevocationException(),
                StopOutcome.Deferred => new BusinessException(code, 503, "the import paused; it resumes from the last committed item when the service is available"),
                _ => new BusinessException(code, 409, "the import failed after repeated outages"),
            };
        }

        _ = cancellationToken;
        return new BusinessException(code, status, detail ?? "the import paused; it resumes from the last committed item when the service is available");
    }

    /// <summary>A final stop (Failed, Stale, Quarantined): the Authority revokes, and the evidence-derived report is written.</summary>
    /// <remarks>
    /// Third AI review minor 4: when the evidence read itself fails an integrity verification (the Authority's evidence is not the job's), that is
    /// not an outage: the incident is recorded and the job's evidence reconciliation is marked stopped with its end, so its provisional outcomes
    /// are shown as not correctable automatically and the sweeper does not retry it every sweep.
    /// </remarks>
    private async Task<StopOutcome> StopAsync(RequestContext context, ImportJob job, string to, string code, CancellationToken cancellationToken)
    {
        // Fifth AI review F1-4 follow-up: the stop is not blocked by a revocation that fails, but then the evidence read below is not final (the
        // authorization may still admit a late first commit), so the job ends without its ledger or outcomes marked reconciled and stays a holder
        // of its keys until the sweeper has confirmed the revocation and read the evidence again.
        List<AuthorityImportItemEvidence> evidence = [];
        ImportIntegrityException? integrity = null;
        var revoked = false;
        var revokedByCompletion = false;
        try
        {
            (revoked, revokedByCompletion) = await RevokeQuietlyAsync(context, job, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ImportIntegrityException ex)
        {
            // Sixth AI review M1: the Authority answered the revocation by job with another authorization than the bound one: it revoked the
            // job's own, so the revocation is confirmed (seventh AI review F1: only an answer counts, never a refusal), the binding is not.
            revoked = true;
            integrity = ex;
        }

        if (integrity is null && job.AuthorityImportAuthorizationId is not null)
        {
            try
            {
                evidence = await reconciler.EvidenceAsync(context, job, CancellationToken.None).ConfigureAwait(false);
            }
            catch (ImportIntegrityException ex)
            {
                integrity = ex;
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
            {
                evidence = [];
            }
        }

        var evidenceIntegrityFailed = integrity is not null;
        if (integrity is not null)
        {
            evidence = [];
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, null, "ImportExecution", integrity.ReasonCode), CancellationToken.None).ConfigureAwait(false);
        }

        // Seventh AI review F5: the job's own completing step had already revoked the authorization (its answer was lost) and the job then failed
        // on outages or met the revocation: every record it decided on is committed, so it ends as completed instead. Eighth AI review 1: this
        // is decided after the evidence read and only without an integrity failure (of the revocation's answer or of the evidence); otherwise
        // the job fails, since its outcomes would come from BusinessDb rows only and its reconciliation is stopped.
        // Final AI review F1: and only with the complete evidence: after an evidence outage the outcomes would come from BusinessDb rows only
        // (a rewritten NotStarted row would read as committed), so the stop is deferred instead: the job pauses (its authorization is already
        // revoked, nothing more can be committed), and the next step's completion recognition reads the evidence again.
        string? reason = code;
        if (revokedByCompletion && integrity is null && to == ImportJobStates.Failed && (ImportErrorCodes.IsRetryable(code) || code == AuthorityImportErrorCodes.AuthorizationRevoked))
        {
            // C-221 (delta review m1): deferred only when the evidence could not be read (an outage); evidence that was read but is incomplete
            // ends the job with provisional outcomes, never Completed (FinalizeAsync's central guard), instead of deferring it on every step.
            if (evidence is not ImportEvidenceItems)
            {
                await DeferStopAsync(context, job.ImportJobId).ConfigureAwait(false);
                return StopOutcome.Deferred;
            }

            to = ImportJobStates.Completed;
            reason = null;
        }

        await reconciler.FinalizeAsync(context, job.ImportJobId, job.TenantId, job.RequestedByUserId, evidence, to, reason, CancellationToken.None, evidenceIntegrityFailed: evidenceIntegrityFailed,
            revocationConfirmed: revoked).ConfigureAwait(false);
        _ = cancellationToken;
        return to == ImportJobStates.Completed ? StopOutcome.Completed : StopOutcome.Stopped;
    }

    /// <summary>Final AI review F1: a deferred stop pauses the job (an outage), so it is neither ended nor left looking active.</summary>
    private async Task DeferStopAsync(RequestContext context, Guid importJobId)
    {
        await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
        var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, CancellationToken.None).ConfigureAwait(false);
        if (tracked is null || ImportJobStates.IsTerminal(tracked.ImportJobState))
        {
            return;
        }

        tracked.LastErrorCode = ImportErrorCodes.AuthorityUnavailable;
        if (tracked.ImportJobState != ImportJobStates.Paused && ImportJobStates.CanTransition(tracked.ImportJobState, ImportJobStates.Paused))
        {
            ImportJobLifecycle.Move(tracked, ImportJobStates.Paused, clock.GetUtcNow(), ImportErrorCodes.AuthorityUnavailable);
            reconciler.Record(scope, context, tracked, AuditActions.ImportPaused, "import processing paused (retryable)", new { importJobId, reasonCode = ImportErrorCodes.AuthorityUnavailable });
        }
        else
        {
            ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
        }

        await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Fifth AI review F1-4: the revocation that precedes the evidence a completed job ends with. Unlike <see cref="RevokeQuietlyAsync"/> it is
    /// not best effort: an outage pauses the job, and an Authority refusal is handled as every other Authority refusal of the import
    /// (<see cref="CheckRefusedAsync"/>). An authorization already revoked is acknowledged by the Authority as such.
    /// <para>
    /// Sixth AI review m1: it is sent with <see cref="CancellationToken.None"/> (a cancelled request must not abandon a revocation the Authority
    /// may already have committed), by job (M1; the answer must be of the bound authorization), with the completion's own reason
    /// <see cref="ImportRevocations.Completed"/>. An outage, or a lost answer, pauses the job with the revocation's outcome unknown: the
    /// authorization may be live or already revoked. The next step either revokes again (idempotent) and completes the job, or meets
    /// <c>IMPORT_AUTHORIZATION_REVOKED</c> at its CheckImport and then, from the Authority-held revocation reason, completes the job instead of
    /// failing it (<see cref="CompletedRevocationAsync"/>).
    /// </para>
    /// </summary>
    private async Task RevokeForCompletionAsync(RequestContext context, ImportJob job, CancellationToken cancellationToken)
    {
        AuthorityImportRevocation revocation;
        try
        {
            revocation = await imports.RevokeAsync(context.ToDelegatedUser(), ImportRevocations.ForJob(context.OrganizationId, job, ImportRevocations.Completed), CancellationToken.None).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            // Seventh AI review F1: every refusal, including IMPORT_AUTHORIZATION_NOT_AVAILABLE and 403 ACTOR_NOT_BOUND, is handled as every
            // other Authority refusal of the import (never as an integrity failure of the binding from a user's call).
            throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
        }

        ImportRevocations.RequireOwn(job, revocation, job.AuthorityImportAuthorizationId);
    }

    /// <summary>
    /// Sixth AI review m1: a step met <c>IMPORT_AUTHORIZATION_REVOKED</c>. When the Authority-held revocation reason (its evidence, read as the
    /// user; never a business value) is the completion's own (<see cref="ImportRevocations.Completed"/>), the job's completing step revoked
    /// and then lost the answer or its terminal transaction: every record that step decided on is committed, so the job ends from that evidence
    /// as completed (or partially completed), with the revocation confirmed, instead of failing with "approval withdrawn". True when it did.
    /// An evidence outage propagates to <see cref="CheckRefusedAsync"/>, which pauses the step (seventh AI review F4); evidence of another
    /// authorization is an integrity failure.
    /// </summary>
    private async Task<bool> CompletedRevocationAsync(RequestContext context, ImportJob job)
    {
        if (job.AuthorityImportAuthorizationId is null)
        {
            return false;
        }

        var evidence = await reconciler.EvidenceAsync(context, job, CancellationToken.None).ConfigureAwait(false);
        if (evidence.AuthorizationRevokedOn is null || evidence.AuthorizationRevocationReasonCode != ImportRevocations.Completed)
        {
            return false;
        }

        // Seventh AI review F3: the document versions each committed item must hold are the Authority's approved counts (in the evidence).
        await reconciler.FinalizeAsync(context, job.ImportJobId, job.TenantId, job.RequestedByUserId, evidence, ImportJobStates.Completed, null, CancellationToken.None, revocationConfirmed: true).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Sixth AI review M1: the revocation of an approval the Authority has just answered for this job but that the business did not bind (an
    /// integrity failure at approval or a stale dry run): by job, and the answer must be of that authorization. C-226: with the fixed reason
    /// <see cref="ImportRevocations.ApprovalNotBound"/> (the integrity reason stays in the job's own business-side state).
    /// </summary>
    private async Task RevokeApprovalAsync(RequestContext context, ImportJob job, AuthorityImportAuthorization authorization) =>
        ImportRevocations.RequireOwn(job, await imports.RevokeAsync(context.ToDelegatedUser(), ImportRevocations.ForJob(context.OrganizationId, job, ImportRevocations.ApprovalNotBound), CancellationToken.None).ConfigureAwait(false),
            authorization.ImportAuthorizationId);

    /// <summary>
    /// A best-effort revocation at a stop: confirmed when the Authority answered it (or the job holds no authorization), not confirmed when it
    /// failed, was refused or its outcome is unknown. The stop goes on either way; when not confirmed the job is not reconciled, and the sweeper
    /// revokes as the workload and reconciles it afterwards (<see cref="ImportEvidenceReconciler.FinalizeAsync"/>, <c>revocationConfirmed</c>).
    /// Sixth AI review M1: by job (seventh AI review F6: whenever the job may hold an authorization, even with its business-held id cleared); an
    /// answer of another authorization than the bound one throws <see cref="ImportIntegrityException"/> (that answer revoked the job's own).
    /// Seventh AI review F1: every refusal of this user's call — <c>IMPORT_AUTHORIZATION_NOT_AVAILABLE</c>, 403 <c>ACTOR_NOT_BOUND</c> when the
    /// importer's identity binding is disabled, an unbodied 403/404 — means nothing was revoked: not confirmed, never an integrity failure (the
    /// sweeper's workload revocation, which needs no identity binding, decides). <c>RevokedByCompletion</c> (F5): the answer says the job's own
    /// completing step had already revoked it. C-226: with the fixed reason <see cref="ImportRevocations.Stopped"/>, never the stop's own code.
    /// </summary>
    private async Task<(bool Confirmed, bool RevokedByCompletion)> RevokeQuietlyAsync(RequestContext context, ImportJob job, CancellationToken cancellationToken)
    {
        if (!ImportRevocations.MayHoldAuthorization(job))
        {
            return (true, false);
        }

        AuthorityImportRevocation revocation;
        try
        {
            revocation = await imports.RevokeAsync(context.ToDelegatedUser(), ImportRevocations.ForJob(context.OrganizationId, job, ImportRevocations.Stopped), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
        {
            // Best effort: the sweeper revokes it as the workload before it reconciles the job, and the Authority expiry bounds it regardless.
            return (false, false);
        }

        ImportRevocations.RequireOwn(job, revocation, job.AuthorityImportAuthorizationId);
        return (true, ImportRevocations.RevokedByCompletion(revocation));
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

    private static BusinessException IntegrityFailure() => new("INTEGRITY_VERIFICATION_FAILED", 423, "the import failed a security or integrity verification and stopped; nothing further is created");

    /// <summary>Phase C14b: the step's effective option availability and registration fence (see the call site).</summary>
    private async Task<(FormRecords.Values.OptionAvailability Availability, IReadOnlyList<Common.Authority.CatalogPolicyFenceEntry> Fence)> ExecutionAvailabilityAsync(RequestContext context, ImportJob job, ImportCatalog catalog, CancellationToken cancellationToken)
    {
        if (availabilitySource is null)
        {
            return (FormRecords.Values.OptionAvailability.DesignerOnly, []);
        }

        var mapping = ImportMappingConfiguration.Parse(job.MappingConfigurationJson);
        try
        {
            var availability = await availabilitySource.GetAsync(context, cancellationToken).ConfigureAwait(false);
            ImportPlanner.RequireEnabledZone(mapping.Presets.TimeZone, availability);
            var heads = catalog.Forms.Values.SelectMany(f => FormRecords.Values.OptionAvailability.RecordFenceHeads(f.Layout, f.Fields)).Append(Domain.Features.Organizations.CatalogTypeKeys.TimeZone).ToArray();
            return (availability, availability.Fence(heads));
        }
        catch (BusinessException ex) when (ex.ErrorCode == FormRecords.Values.OptionUnavailableException.Code)
        {
            await StopAsync(context, job, ImportJobStates.Stale, FormRecords.Values.OptionUnavailableException.Code, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (BusinessException ex) when (FormRecords.Values.CatalogPolicyCodes.IsRetryable(ex.ErrorCode) || ex.ErrorCode == FormRecords.Values.CatalogPolicyCodes.IntegrityUnverified)
        {
            throw await PauseAsync(context, job, FormRecords.Values.CatalogPolicyCodes.PolicyPending, cancellationToken, status: 409).ConfigureAwait(false);
        }
    }

    private static BusinessException DryRunStale() => new("IMPORT_DRY_RUN_STALE", 409, "the dry run no longer matches the source, mapping or form; run it again");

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
