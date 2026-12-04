using System.Text.Json;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Domain.Features.Organizations.Retention;

namespace EnterpriseForms.Application.Features.Organizations.Retention;

/// <summary>
/// Phase C16 (OD-AI-9, OD-AI-17): the retention purge engine behind <see cref="IRetentionDispositionService"/>. One call processes at most
/// <see cref="RetentionOptions.ItemsPerCall"/> items and returns <c>IsComplete=false</c> while a remainder exists; every outcome is recorded
/// per item (unique per run, category and entity), so a re-run never repeats or double-counts an item. For each item, in order:
/// <list type="number">
/// <item>current legal holds are re-read (a hold placed after approval still blocks: <c>RetainedByLegalHold</c>);</item>
/// <item>record and history dispositions are first accepted by the Authority under the run's Approved purge authorization (so a later read
/// reports purged or disposed, never tampering), then object bytes are deleted from storage, then the rows are deleted through the purge
/// credential together with the item record;</item>
/// <item>anything the engine must not decide alone (a quarantined record, a record with live child records, an unregistered record, an
/// import or export whose artifacts are not yet purged) is <c>ExceptionRequiresManualReview</c>.</item>
/// </list>
/// Immutable security evidence (Authority journal, archive, ledger receipts, the business audit projection) is never disposed and is reported
/// as <c>RetainedByImmutableAuditPolicy</c>. The engine never decides authorization: the Authority authorization was approved by two different
/// administrators, and absent or disabled policies make nothing eligible (the caller's cut-offs come only from enabled policies).
/// </summary>
public sealed class RetentionDispositionService(IRetentionStore store, IRetentionAuthority authority, IFileStorageProvider storage, TimeProvider clock, RetentionOptions options) : IRetentionDispositionService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly string[] Order =
    [
        RetentionCategories.PreEncryptionPlaintextHistory, RetentionCategories.SoftDeletedAttachmentVersions, RetentionCategories.ResolvedAccessRequests,
        RetentionCategories.ArchivedRecords, RetentionCategories.DeletedRecords, RetentionCategories.ImportJobMetadata, RetentionCategories.ExportJobMetadata,
    ];

    public async Task<RetentionDispositionResult> DisposeAsync(RetentionDispositionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var run = await store.FindRunByOperationAsync(request.DispositionOperationId, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            if (request.DispositionBasis != RetentionDispositionBases.OrganizationOffboarding)
            {
                throw new InvalidOperationException("a retention-policy run is created when its proposal is approved");
            }

            run = await CreateOffboardingRunAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (run.TenantId != request.TenantId)
        {
            throw new InvalidOperationException("the disposition operation belongs to another organization");
        }

        var cutoffs = await CutoffsAsync(run, cancellationToken).ConfigureAwait(false);
        var categories = (request.CategoryNames is { Count: > 0 } requested ? requested : JsonSerializer.Deserialize<List<string>>(run.RunCategoryNamesJson, Json) ?? [])
            .Where(c => RetentionCategories.Configurable.Contains(c) && (run.DispositionBasisName == RetentionDispositionBases.OrganizationOffboarding || cutoffs.ContainsKey(c)))
            .ToHashSet(StringComparer.Ordinal);

        // The Authority authorization must be Approved (two different administrators) before anything is disposed.
        var authorization = await authority.GetRetentionPurgeAsWorkloadAsync(run.TenantId, run.DispositionOperationId, cancellationToken).ConfigureAwait(false);
        if (authorization.AuthorizationStatus != RetentionPurgeProposalStates.Approved || authorization.DecidedByAuthorityUserId is null)
        {
            throw new InvalidOperationException("the purge authorization is not approved");
        }

        var budget = Math.Max(1, options.ItemsPerCall);
        var skipped = new HashSet<Guid>();
        var complete = true;
        foreach (var category in Order.Where(categories.Contains))
        {
            var filter = new RetentionCandidateFilter(run.TenantId, run.FormDefinitionId, run.FormRecordId,
                run.DispositionBasisName == RetentionDispositionBases.OrganizationOffboarding ? null : cutoffs[category]);
            while (budget > 0)
            {
                var processed = await ProcessBatchAsync(run, category, filter, Math.Min(budget, 100), skipped, cancellationToken).ConfigureAwait(false);
                if (processed.Fetched == 0)
                {
                    break;
                }

                budget -= processed.Fetched;
                if (processed.Progress == 0)
                {
                    break; // only skipped (retryable) items remain for now
                }
            }

            if (budget <= 0)
            {
                complete = false;
                break;
            }
        }

        complete &= skipped.Count == 0;
        return new RetentionDispositionResult(run.DispositionOperationId, complete, await ReportAsync(run, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Per-category counts of a run (and the immutable evidence that is never disposed).</summary>
    public async Task<IReadOnlyList<RetentionCategoryDisposition>> ReportAsync(RetentionPurgeRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var counts = await store.GetItemCountsAsync(run.RetentionPurgeRunId, cancellationToken).ConfigureAwait(false);
        var result = RetentionCategories.Configurable.Select(category => new RetentionCategoryDisposition(category,
            Count(counts, category, RetentionDispositionOutcomes.Deleted),
            Count(counts, category, RetentionDispositionOutcomes.RetainedByLegalHold),
            Count(counts, category, RetentionDispositionOutcomes.RetainedByImmutableAuditPolicy),
            Count(counts, category, RetentionDispositionOutcomes.ExceptionRequiresManualReview))).ToList();
        result.Add(new RetentionCategoryDisposition(RetentionCategories.ImmutableSecurityEvidence, 0, 0, await store.CountAuditEventsAsync(run.TenantId, cancellationToken).ConfigureAwait(false), 0));
        return result;
    }

    private static int Count(List<(string Category, string Outcome, int Count)> counts, string category, string outcome) =>
        counts.Where(c => c.Category == category && c.Outcome == outcome).Sum(c => c.Count);

    private async Task<(int Fetched, int Progress)> ProcessBatchAsync(RetentionPurgeRun run, string category, RetentionCandidateFilter filter, int limit, HashSet<Guid> skipped, CancellationToken cancellationToken)
    {
        // Candidates already recorded for the run are excluded by the store; skipped (retryable) ones are excluded here.
        var fetchLimit = limit + skipped.Count;
        var progress = 0;
        var fetched = 0;
        switch (category)
        {
            case RetentionCategories.ArchivedRecords:
            case RetentionCategories.DeletedRecords:
                // V1 has no user record deletion: DeletedRecords has a population only under offboarding (every non-archived record).
                if (category == RetentionCategories.DeletedRecords && run.DispositionBasisName != RetentionDispositionBases.OrganizationOffboarding)
                {
                    return (0, 0);
                }

                foreach (var candidate in (await store.GetRecordCandidatesAsync(filter, category == RetentionCategories.ArchivedRecords, run.RetentionPurgeRunId, category, fetchLimit, cancellationToken).ConfigureAwait(false)).Where(c => !skipped.Contains(c.FormRecordId)).Take(limit))
                {
                    fetched++;
                    progress += await DisposeRecordAsync(run, category, candidate, skipped, cancellationToken).ConfigureAwait(false) ? 1 : 0;
                }

                break;
            case RetentionCategories.SoftDeletedAttachmentVersions:
                foreach (var candidate in (await store.GetAttachmentVersionCandidatesAsync(filter, run.RetentionPurgeRunId, fetchLimit, cancellationToken).ConfigureAwait(false)).Where(c => !skipped.Contains(c.FileAttachmentVersionId)).Take(limit))
                {
                    fetched++;
                    progress += await DisposeAttachmentVersionAsync(run, candidate, skipped, cancellationToken).ConfigureAwait(false) ? 1 : 0;
                }

                break;
            case RetentionCategories.ImportJobMetadata:
            case RetentionCategories.ExportJobMetadata:
                var jobs = category == RetentionCategories.ImportJobMetadata
                    ? await store.GetImportJobCandidatesAsync(filter, run.RetentionPurgeRunId, fetchLimit, cancellationToken).ConfigureAwait(false)
                    : await store.GetExportJobCandidatesAsync(filter, run.RetentionPurgeRunId, fetchLimit, cancellationToken).ConfigureAwait(false);
                foreach (var job in jobs.Take(limit))
                {
                    fetched++;
                    progress++;
                    var entity = category == RetentionCategories.ImportJobMetadata ? "ImportJob" : "ExportJob";
                    if (await HeldAsync(run.TenantId, job.FormDefinitionId, null, cancellationToken).ConfigureAwait(false))
                    {
                        await store.RecordItemAsync(Item(run, category, entity, job.JobId, RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
                    }
                    else if (!job.ArtifactsPurged)
                    {
                        await store.RecordItemAsync(Item(run, category, entity, job.JobId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "JOB_ARTIFACTS_NOT_PURGED"), cancellationToken).ConfigureAwait(false);
                    }
                    else if (category == RetentionCategories.ImportJobMetadata)
                    {
                        await store.DeleteImportJobMetadataAsync(run.TenantId, job.JobId, Item(run, category, entity, job.JobId, RetentionDispositionOutcomes.Deleted, null), cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await store.DeleteExportJobMetadataAsync(run.TenantId, job.JobId, Item(run, category, entity, job.JobId, RetentionDispositionOutcomes.Deleted, null), cancellationToken).ConfigureAwait(false);
                    }
                }

                break;
            case RetentionCategories.ResolvedAccessRequests:
                foreach (var request in (await store.GetAccessRequestCandidatesAsync(filter, run.RetentionPurgeRunId, fetchLimit, cancellationToken).ConfigureAwait(false)).Take(limit))
                {
                    fetched++;
                    progress++;
                    if (await HeldAsync(run.TenantId, request.FormDefinitionId, request.FormRecordId, cancellationToken).ConfigureAwait(false))
                    {
                        await store.RecordItemAsync(Item(run, category, "RecordAccessRequest", request.RecordAccessRequestId, RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await store.DeleteAccessRequestAsync(run.TenantId, request.RecordAccessRequestId, Item(run, category, "RecordAccessRequest", request.RecordAccessRequestId, RetentionDispositionOutcomes.Deleted, null), cancellationToken).ConfigureAwait(false);
                    }
                }

                break;
            case RetentionCategories.PreEncryptionPlaintextHistory:
                foreach (var candidate in (await store.GetPlaintextHistoryCandidatesAsync(filter, run.RetentionPurgeRunId, fetchLimit, cancellationToken).ConfigureAwait(false))
                             .Where(c => !skipped.Contains(HistoryEntityId(c))).Take(limit))
                {
                    fetched++;
                    progress += await DisposeHistoryAsync(run, candidate, skipped, cancellationToken).ConfigureAwait(false) ? 1 : 0;
                }

                break;
        }

        return (fetched, progress);
    }

    private async Task<bool> DisposeRecordAsync(RetentionPurgeRun run, string category, RetentionRecordCandidate candidate, HashSet<Guid> skipped, CancellationToken cancellationToken)
    {
        if (await HeldAsync(run.TenantId, candidate.FormDefinitionId, candidate.FormRecordId, cancellationToken).ConfigureAwait(false))
        {
            await store.RecordItemAsync(Item(run, category, "FormRecord", candidate.FormRecordId, RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (candidate.HasLiveChildren)
        {
            await store.RecordItemAsync(Item(run, category, "FormRecord", candidate.FormRecordId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "RECORD_HAS_CHILD_RECORDS"), cancellationToken).ConfigureAwait(false);
            return true;
        }

        try
        {
            await authority.PurgeRecordContentAsWorkloadAsync(run.TenantId, run.DispositionOperationId, candidate.FormRecordId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode is AuthorityRetentionErrorCodes.RecordQuarantined or "NOT_FOUND")
        {
            var reason = ex.ErrorCode == AuthorityRetentionErrorCodes.RecordQuarantined ? "RECORD_QUARANTINED" : "RECORD_NOT_REGISTERED";
            await store.RecordItemAsync(Item(run, category, "FormRecord", candidate.FormRecordId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, reason), cancellationToken).ConfigureAwait(false);
            return true;
        }

        // The Authority now answers RECORD_PURGED; bytes are deleted next (a missing object is fine), then the rows with the item record.
        foreach (var key in await store.GetRecordObjectKeysAsync(run.TenantId, candidate.FormRecordId, cancellationToken).ConfigureAwait(false))
        {
            if (!await TryDeleteObjectAsync(key, cancellationToken).ConfigureAwait(false))
            {
                skipped.Add(candidate.FormRecordId); // retried by the next call; the rows stay until every object is gone
                return false;
            }
        }

        await store.DeleteRecordContentAsync(run.TenantId, candidate.FormRecordId, Item(run, category, "FormRecord", candidate.FormRecordId, RetentionDispositionOutcomes.Deleted, null), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> DisposeAttachmentVersionAsync(RetentionPurgeRun run, RetentionAttachmentVersionCandidate candidate, HashSet<Guid> skipped, CancellationToken cancellationToken)
    {
        const string Category = RetentionCategories.SoftDeletedAttachmentVersions;
        if (await HeldAsync(run.TenantId, candidate.FormDefinitionId, candidate.FormRecordId, cancellationToken).ConfigureAwait(false))
        {
            await store.RecordItemAsync(Item(run, Category, "FileAttachmentVersion", candidate.FileAttachmentVersionId, RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (!await TryDeleteObjectAsync(candidate.StorageObjectKey, cancellationToken).ConfigureAwait(false))
        {
            skipped.Add(candidate.FileAttachmentVersionId);
            return false;
        }

        // The signed version row stays (the accepted manifests that include it must still verify); its ciphertext is gone, and the
        // download path answers "disposed by retention" from this item.
        await store.RecordItemAsync(Item(run, Category, "FileAttachmentVersion", candidate.FileAttachmentVersionId, RetentionDispositionOutcomes.Deleted, "CIPHERTEXT_OBJECT_DELETED"), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> DisposeHistoryAsync(RetentionPurgeRun run, RetentionPlaintextHistoryCandidate candidate, HashSet<Guid> skipped, CancellationToken cancellationToken)
    {
        const string Category = RetentionCategories.PreEncryptionPlaintextHistory;
        var entity = HistoryEntityId(candidate);
        if (await HeldAsync(run.TenantId, candidate.FormDefinitionId, candidate.FormRecordId, cancellationToken).ConfigureAwait(false))
        {
            await store.RecordItemAsync(Item(run, Category, "FieldHistory", entity, RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
            return true;
        }

        AuthorityDisposeFieldHistoryResult accepted;
        try
        {
            accepted = await authority.DisposeFieldHistoryAsWorkloadAsync(run.TenantId, run.DispositionOperationId, candidate.FormRecordId, candidate.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode is AuthorityRetentionErrorCodes.RecordQuarantined or AuthorityRetentionErrorCodes.RecordPurged or "NOT_FOUND")
        {
            await store.RecordItemAsync(Item(run, Category, "FieldHistory", entity, RetentionDispositionOutcomes.ExceptionRequiresManualReview, ex.ErrorCode), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (AuthorityClientException)
        {
            skipped.Add(entity);
            return false;
        }

        await store.DeletePlaintextHistoryAsync(run.TenantId, candidate.FormRecordId, candidate.FieldDefinitionId, accepted.DisposedBeforeContentRevision,
            Item(run, Category, "FieldHistory", entity, RetentionDispositionOutcomes.Deleted, null), cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>A stable entity id for one (record, field) history disposition (a name-based digest of both ids).</summary>
    public static Guid HistoryEntityId(RetentionPlaintextHistoryCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Span<byte> bytes = stackalloc byte[32];
        candidate.FormRecordId.TryWriteBytes(bytes[..16]);
        candidate.FieldDefinitionId.TryWriteBytes(bytes[16..]);
        var digest = System.Security.Cryptography.SHA256.HashData(bytes);
        return new Guid(digest.AsSpan(0, 16));
    }

    private async Task<bool> TryDeleteObjectAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            await storage.DeleteAsync(StorageArea.Documents, key, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (StoredObjectMissingException)
        {
            return true; // already gone
        }
        catch (IOException)
        {
            return false;
        }
    }

    private async Task<bool> HeldAsync(Guid tenantId, Guid? formDefinitionId, Guid? formRecordId, CancellationToken cancellationToken)
    {
        // Re-read for every item: a hold placed at any time before the item is disposed blocks it.
        var holds = await store.GetHoldsAsync(tenantId, activeOnly: true, cancellationToken).ConfigureAwait(false);
        return RetentionRules.IsHeld(holds, formDefinitionId, formRecordId);
    }

    private async Task<Dictionary<string, DateTimeOffset>> CutoffsAsync(RetentionPurgeRun run, CancellationToken cancellationToken)
    {
        if (run.RetentionPurgeProposalId is null)
        {
            return [];
        }

        var proposal = (await store.GetProposalsAsync(run.TenantId, 1000, cancellationToken).ConfigureAwait(false)).SingleOrDefault(p => p.RetentionPurgeProposalId == run.RetentionPurgeProposalId)
                       ?? throw new InvalidOperationException("the run's proposal is missing");
        return RetentionRules.ParseCutoffs(proposal.ProposalCutoffsJson);
    }

    private async Task<RetentionPurgeRun> CreateOffboardingRunAsync(RetentionDispositionRequest request, CancellationToken cancellationToken)
    {
        var run = new RetentionPurgeRun
        {
            RetentionPurgeRunId = Guid.CreateVersion7(),
            TenantId = request.TenantId,
            DispositionOperationId = request.DispositionOperationId,
            DispositionBasisName = RetentionDispositionBases.OrganizationOffboarding,
            RunScopeName = request.ScopeName,
            FormDefinitionId = request.FormDefinitionId,
            FormRecordId = request.FormRecordId,
            RunCategoryNamesJson = JsonSerializer.Serialize(request.CategoryNames is { Count: > 0 } c ? c : RetentionCategories.Configurable, Json),
            RunStatusName = RetentionPurgeRunStates.Running,
            RunQueuedOn = clock.GetUtcNow(),
            RunStartedOn = clock.GetUtcNow(),
            RequestedByUserId = request.RequestedByUserId,
        };
        var change = new RetentionChangeSet();
        change.Added.Add(run);
        await store.SaveAsync(change, cancellationToken).ConfigureAwait(false);
        return run;
    }

    private RetentionDispositionItem Item(RetentionPurgeRun run, string category, string entityType, Guid entityId, string outcome, string? reason) => new()
    {
        RetentionDispositionItemId = Guid.CreateVersion7(),
        TenantId = run.TenantId,
        RetentionPurgeRunId = run.RetentionPurgeRunId,
        RetentionCategoryName = category,
        DisposedEntityTypeName = entityType,
        DisposedEntityId = entityId,
        DispositionOutcomeName = outcome,
        DispositionReasonCode = reason,
        DispositionRecordedOn = clock.GetUtcNow(),
    };
}
