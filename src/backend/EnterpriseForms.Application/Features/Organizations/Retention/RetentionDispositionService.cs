using System.Text.Json;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Domain.Features.Organizations.Retention;

namespace EnterpriseForms.Application.Features.Organizations.Retention;

/// <summary>
/// Phase C16 (OD-AI-9, OD-AI-17; C16-AIR-01/02/07/08): the retention purge engine behind <see cref="IRetentionDispositionService"/>. One call
/// processes at most <see cref="RetentionOptions.ItemsPerCall"/> items and returns <c>IsComplete=false</c> while a remainder exists; every
/// outcome is recorded per item (unique per run, category and entity), so a re-run never repeats or double-counts an item.
/// <list type="bullet">
/// <item>The scope (categories, form, cut-offs, basis) comes from the <b>Authority-held</b> approved authorization, never from business rows;
/// the run's basis must equal the authorization's (C16-AIR-07). Business candidate lists only nominate items.</item>
/// <item>Record purges, history dispositions and attachment-version disposals are decided by the Authority from its own facts (verified head,
/// signed header status, commit times, protection upgrade, Authority-held legal holds) before any business row or object is deleted; a refusal
/// is recorded as <c>RetainedByLegalHold</c> or <c>ExceptionRequiresManualReview</c>.</item>
/// <item>Metadata categories (import/export job metadata, resolved access requests) are checked against the Authority's Active legal holds.</item>
/// <item>When the Authority has accepted a disposition but the business deletion keeps failing, the item becomes
/// <c>ExceptionRequiresManualReview</c> after <see cref="RetentionOptions.MaximumItemAttempts"/> run attempts (C16-AIR-08).</item>
/// </list>
/// Immutable security evidence is never disposed and is reported as <c>RetainedByImmutableAuditPolicy</c>.
/// <para>C17-M4: an organization-scope run under the <c>OrganizationOffboarding</c> basis (authorized only by the offboarding case) then
/// disposes the offboarding-only classes in <see cref="RetentionCategories.OffboardingClasses"/> order: imported-record provenance, migration
/// import jobs and their staged package objects, form definitions (with their versions, drafts, fields and the shells of purged records),
/// organization settings, the directory's personal data (users keep only their ids and sign-in subjects, needed by evidence and by the
/// owners' receipt access; teams, memberships and preferences are deleted), and retention policies and released holds. A hold covering an
/// entity retains it; an entity still referenced by retained rows is reported for manual review; nothing is reported deleted that was not.</para>
/// </summary>
public sealed class RetentionDispositionService(IRetentionStore store, IRetentionWorkerAuthority authority, IAcceptedRecordItemsReader records, IFileStorageProvider storage, TimeProvider clock, RetentionOptions options)
    : IRetentionDispositionService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (re-review N4, N6): under the OrganizationOffboarding basis the Authority-held holds (and with them the Authority's
    /// revalidation of the case's disposition evidence) are re-read before every batch of at most this many business-only deletions, not once
    /// per class and not for every item.
    /// </summary>
    internal const int OffboardingHoldBatchSize = 100;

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

        // The Authority authorization must be Approved (two different administrators); its basis must be the run's (C16-AIR-07); its
        // Authority-held scope decides the categories, the form and the cut-offs.
        var authorization = await authority.GetRetentionPurgeAsync(run.TenantId, run.DispositionOperationId, cancellationToken).ConfigureAwait(false);
        // Two different administrators, or (C17 re-review m10) the platform operators' ceremony of an offboarding case.
        var decided = authorization.DecidedByAuthorityUserId is not null
                      || (authorization.DispositionBasis == RetentionDispositionBases.OrganizationOffboarding && authorization.DecidedByPlatformOperatorId is not null);
        if (authorization.AuthorizationStatus != RetentionPurgeProposalStates.Approved || !decided)
        {
            throw new InvalidOperationException("the purge authorization is not approved");
        }

        if (authorization.DispositionBasis != run.DispositionBasisName || authorization.DispositionBasis != request.DispositionBasis)
        {
            throw new InvalidOperationException("the purge authorization's basis is not the run's");
        }

        var cutoffs = authorization.Cutoffs.ToDictionary(c => c.CategoryName, c => c.CutoffOn, StringComparer.Ordinal);
        var authorized = authorization.CategoryNames.ToHashSet(StringComparer.Ordinal);
        var categories = (request.CategoryNames is { Count: > 0 } requested ? requested : authorization.CategoryNames)
            .Where(c => RetentionCategories.Configurable.Contains(c) && authorized.Contains(c)
                        && (run.DispositionBasisName == RetentionDispositionBases.OrganizationOffboarding || cutoffs.ContainsKey(c)))
            .ToHashSet(StringComparer.Ordinal);
        var form = authorization.ScopeKind == "Form" ? authorization.FormDefinitionId : null;

        var budget = Math.Max(1, options.ItemsPerCall);
        var skipped = new HashSet<Guid>();
        var complete = true;
        var offboarding = run.DispositionBasisName == RetentionDispositionBases.OrganizationOffboarding;
        // C17 re-review R-8: under offboarding a parent record waits for its children (related-form trees are disposed leaves first).
        var deferredParents = offboarding ? new Dictionary<Guid, string>() : null;
        RetentionCandidateFilter Filter(string category) => new(run.TenantId, form, run.FormRecordId, offboarding ? null : cutoffs[category]) { ExcludedExportJobId = request.RetainedExportJobId };
        foreach (var category in Order.Where(categories.Contains))
        {
            var filter = Filter(category);
            while (budget > 0)
            {
                var processed = await ProcessBatchAsync(run, category, filter, Math.Min(budget, 100), skipped, cancellationToken, deferredParents).ConfigureAwait(false);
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

        if (complete && deferredParents is { Count: > 0 })
        {
            // Retry the parents now that their children were disposed; a parent whose children stay (held, review) is reported once.
            while (deferredParents.Count > 0 && budget > 0)
            {
                var before = deferredParents.Count;
                skipped.ExceptWith(deferredParents.Keys);
                deferredParents.Clear();
                foreach (var category in Order.Where(c => c is RetentionCategories.ArchivedRecords or RetentionCategories.DeletedRecords && categories.Contains(c)))
                {
                    while (budget > 0)
                    {
                        var processed = await ProcessBatchAsync(run, category, Filter(category), Math.Min(budget, 100), skipped, cancellationToken, deferredParents).ConfigureAwait(false);
                        budget -= processed.Fetched;
                        if (processed.Fetched == 0 || processed.Progress == 0)
                        {
                            break;
                        }
                    }
                }

                if (deferredParents.Count >= before)
                {
                    break;
                }
            }

            if (budget <= 0 && deferredParents.Count > 0)
            {
                complete = false;
            }
            else
            {
                foreach (var (parent, category) in deferredParents)
                {
                    await store.RecordItemAsync(Item(run, category, "FormRecord", parent, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "RECORD_HAS_CHILD_RECORDS"), cancellationToken).ConfigureAwait(false);
                    skipped.Remove(parent);
                }
            }
        }

        complete &= skipped.Count == 0;
        if (complete && run.DispositionBasisName == RetentionDispositionBases.OrganizationOffboarding && run.RunScopeName == RetentionDispositionScopes.Organization)
        {
            complete = await DisposeOffboardingClassesAsync(run, budget, cancellationToken).ConfigureAwait(false);
        }

        return new RetentionDispositionResult(run.DispositionOperationId, complete, await ReportAsync(run, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// C17-M4: the offboarding-only classes (after every retention category is complete). Returns false while a remainder exists. A disposal
    /// blocked by retained rows is retried after the rest of its class made progress; what stays blocked is reported for manual review.
    /// </summary>
    private async Task<bool> DisposeOffboardingClassesAsync(RetentionPurgeRun run, int budget, CancellationToken cancellationToken)
    {
        if (budget <= 0)
        {
            return false; // the retention categories used this call's budget; the next call continues here
        }

        foreach (var category in RetentionCategories.OffboardingClasses)
        {
            var deferred = new HashSet<Guid>();
            var blocked = new Dictionary<Guid, (RetentionOffboardingCandidate Candidate, string Reason)>();
            IReadOnlyList<AuthorityRetentionLegalHold> holds = [];
            var sinceHoldRead = OffboardingHoldBatchSize; // forces the first read
            while (true)
            {
                var progress = 0;
                var candidates = (await store.GetOffboardingCandidatesAsync(run.TenantId, category, run.RetentionPurgeRunId, Math.Min(100, budget) + deferred.Count + blocked.Count, cancellationToken).ConfigureAwait(false))
                    .Where(c => !deferred.Contains(c.EntityId)).ToList();
                var fresh = candidates.Where(c => !blocked.ContainsKey(c.EntityId)).ToList();
                var retry = candidates.Where(c => blocked.ContainsKey(c.EntityId)).ToList();
                foreach (var candidate in fresh.Concat(retry))
                {
                    if (budget <= 0)
                    {
                        return false;
                    }

                    // BL-DOCSEC-01 DS-2a (C-255, review M1, re-review N4): the holds are re-read before every batch of at most
                    // OffboardingHoldBatchSize candidates. For an offboarding case the Authority answers only while the case still awaits its
                    // disposition and its disposition evidence (export, inventory, acknowledgements, revocation, hold snapshot) still holds;
                    // otherwise it refuses and this pass stops before any further business-only deletion.
                    if (sinceHoldRead >= OffboardingHoldBatchSize)
                    {
                        holds = await authority.GetActiveLegalHoldsAsync(run.TenantId, run.DispositionOperationId, cancellationToken).ConfigureAwait(false);
                        sinceHoldRead = 0;
                    }

                    sinceHoldRead++;
                    budget--;
                    var outcome = await DisposeOffboardingEntityAsync(run, category, candidate, holds, cancellationToken).ConfigureAwait(false);
                    switch (outcome.Kind)
                    {
                        case OffboardingOutcome.Done:
                            blocked.Remove(candidate.EntityId);
                            progress++;
                            break;
                        case OffboardingOutcome.Blocked:
                            blocked[candidate.EntityId] = (candidate, outcome.Reason!);
                            break;
                        default:
                            deferred.Add(candidate.EntityId); // retryable (storage, transient database error): the next call retries it
                            break;
                    }
                }

                if (progress == 0)
                {
                    break; // nothing more can move in this class now
                }
            }

            foreach (var (entityId, (candidate, reason)) in blocked)
            {
                await store.RecordItemAsync(Item(run, category, candidate.EntityTypeName, entityId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, reason), cancellationToken).ConfigureAwait(false);
            }

            if (deferred.Count > 0)
            {
                return false;
            }
        }

        return true;
    }

    private enum OffboardingOutcome
    {
        Done,
        Blocked,
        Deferred,
    }

    private async Task<(OffboardingOutcome Kind, string? Reason)> DisposeOffboardingEntityAsync(RetentionPurgeRun run, string category, RetentionOffboardingCandidate candidate,
        IReadOnlyList<AuthorityRetentionLegalHold> holds, CancellationToken cancellationToken)
    {
        RetentionDispositionItem Outcome(string outcome, string? reason) => Item(run, category, candidate.EntityTypeName, candidate.EntityId, outcome, reason);
        if (RetentionCategories.ReportedOnlyClasses.TryGetValue(category, out var keptReason))
        {
            // C17 re-review R-6: kept and listed, never reported as deleted.
            await store.RecordItemAsync(Outcome(RetentionDispositionOutcomes.ExceptionRequiresManualReview, keptReason), cancellationToken).ConfigureAwait(false);
            return (OffboardingOutcome.Done, null);
        }

        if (category == RetentionCategories.DirectoryIdentifiers)
        {
            // Ids and sign-in subjects stay: immutable evidence references the ids, and the owners named on the case sign in with their subject
            // to read the receipt and retrieve the bound export until it expires.
            await store.RecordItemAsync(Outcome(RetentionDispositionOutcomes.RetainedByImmutableAuditPolicy, "USER_ID_AND_SIGN_IN_SUBJECT_KEPT"), cancellationToken).ConfigureAwait(false);
            return (OffboardingOutcome.Done, null);
        }

        var active = holds.Where(h => h.HoldStatusName == LegalHoldStates.Active).ToList();
        var held = candidate.IsActiveHold || active.Any(h => h.HoldScopeName == LegalHoldScopes.Organization
            || (h.HoldScopeName == LegalHoldScopes.Form && h.FormDefinitionId is { } form && candidate.FormDefinitionIds.Contains(form))
            || (h.HoldScopeName == LegalHoldScopes.Record && h.FormRecordId is { } record && candidate.RecordIds.Contains(record)));
        if (held)
        {
            await store.RecordItemAsync(Outcome(RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
            return (OffboardingOutcome.Done, null);
        }

        if (category == RetentionCategories.FormDefinitions && candidate.RecordIds.Count > 0)
        {
            await store.RecordItemAsync(Outcome(RetentionDispositionOutcomes.ExceptionRequiresManualReview, "FORM_HAS_RETAINED_RECORDS"), cancellationToken).ConfigureAwait(false);
            return (OffboardingOutcome.Done, null);
        }

        foreach (var key in candidate.StorageObjectKeys)
        {
            if (!await TryDeleteObjectAsync(StorageArea.Staging, key, cancellationToken).ConfigureAwait(false))
            {
                return (OffboardingOutcome.Deferred, null);
            }
        }

        try
        {
            await store.DisposeOffboardingEntityAsync(run.TenantId, category, candidate, Outcome(RetentionDispositionOutcomes.Deleted, NoteFor(category, candidate.EntityTypeName)), cancellationToken).ConfigureAwait(false);
            return (OffboardingOutcome.Done, null);
        }
        catch (RetentionDisposalBlockedException ex)
        {
            return (OffboardingOutcome.Blocked, ex.ReasonCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RetentionPurgeCredentialUnavailableException)
        {
            return (OffboardingOutcome.Deferred, null);
        }
    }

    private static string? NoteFor(string category, string entityType) =>
        category == RetentionCategories.DirectoryPersonalData && entityType == "User" ? "PERSONAL_FIELDS_ERASED_ID_AND_SUBJECT_KEPT" : null;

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
        if (run.DispositionBasisName == RetentionDispositionBases.OrganizationOffboarding && run.RunScopeName == RetentionDispositionScopes.Organization)
        {
            result.AddRange(RetentionCategories.OffboardingClasses.Select(category => new RetentionCategoryDisposition(category,
                Count(counts, category, RetentionDispositionOutcomes.Deleted),
                Count(counts, category, RetentionDispositionOutcomes.RetainedByLegalHold),
                Count(counts, category, RetentionDispositionOutcomes.RetainedByImmutableAuditPolicy),
                Count(counts, category, RetentionDispositionOutcomes.ExceptionRequiresManualReview))));
        }

        return result;
    }

    private static int Count(List<(string Category, string Outcome, int Count)> counts, string category, string outcome) =>
        counts.Where(c => c.Category == category && c.Outcome == outcome).Sum(c => c.Count);

    private async Task<(int Fetched, int Progress)> ProcessBatchAsync(RetentionPurgeRun run, string category, RetentionCandidateFilter filter, int limit, HashSet<Guid> skipped, CancellationToken cancellationToken,
        Dictionary<Guid, string>? deferredParents = null)
    {
        // Candidates already recorded for the run are excluded by the store; skipped (retryable) ones are excluded here.
        var fetchLimit = limit + skipped.Count;
        var progress = 0;
        var fetched = 0;
        // Re-review N6: an offboarding run reads the holds once per batch (limit <= OffboardingHoldBatchSize); an ordinary run per item.
        var holdSnapshot = run.DispositionBasisName == RetentionDispositionBases.OrganizationOffboarding ? new HoldSnapshot() : null;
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
                    progress += await DisposeRecordAsync(run, category, candidate, skipped, cancellationToken, deferredParents).ConfigureAwait(false) ? 1 : 0;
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
                foreach (var job in jobs.Where(j => !skipped.Contains(j.JobId)).Take(limit))
                {
                    fetched++;
                    var entity = category == RetentionCategories.ImportJobMetadata ? "ImportJob" : "ExportJob";
                    if (await HeldAsync(run, job.FormDefinitionId, null, holdSnapshot, cancellationToken).ConfigureAwait(false))
                    {
                        await store.RecordItemAsync(Item(run, category, entity, job.JobId, RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
                    }
                    else if (!job.ArtifactsPurged)
                    {
                        await store.RecordItemAsync(Item(run, category, entity, job.JobId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "JOB_ARTIFACTS_NOT_PURGED"), cancellationToken).ConfigureAwait(false);
                    }
                    else if (!await DeleteOrDeferAsync(run, category, entity, job.JobId, skipped, item => category == RetentionCategories.ImportJobMetadata
                                 ? store.DeleteImportJobMetadataAsync(run.TenantId, job.JobId, item, cancellationToken)
                                 : store.DeleteExportJobMetadataAsync(run.TenantId, job.JobId, item, cancellationToken), cancellationToken).ConfigureAwait(false))
                    {
                        continue;
                    }

                    progress++;
                }

                break;
            case RetentionCategories.ResolvedAccessRequests:
                foreach (var request in (await store.GetAccessRequestCandidatesAsync(filter, run.RetentionPurgeRunId, fetchLimit, cancellationToken).ConfigureAwait(false)).Where(r => !skipped.Contains(r.RecordAccessRequestId)).Take(limit))
                {
                    fetched++;
                    if (await HeldAsync(run, request.FormDefinitionId, request.FormRecordId, holdSnapshot, cancellationToken).ConfigureAwait(false))
                    {
                        await store.RecordItemAsync(Item(run, category, "RecordAccessRequest", request.RecordAccessRequestId, RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
                    }
                    else if (!await DeleteOrDeferAsync(run, category, "RecordAccessRequest", request.RecordAccessRequestId, skipped,
                                 item => store.DeleteAccessRequestAsync(run.TenantId, request.RecordAccessRequestId, item, cancellationToken), cancellationToken).ConfigureAwait(false))
                    {
                        continue;
                    }

                    progress++;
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

    private async Task<bool> DisposeRecordAsync(RetentionPurgeRun run, string category, RetentionRecordCandidate candidate, HashSet<Guid> skipped, CancellationToken cancellationToken,
        Dictionary<Guid, string>? deferredParents = null)
    {
        if (candidate.HasLiveChildren && deferredParents is not null)
        {
            deferredParents[candidate.FormRecordId] = category; // retried after its children (C17 re-review R-8)
            skipped.Add(candidate.FormRecordId);
            return false;
        }

        if (candidate.HasLiveChildren)
        {
            await store.RecordItemAsync(Item(run, category, "FormRecord", candidate.FormRecordId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "RECORD_HAS_CHILD_RECORDS"), cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (candidate.AcceptedOperationId is not { } operation)
        {
            await store.RecordItemAsync(Item(run, category, "FormRecord", candidate.FormRecordId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "RECORD_HAS_NO_ACCEPTED_CONTENT"), cancellationToken).ConfigureAwait(false);
            return true;
        }

        // The Authority verifies the record's current rows and decides eligibility, scope and holds from its own facts (C16-AIR-01).
        var observed = await records.ReadObservedItemsAsync(candidate.FormRecordId, operation, cancellationToken).ConfigureAwait(false);
        var rows = await store.GetAttachmentVersionRowsAsync(run.TenantId, candidate.FormRecordId, null, cancellationToken).ConfigureAwait(false);
        var versionRows = rows.Select(r => r.CanonicalBytesBase64).ToList();
        AuthorityPurgeRecordResult? purged = null;
        var refused = await AuthorityAsync(run, category, "FormRecord", candidate.FormRecordId, skipped, async () =>
        {
            purged = await authority.PurgeRecordContentAsync(run.TenantId, run.DispositionOperationId, candidate.FormRecordId, category, operation, observed, versionRows, cancellationToken).ConfigureAwait(false);
            return purged;
        }, cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused.Value;
        }

        // The Authority now answers RECORD_PURGED, so the record's whole key space is disposed. C16-AIR-R01: a key outside documents/{org}/{record}/
        // is never followed, whoever names it. C16-AIR2-N01: inside it, the objects of rows the Authority never accepted (an abandoned processed
        // upload, a row whose accepted twin was deleted) are deleted too, and counted in the item's reason instead of a bare Deleted.
        var verified = (purged!.VerifiedStorageObjectKeys ?? []).ToHashSet(StringComparer.Ordinal);
        var keys = verified.Concat(rows.Select(r => r.StorageObjectKey)).Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.Ordinal).ToList();
        var outOfScope = keys.Count(k => !RetentionObjectKeys.IsRecordKey(k, run.TenantId, candidate.FormRecordId));
        var unverifiedDeleted = keys.Count(k => !verified.Contains(k) && RetentionObjectKeys.IsRecordKey(k, run.TenantId, candidate.FormRecordId));
        foreach (var key in keys.Where(k => RetentionObjectKeys.IsRecordKey(k, run.TenantId, candidate.FormRecordId)))
        {
            if (!await TryDeleteObjectAsync(key, cancellationToken).ConfigureAwait(false))
            {
                skipped.Add(candidate.FormRecordId); // retried by the next call; the rows stay until every object is gone
                return false;
            }
        }

        var reason = unverifiedDeleted > 0 || outOfScope > 0 ? RetentionObjectKeys.UnverifiedObjectsReason(unverifiedDeleted, outOfScope) : null;
        return await DeleteOrDeferAsync(run, category, "FormRecord", candidate.FormRecordId, skipped,
            item => store.DeleteRecordContentAsync(run.TenantId, candidate.FormRecordId, item, cancellationToken), cancellationToken, reason).ConfigureAwait(false);
    }

    private async Task<bool> DisposeAttachmentVersionAsync(RetentionPurgeRun run, RetentionAttachmentVersionCandidate candidate, HashSet<Guid> skipped, CancellationToken cancellationToken)
    {
        const string Category = RetentionCategories.SoftDeletedAttachmentVersions;
        const string Entity = "FileAttachmentVersion";

        // C16-AIR-02: the Authority records the disposal first (never a version of the current head; journaled); only then is the ciphertext
        // deleted. Downloads take "disposed by retention" only from the Authority's record.
        // C16-AIR-R01: the version row is submitted; the Authority verifies it against its accepted leaf and returns the only key that may be deleted.
        var row = (await store.GetAttachmentVersionRowsAsync(run.TenantId, candidate.FormRecordId, candidate.FileAttachmentVersionId, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
        if (row is null)
        {
            await store.RecordItemAsync(Item(run, Category, Entity, candidate.FileAttachmentVersionId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "ATTACHMENT_VERSION_ROW_MISSING"), cancellationToken).ConfigureAwait(false);
            return true;
        }

        AuthorityDisposeAttachmentVersionResult? disposed = null;
        var refused = await AuthorityAsync(run, Category, Entity, candidate.FileAttachmentVersionId, skipped, async () =>
        {
            disposed = await authority.DisposeAttachmentVersionAsync(run.TenantId, run.DispositionOperationId, candidate.FormRecordId, candidate.FileAttachmentId, candidate.VersionNumber, row.CanonicalBytesBase64, cancellationToken).ConfigureAwait(false);
            return disposed;
        }, cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused.Value;
        }

        var key = disposed!.VerifiedStorageObjectKey;
        if (key is null || !RetentionObjectKeys.IsVersionKey(key, run.TenantId, candidate.FormRecordId, candidate.FileAttachmentId, candidate.VersionNumber))
        {
            await store.RecordItemAsync(Item(run, Category, Entity, candidate.FileAttachmentVersionId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "OBJECT_KEY_OUT_OF_SCOPE"), cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (!await TryDeleteObjectAsync(key, cancellationToken).ConfigureAwait(false))
        {
            skipped.Add(candidate.FileAttachmentVersionId);
            return false;
        }

        // The signed version row stays (the accepted manifests that include it must still verify); its ciphertext is gone.
        await store.RecordItemAsync(Item(run, Category, Entity, candidate.FileAttachmentVersionId, RetentionDispositionOutcomes.Deleted, "CIPHERTEXT_OBJECT_DELETED"), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> DisposeHistoryAsync(RetentionPurgeRun run, RetentionPlaintextHistoryCandidate candidate, HashSet<Guid> skipped, CancellationToken cancellationToken)
    {
        const string Category = RetentionCategories.PreEncryptionPlaintextHistory;
        var entity = HistoryEntityId(candidate);
        AuthorityDisposeFieldHistoryResult? accepted = null;
        var refused = await AuthorityAsync(run, Category, "FieldHistory", entity, skipped, async () =>
        {
            accepted = await authority.DisposeFieldHistoryAsync(run.TenantId, run.DispositionOperationId, candidate.FormRecordId, candidate.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
            return accepted;
        }, cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused.Value;
        }

        // Only plaintext rows of revisions below the Authority's bound (the recorded protection upgrade) are deleted (C16-AIR-03).
        return await DeleteOrDeferAsync(run, Category, "FieldHistory", entity, skipped,
            item => store.DeletePlaintextHistoryAsync(run.TenantId, candidate.FormRecordId, candidate.FieldDefinitionId, accepted!.DisposedBeforeContentRevision, item, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Calls the Authority for a disposition. Null: accepted (continue). True: the refusal was recorded as an outcome (legal hold, out of
    /// scope, not eligible, quarantined, purged, unregistered). False: a retryable answer (head moved, Authority unavailable) left the item
    /// for a later call.
    /// </summary>
    private async Task<bool?> AuthorityAsync<T>(RetentionPurgeRun run, string category, string entity, Guid entityId, HashSet<Guid> skipped, Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            await call().ConfigureAwait(false);
            return null;
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityRetentionErrorCodes.LegalHoldActive)
        {
            await store.RecordItemAsync(Item(run, category, entity, entityId, RetentionDispositionOutcomes.RetainedByLegalHold, null), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode is AuthorityRetentionErrorCodes.RecordQuarantined or AuthorityRetentionErrorCodes.OutOfScope or AuthorityRetentionErrorCodes.NotEligible
                                                      or AuthorityRetentionErrorCodes.RecordPurged or "NOT_FOUND")
        {
            await store.RecordItemAsync(Item(run, category, entity, entityId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, ex.ErrorCode), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityRetentionErrorCodes.HeadChanged || ex.Retryable)
        {
            skipped.Add(entityId);
            return false;
        }
    }

    /// <summary>
    /// C16-AIR-08: runs a business deletion (which records the item in the same transaction). A failure is retried by later run attempts; once the
    /// run has been attempted <see cref="RetentionOptions.MaximumItemAttempts"/> times the item is recorded for manual review instead.
    /// </summary>
    private async Task<bool> DeleteOrDeferAsync(RetentionPurgeRun run, string category, string entity, Guid entityId, HashSet<Guid> skipped, Func<RetentionDispositionItem, Task> delete, CancellationToken cancellationToken,
        string? deletedReasonCode = null)
    {
        try
        {
            await delete(Item(run, category, entity, entityId, RetentionDispositionOutcomes.Deleted, deletedReasonCode)).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RetentionPurgeCredentialUnavailableException)
        {
            // C16-AIR-R08: counted per item (not per run lease).
            var failures = await store.RecordItemFailureAsync(run.TenantId, run.RetentionPurgeRunId, category, entityId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            if (failures >= options.MaximumItemAttempts)
            {
                await store.RecordItemAsync(Item(run, category, entity, entityId, RetentionDispositionOutcomes.ExceptionRequiresManualReview, "BUSINESS_DISPOSAL_FAILED"), cancellationToken).ConfigureAwait(false);
                return true;
            }

            skipped.Add(entityId);
            return false;
        }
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

    private Task<bool> TryDeleteObjectAsync(string key, CancellationToken cancellationToken) => TryDeleteObjectAsync(StorageArea.Documents, key, cancellationToken);

    private async Task<bool> TryDeleteObjectAsync(StorageArea area, string key, CancellationToken cancellationToken)
    {
        try
        {
            await storage.DeleteAsync(area, key, cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// The Authority-held holds covering a metadata item. An ordinary run re-reads them for every item: a hold placed at any time before the
    /// item is disposed blocks it. Re-review N6: an offboarding run reads them once per batch (<paramref name="snapshot"/>), because for a case
    /// id every read makes the Authority revalidate the whole disposition evidence: it verifies the stored exclusion inventory against its
    /// digest, re-fetches the bound export's publication evidence and compares its digests, and checks the hold snapshot and the bound
    /// approvals (it does not recompute the inventory from its registry). This is bounded: the organization is frozen and its relationships are revoked, so no organization user
    /// holds the permission to place a hold, and any Active hold that does appear (for example through the operators' ReevaluateHolds) no
    /// longer matches the case's hold snapshot, so the next batch's read (and every Authority-decided content disposition at once) is
    /// refused; at most one batch of metadata deletions can follow such a hold.
    /// </summary>
    private async Task<bool> HeldAsync(RetentionPurgeRun run, Guid? formDefinitionId, Guid? formRecordId, HoldSnapshot? snapshot, CancellationToken cancellationToken)
    {
        var holds = snapshot?.Holds ?? await authority.GetActiveLegalHoldsAsync(run.TenantId, run.DispositionOperationId, cancellationToken).ConfigureAwait(false);
        if (snapshot is not null)
        {
            snapshot.Holds ??= holds;
        }

        return holds.Any(h => h.HoldStatusName == LegalHoldStates.Active && (h.HoldScopeName == LegalHoldScopes.Organization
            || (h.HoldScopeName == LegalHoldScopes.Form && formDefinitionId is not null && h.FormDefinitionId == formDefinitionId)
            || (h.HoldScopeName == LegalHoldScopes.Record && formRecordId is not null && h.FormRecordId == formRecordId)));
    }

    /// <summary>The holds read once for one batch of an offboarding run (re-review N6).</summary>
    private sealed class HoldSnapshot
    {
        public IReadOnlyList<AuthorityRetentionLegalHold>? Holds { get; set; }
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
