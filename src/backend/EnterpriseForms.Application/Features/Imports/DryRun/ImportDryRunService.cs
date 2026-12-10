using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Application.Features.Notifications;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Domain.Features.SecurityOperations;

namespace EnterpriseForms.Application.Features.Imports.DryRun;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.5): the no-write dry run. It may write only the job row, its per-row outcome rows (codes only), the encrypted dry-run
/// report, Authority read checks and IMPORT_* audit events (the encrypted source parts and the sealed seed already exist). It writes no record,
/// value, group, relationship or attachment row, no Authority security command or content Prepare/Commit, no edge, no upload session or
/// staging object outside <c>imports/</c>, no document job, no notification other than the importer's own job notification, no ownership,
/// share or classification change, no search-index write and no duplicate-ledger entry. Store-level tests assert exactly that.
/// </summary>
public sealed class ImportDryRunService(
    IBusinessStore store,
    IImportAuthorizationAuthority imports,
    ImportPlanningService planning,
    ImportSourceStore sources,
    ISecurityIncidentRecorder incidents,
    TimeProvider clock,
    FormRecords.Values.IOptionAvailabilitySource? availabilitySource = null)
{
    public async Task<ImportJobResponse> RunAsync(RequestContext context, Guid importJobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        if (job.ImportJobState is not (ImportJobStates.Uploaded or ImportJobStates.ScanPending or ImportJobStates.Validated or ImportJobStates.ReviewRequired) || job.AuthorityImportAuthorizationId is not null)
        {
            throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "a dry run runs after the source is complete and before approval");
        }

        if (job.MappingConfigurationJson is null)
        {
            throw new BusinessException(ImportErrorCodes.MappingRequired, 409, "map the source before the dry run");
        }

        await ImportJobHandlers.RequireImportPermissionAsync(imports, context, [job.TargetFormDefinitionId], cancellationToken).ConfigureAwait(false);
        return await PlanAndRecordAsync(context, job, scan: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>§3.9: records the explicit choice for every collision group (never a silent merge), then plans again with the choices bound.</summary>
    public async Task<ImportJobResponse> ResolveDuplicatesAsync(RequestContext context, Guid importJobId, ResolveImportDuplicatesRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        if (job.ImportJobState != ImportJobStates.ReviewRequired || job.AuthorityImportAuthorizationId is not null)
        {
            throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "duplicate choices are made while the import awaits review");
        }

        var groups = ImportJobHandlers.CollisionGroups(job).ToList();
        var choices = request.Choices ?? [];
        if (choices.Count != groups.Count || choices.Select(c => c.CollisionGroup).Distinct().Count() != groups.Count
            || choices.Any(c => groups.All(g => g.CollisionGroup != c.CollisionGroup) || c.Choice is not (ImportDuplicateChoices.Exclude or ImportDuplicateChoices.ImportAsNew)))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "every collision group needs one explicit choice: Exclude or ImportAsNew") { Reason = ErrorReason.Of("COLLISION_CHOICE_REQUIRED") };
        }

        var resolved = groups.Select(g => g with { Choice = choices.Single(c => c.CollisionGroup == g.CollisionGroup).Choice }).ToList();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
            tracked.DuplicateResolutionJson = ImportJobHandlers.SerializeCollisionGroups(resolved);
            ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ImportDuplicatesResolved, "import duplicate choices recorded", formDefinitionId: tracked.TargetFormDefinitionId,
                targetEntityType: "ImportJob", targetEntityId: importJobId,
                metadata: new { importJobId, excludedGroupCount = resolved.Count(g => g.Choice == ImportDuplicateChoices.Exclude), importedGroupCount = resolved.Count(g => g.Choice == ImportDuplicateChoices.ImportAsNew) });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            job = tracked;
        }

        return await PlanAndRecordAsync(context, job, scan: false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ImportJobResponse> PlanAndRecordAsync(RequestContext context, ImportJob job, bool scan, CancellationToken cancellationToken)
    {
        ImportPlanResult result;
        try
        {
            // Phase C14b (WP-0 §3.6): the dry run validates against the organization's effective option availability (AC-C13-21).
            var availability = availabilitySource is null ? null : await availabilitySource.GetAsync(context, cancellationToken).ConfigureAwait(false);
            result = await planning.PlanAsync(job, scan, null, cancellationToken, availability).ConfigureAwait(false);
        }
        catch (ScannerUnavailableException)
        {
            await MoveAsync(context, job.ImportJobId, ImportJobStates.ScanPending, ImportErrorCodes.ScanPending, null, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ImportErrorCodes.ScanPending, 503, "the malware scanner is unavailable; the dry run is retryable");
        }
        catch (ImportSourceException ex)
        {
            // No partial dry run: the whole source is refused with a code (and a structural location at most).
            await RejectAsync(context, job.ImportJobId, ex.Code, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ex.Code, 422, ex.Detail);
        }
        catch (ImportIntegrityException ex)
        {
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, null, "ImportDryRun", ex.ReasonCode), CancellationToken.None).ConfigureAwait(false);
            await MoveAsync(context, job.ImportJobId, ex.Quarantine ? ImportJobStates.Quarantined : ImportJobStates.Failed, ex.ReasonCode, ex.Quarantine ? AuditActions.ImportQuarantined : AuditActions.ImportFailed, cancellationToken).ConfigureAwait(false);
            throw new BusinessException("INTEGRITY_VERIFICATION_FAILED", 423, "the staged import source failed integrity verification; the import stopped");
        }
        catch (IOException)
        {
            throw new BusinessException(ImportErrorCodes.StorageUnavailable, 503, "storage is unavailable; run the dry run again");
        }
        catch (EncryptionUnavailableException)
        {
            throw new BusinessException(ImportErrorCodes.EncryptionUnavailable, 503, "encryption is unavailable; run the dry run again");
        }

        var plan = result.Plan;

        // Every form an approvable item would be created in (the target and its child forms) needs the import permission and record creation.
        await ImportJobHandlers.RequireImportPermissionAsync(imports, context, result.BoundForms.Select(f => f.FormDefinitionId).ToList(), cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var rows = plan.Items.Select(item => new ImportJobRow
        {
            TenantId = job.TenantId,
            ImportJobId = job.ImportJobId,
            ItemOrdinal = item.Ordinal,
            RowNumber = item.RowNumber,
            ItemPath = item.ItemPath,
            ParentItemPath = item.Parent?.ItemPath,
            ItemFormDefinitionId = item.FormDefinitionId == Guid.Empty ? job.TargetFormDefinitionId : item.FormDefinitionId,
            RowOutcomeCode = item.DuplicateExcluded ? ImportRowOutcomes.Excluded : item.IsApprovable ? ImportRowOutcomes.Valid : ImportRowOutcomes.Invalid,
            RowIssueCodesJson = ImportRowIssues.From(item.DuplicateExcluded ? item.Issues.Append(new ImportIssue(ImportIssueCodes.DuplicateExcluded)) : item.Issues).Serialize(),
            CreatedFormRecordId = item.IsApprovable ? item.FormRecordId : null,
            ItemCandidateDigestHex = item.IsApprovable ? item.CandidateDigestHex : null,
            DocumentEntryCount = item.Documents.Count,
            RowModifiedOn = now,
        }).ToList();

        // The encrypted dry-run report (codes, row numbers, item paths, field keys, column indexes; never values).
        int reportSequence;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            reportSequence = (await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Count(p => p.PartContentKindName == ImportPartKinds.Report) + 1;
        }

        try
        {
            await sources.WriteReportAsync(job, ImportReportKinds.DryRun, reportSequence, ImportReportWriter.Write(rows), cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            throw new BusinessException(ImportErrorCodes.StorageUnavailable, 503, "storage is unavailable; run the dry run again");
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
            if (tracked.AuthorityImportAuthorizationId is not null || ImportJobStates.IsTerminal(tracked.ImportJobState) || tracked.ImportJobRevision != job.ImportJobRevision)
            {
                throw new BusinessException(ImportErrorCodes.StepConflict, 409, "the import changed while the dry run ran; run it again");
            }

            var existing = (await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.ItemOrdinal);
            var added = new List<ImportJobRow>();
            foreach (var row in rows)
            {
                if (existing.TryGetValue(row.ItemOrdinal, out var stored))
                {
                    stored.RowOutcomeCode = row.RowOutcomeCode;
                    stored.RowIssueCodesJson = row.RowIssueCodesJson;
                    stored.CreatedFormRecordId = row.CreatedFormRecordId;
                    stored.ItemCandidateDigestHex = row.ItemCandidateDigestHex;
                    stored.DocumentEntryCount = row.DocumentEntryCount;
                    stored.RowModifiedOn = now;
                }
                else
                {
                    row.ImportJobRowId = Guid.CreateVersion7();
                    added.Add(row);
                }
            }

            scope.AddImportJobRows(added);
            tracked.TargetFormVersionId = plan.Catalog.Target.FormVersionId;
            tracked.ItemCount = plan.Items.Count;
            tracked.ValidItemCount = result.ApprovedItems.Count;
            tracked.ExcludedItemCount = plan.Items.Count(i => i.DuplicateExcluded);
            tracked.ErrorItemCount = plan.Items.Count(i => !i.DuplicateExcluded && !i.IsApprovable);
            tracked.DocumentEntryCount = result.ApprovedItems.Sum(i => i.Documents.Count);
            tracked.SourceWithheldDocumentCount = result.Archive?.WithheldDocumentCount ?? 0;
            tracked.SourceManifestSha256Hex = result.Archive?.ManifestSha256;
            tracked.DuplicateResolutionJson = ImportJobHandlers.SerializeCollisionGroups(result.CollisionGroups);
            tracked.DryRunDigestHex = result.DryRunDigestHex;
            tracked.SourceKeyedDigestHex = result.SourceKeyedDigestHex;
            tracked.SourceDigestMacKeyVersion = result.SourceDigestMacKeyVersion;
            tracked.DryRunCompletedOn = now;
            tracked.LastErrorCode = null;
            var to = result.ReviewRequired ? ImportJobStates.ReviewRequired : ImportJobStates.Validated;
            if (tracked.ImportJobState == to)
            {
                ImportJobLifecycle.Touch(tracked, now);
            }
            else
            {
                if (tracked.ImportJobState == ImportJobStates.ScanPending && to == ImportJobStates.Validated)
                {
                    ImportJobLifecycle.Move(tracked, ImportJobStates.Validated, now);
                }
                else
                {
                    ImportJobLifecycle.Move(tracked, to, now);
                }
            }

            if (result.ReviewRequired)
            {
                await NotificationWriter.RecordForImportAsync(scope, tracked.TenantId, tracked.RequestedByUserId, NotificationKinds.ImportReviewRequired, tracked.ImportJobId, now, cancellationToken).ConfigureAwait(false);
            }

            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ImportDryRunCompleted, "import dry run completed", formDefinitionId: tracked.TargetFormDefinitionId, targetEntityType: "ImportJob",
                targetEntityId: tracked.ImportJobId,
                metadata: new
                {
                    importJobId = tracked.ImportJobId, itemCount = tracked.ItemCount, validItemCount = tracked.ValidItemCount, errorItemCount = tracked.ErrorItemCount, excludedItemCount = tracked.ExcludedItemCount,
                    documentEntryCount = tracked.DocumentEntryCount, dryRunDigest = tracked.DryRunDigestHex, reviewRequired = result.ReviewRequired,
                    withheldDocumentCount = tracked.SourceWithheldDocumentCount,
                });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return await ImportJobHandlers.ToResponseAsync(scope, tracked, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RejectAsync(RequestContext context, Guid importJobId, string code, CancellationToken cancellationToken)
    {
        if (code is ImportErrorCodes.MappingIncomplete or ImportErrorCodes.MappingInvalid or ImportErrorCodes.OwnerClaimMappingRefused)
        {
            return;
        }

        await MoveAsync(context, importJobId, ImportJobStates.Failed, code, AuditActions.ImportSourceRejected, cancellationToken).ConfigureAwait(false);
    }

    private async Task MoveAsync(RequestContext context, Guid importJobId, string to, string code, string? auditAction, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
        var job = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, CancellationToken.None).ConfigureAwait(false);
        if (job is null || ImportJobStates.IsTerminal(job.ImportJobState) || !ImportJobStates.CanTransition(job.ImportJobState, to))
        {
            return;
        }

        job.LastErrorCode = code;
        ImportJobLifecycle.Move(job, to, clock.GetUtcNow(), code);
        if (auditAction is not null)
        {
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, auditAction, "import stopped", formDefinitionId: job.TargetFormDefinitionId, targetEntityType: "ImportJob", targetEntityId: importJobId,
                metadata: new { importJobId, reasonCode = code }, outcome: "Denied");
        }

        if (ImportJobStates.IsTerminal(to))
        {
            await NotificationWriter.RecordForImportAsync(scope, job.TenantId, job.RequestedByUserId, NotificationKinds.ImportFailed, importJobId, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
        }

        await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        _ = cancellationToken;
    }

    private async Task<ImportJob> LoadAsync(RequestContext context, Guid importJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
    }
}
