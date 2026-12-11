using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Application.Features.Notifications;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.Notifications;

namespace EnterpriseForms.Application.Features.Imports.Execution;

/// <summary>
/// Phase C13 WP3 (WP-0 §3.6 "Evidence-derived results", finding M9; review 2 m1, m3): terminal states, counts and the execution report come
/// from the Authority's <c>GetImportEvidence</c>, never from BusinessDb row hints. An item counts as committed only when the Authority recorded
/// that its first content head was committed under this import authorization; a head committed otherwise is <c>ChangedOutsideImport</c>; a
/// registration without a head is <c>RegisteredNotCommitted</c>; data errors are business-derived from validation and labelled as such.
/// </summary>
public sealed class ImportEvidenceReconciler(IBusinessStore store, IImportAuthorizationAuthority authority, ImportSourceStore sources, TimeProvider clock)
{
    /// <summary>Report code: the item's accepted head holds fewer document versions than were approved for it (rejected, stopped or not reached).</summary>
    public const string DocumentVersionsNotImported = "DOCUMENT_VERSIONS_NOT_IMPORTED";

    /// <summary>Report and reason code: the Authority quarantined the imported record's content head.</summary>
    public const string ContentHeadQuarantined = "CONTENT_HEAD_QUARANTINED";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Every evidence page of the job's authorization, as the user (or, for the sweeper, as the business workload), with the approved item count
    /// the Authority reported (third AI review minor 6: the evidence is complete only when it holds exactly that many distinct items).
    /// </summary>
    public async Task<ImportEvidenceItems> EvidenceAsync(RequestContext? context, ImportJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var items = new ImportEvidenceItems();
        int? offset = 0;
        while (offset is { } next)
        {
            // Evidence is always asked for by job (AI review B1; PR #99 CodeQL): the Authority finds the job's single authorization, and the
            // returned job and authorization ids are compared with the bound ones below.
            var request = new AuthorityImportEvidenceRequest(job.TenantId, job.ImportJobId, next, 250);
            var page = context is null
                ? await authority.GetEvidenceAsWorkloadAsync(request, cancellationToken).ConfigureAwait(false)
                : await authority.GetEvidenceAsync(context.ToDelegatedUser(), request, cancellationToken).ConfigureAwait(false);
            if (page.ImportJobId != job.ImportJobId || (job.AuthorityImportAuthorizationId is { } bound && page.ImportAuthorizationId != bound))
            {
                throw new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false);
            }

            items.AddRange(page.Items);
            items.ObserveApprovedItemCount(page.ApprovedItemCount);
            items.ObserveAuthorizationState(page);
            offset = page.NextOffset is { } n && n > next ? n : null;
        }

        return items;
    }

    /// <summary>
    /// Fourth AI review F1 (b): the Authority's evidence of one item of the job, as the user: the one-item page at the item's Authority ordinal
    /// (<paramref name="itemOrdinal"/>, the ordinal its evidence carried), checked against the bound job and authorization as
    /// <see cref="EvidenceAsync"/> does. Null when that page does not hold the item (fifth AI review F1-1: a page that holds another item is
    /// treated as unreadable, never answered by a scan of every page, since the caller holds the organization's import lock; the row then stays
    /// a data error that holds its key, fail closed, and the job's next step, its end or the sweeper derive a commit from the full evidence).
    /// </summary>
    public async Task<AuthorityImportItemEvidence?> ItemEvidenceAsync(RequestContext context, ImportJob job, int itemOrdinal, string itemPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(job);
        var page = await authority.GetEvidenceAsync(context.ToDelegatedUser(), new AuthorityImportEvidenceRequest(job.TenantId, job.ImportJobId, Math.Max(itemOrdinal, 0), 1), cancellationToken).ConfigureAwait(false);
        if (page.ImportJobId != job.ImportJobId || (job.AuthorityImportAuthorizationId is { } bound && page.ImportAuthorizationId != bound))
        {
            throw new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false);
        }

        return page.Items.Count == 1 && page.Items[0].ItemPath == itemPath ? page.Items[0] : null;
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 4; §3.9): stages, in <paramref name="scope"/>, the duplicate-ledger entry of every item the Authority's
    /// evidence shows committed under this import (<c>FirstContentCommittedUnderImport</c>; the record id is the evidence's, the deterministic
    /// derived id) from the keyed source-key MAC stored on its row at approval, and, when any item is committed, the source digest entry from the
    /// job's stored keyed source digest. It needs neither the source, nor the job seed, nor the MAC key, so a crash between a record's commit and
    /// its ledger entry is repaired by a later step, the job's end, a cancellation, a stop, the sweeper's expiry or its later reconciliation,
    /// before or after the source is erased. Inserts are idempotent (an identical entry, of this or another import, is kept). It creates no
    /// record and calls nothing. The caller holds the organization's import lock and commits. Returns the number of entries staged.
    /// </summary>
    public static async Task<int> StageLedgerEntriesAsync(IBusinessScope scope, ImportJob job, IEnumerable<ImportJobRow> rows, IReadOnlyCollection<AuthorityImportItemEvidence> evidence, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(evidence);
        if (!job.DuplicateDetectionEnabled)
        {
            return 0;
        }

        var committed = evidence.Where(e => e.FirstContentCommittedUnderImport).ToDictionary(e => e.ItemPath, StringComparer.Ordinal);
        if (committed.Count == 0)
        {
            return 0;
        }

        var staged = 0;
        foreach (var row in rows.Where(r => r.ImportJobId == job.ImportJobId && r.SourceKeyMacHex is { Length: 64 } && r.DuplicateMacKeyVersion is >= 1).OrderBy(r => r.ItemOrdinal))
        {
            if (committed.TryGetValue(row.ItemPath, out var item))
            {
                await scope.AddImportDuplicateKeyIfAbsentAsync(new ImportDuplicateKey
                {
                    ImportDuplicateKeyId = Guid.CreateVersion7(), TenantId = job.TenantId, TargetFormDefinitionId = row.ItemFormDefinitionId, DuplicateKeyKindName = ImportDuplicateKeyKinds.RecordKey,
                    DuplicateMacKeyVersion = row.DuplicateMacKeyVersion!.Value, SourceKeyMacHex = row.SourceKeyMacHex!, ImportJobId = job.ImportJobId, FormRecordId = item.FormRecordId,
                    DuplicateKeyCreatedOn = now,
                }, cancellationToken).ConfigureAwait(false);
                staged++;
            }
        }

        if (job.SourceKeyedDigestHex is { Length: 64 } sourceDigest && job.SourceDigestMacKeyVersion is { } sourceVersion)
        {
            await scope.AddImportDuplicateKeyIfAbsentAsync(new ImportDuplicateKey
            {
                ImportDuplicateKeyId = Guid.CreateVersion7(), TenantId = job.TenantId, TargetFormDefinitionId = job.TargetFormDefinitionId, DuplicateKeyKindName = ImportDuplicateKeyKinds.SourceDigest,
                DuplicateMacKeyVersion = sourceVersion, SourceKeyMacHex = sourceDigest, ImportJobId = job.ImportJobId, DuplicateKeyCreatedOn = now,
            }, cancellationToken).ConfigureAwait(false);
            staged++;
        }

        return staged;
    }

    /// <summary>
    /// Review minor 1: whether the job's stored duplicate-ledger evidence is whole, read over <b>all</b> of its rows: exactly the number of rows
    /// frozen with the approval (<see cref="ImportJob.ApprovedKeyedItemCount"/>) hold a MAC, and the job its keyed source digest. A row whose MAC
    /// was removed, or a MAC planted on another row, outside the runtime role is detected here. A stored MAC <i>rewritten</i> to another value
    /// cannot be detected without the source (which the cleanup paths do not read); for an item not yet committed the pre-commit check
    /// recomputes it from the source and stops the job. Without duplicate detection, or before approval, there is nothing to check.
    /// </summary>
    public static bool LedgerEvidenceIntact(ImportJob job, IReadOnlyCollection<ImportJobRow> rows)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(rows);
        if (!job.DuplicateDetectionEnabled || job.AuthorityImportAuthorizationId is null)
        {
            return true;
        }

        var stored = rows.Count(r => r.ImportJobId == job.ImportJobId && r.SourceKeyMacHex is { Length: 64 } && r.DuplicateMacKeyVersion is >= 1);
        return job.ApprovedKeyedItemCount is { } expected && stored == expected && job.SourceKeyedDigestHex is { Length: 64 } && job.SourceDigestMacKeyVersion is >= 1;
    }

    /// <summary>
    /// Whether <paramref name="evidence"/> is the job's complete evidence: read through <see cref="EvidenceAsync"/>, and holding exactly the
    /// approved item count every page reported, as distinct items (third AI review minor 6; an approved job has at least one approved item, so an
    /// empty list, or a list that was not read from the Authority, is never complete). Only then are the outcomes marked evidence-derived.
    /// </summary>
    public static bool IsCompleteEvidence(ImportJob job, IReadOnlyCollection<AuthorityImportItemEvidence> evidence)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(evidence);
        return job.AuthorityImportAuthorizationId is null || evidence is ImportEvidenceItems { IsComplete: true };
    }

    /// <summary>
    /// WP-0 §3.14 (late outcome reconciliation): whether an approved job ended without its outcomes having been derived from the Authority's
    /// complete evidence (its evidence read failed at the stop). Its row outcomes and counts are then provisional — a record committed just before
    /// the stop may still show as not started — until the sweeper reads the evidence and corrects them.
    /// </summary>
    public static bool OutcomesProvisional(ImportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return ImportJobStates.IsTerminal(job.ImportJobState) && job.AuthorityImportAuthorizationId is not null && job.OutcomeEvidenceReadOn is null;
    }

    /// <summary>
    /// Third AI review minor 4: whether a job's provisional outcomes will never be corrected automatically, because its evidence reconciliation
    /// stopped on an integrity failure (the Authority's evidence is not the job's; an incident was recorded). Not an outage.
    /// </summary>
    public static bool OutcomesCorrectionStopped(ImportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return OutcomesProvisional(job) && job.EvidenceReconciliationStoppedOn is not null;
    }

    /// <summary>
    /// The row outcome changes a late reconciliation may make on a job that has already ended: only toward the evidence's "the record exists" outcomes
    /// (a not-started item that the Authority shows registered, committed under the import or committed otherwise; a registered item that the
    /// Authority shows committed). Never away from <c>Committed</c> and never toward <c>NotStarted</c>. A business-derived <c>DataError</c>
    /// (refused before or by the create path) stays one, unless the Authority shows the record committed under this import: then it is
    /// <c>Committed</c>, as the job's end derives it (<see cref="OutcomeOf"/>; third AI review minor 3: the late correction agrees with the end).
    /// </summary>
    public static bool IsEvidenceCorrection(string recordedOutcome, string derivedOutcome) =>
        recordedOutcome == derivedOutcome
        || (recordedOutcome == ImportRowOutcomes.NotStarted && derivedOutcome is ImportRowOutcomes.RegisteredNotCommitted or ImportRowOutcomes.ChangedOutsideImport or ImportRowOutcomes.Committed)
        || (recordedOutcome == ImportRowOutcomes.RegisteredNotCommitted && derivedOutcome is ImportRowOutcomes.ChangedOutsideImport or ImportRowOutcomes.Committed)
        || (recordedOutcome == ImportRowOutcomes.DataError && derivedOutcome == ImportRowOutcomes.Committed);

    /// <summary>
    /// Applies <paramref name="evidence"/> to <paramref name="rows"/> (outcomes, committed document versions, the report codes) and returns the
    /// evidence-derived counts. When the job ends (<paramref name="correctionOnly"/> false) every derived outcome is taken; the sweeper's late
    /// reconciliation of a job that ended without evidence takes only <see cref="IsEvidenceCorrection"/> changes. <paramref name="now"/>, when
    /// given, stamps the rows that changed.
    /// </summary>
    public static ImportEvidenceTotals ApplyEvidence(IReadOnlyList<ImportJobRow> rows, IReadOnlyCollection<AuthorityImportItemEvidence> evidence, bool correctionOnly, DateTimeOffset? now)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(evidence);
        var byPath = evidence.ToDictionary(e => e.ItemPath, StringComparer.Ordinal);
        var documentsMissing = 0;
        var quarantinedHeads = 0;
        var committedDocuments = 0;
        var correctedRows = 0;
        foreach (var row in rows.Where(r => r.RowOutcomeCode is not (ImportRowOutcomes.Invalid or ImportRowOutcomes.Excluded)))
        {
            var item = byPath.GetValueOrDefault(row.ItemPath);
            var derived = OutcomeOf(item, row.RowOutcomeCode);
            if (correctionOnly && !IsEvidenceCorrection(row.RowOutcomeCode, derived))
            {
                derived = row.RowOutcomeCode;
            }

            var changed = derived != row.RowOutcomeCode;
            if (changed)
            {
                correctedRows++;
                row.RowOutcomeCode = derived;
            }

            var issues = ImportRowIssues.Parse(row.RowIssueCodesJson);
            var codes = issues.Codes.ToList();
            var documentVersions = row.CommittedDocumentVersionCount;
            if (item is { FirstContentCommittedUnderImport: true } && row.RowOutcomeCode == ImportRowOutcomes.Committed)
            {
                // Seventh AI review F3: the Authority's immutable approved document entry count of the item (never the BusinessDb row's).
                // Eighth AI review 2: an Authority that does not send it (an older deployment) makes the evidence incomplete (the job never
                // ends Completed and its outcomes stay provisional); the row's count then only labels the report.
                var expected = item.ApprovedDocumentEntryCount ?? row.DocumentEntryCount;
                documentVersions = Math.Min(item.AttachmentVersions.Sum(a => a.AttachmentVersionNumber), expected);
                committedDocuments += documentVersions;
                if (documentVersions < expected)
                {
                    documentsMissing += expected - documentVersions;
                    codes.Add(DocumentVersionsNotImported);
                }
            }

            if (item is { ContentHeadQuarantined: true })
            {
                quarantinedHeads++;
                codes.Add(ContentHeadQuarantined);
            }

            var json = (issues with { Codes = codes.Distinct(StringComparer.Ordinal).ToList() }).Serialize();
            if (changed || json != row.RowIssueCodesJson || documentVersions != row.CommittedDocumentVersionCount)
            {
                row.RowIssueCodesJson = json;
                row.CommittedDocumentVersionCount = documentVersions;
                if (now is { } stamp)
                {
                    row.RowModifiedOn = stamp;
                }
            }
        }

        return new ImportEvidenceTotals(
            rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.Committed),
            rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.RegisteredNotCommitted),
            rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.NotStarted),
            rows.Sum(r => ImportRowIssues.Parse(r.RowIssueCodesJson).RejectedAttachmentOrdinals?.Count ?? 0),
            committedDocuments, documentsMissing, quarantinedHeads, correctedRows);
    }

    public static string OutcomeOf(AuthorityImportItemEvidence? evidence, string currentOutcome)
    {
        if (evidence is null)
        {
            return currentOutcome is ImportRowOutcomes.Valid ? ImportRowOutcomes.NotStarted : currentOutcome;
        }

        if (evidence.FirstContentCommittedUnderImport)
        {
            return ImportRowOutcomes.Committed;
        }

        if (evidence.CommittedContentRevision > 0)
        {
            return ImportRowOutcomes.ChangedOutsideImport;
        }

        if (evidence.Registered)
        {
            return ImportRowOutcomes.RegisteredNotCommitted;
        }

        return currentOutcome == ImportRowOutcomes.DataError ? ImportRowOutcomes.DataError : ImportRowOutcomes.NotStarted;
    }

    /// <summary>
    /// Applies the evidence to the job's rows and counts, writes the encrypted execution report and moves the job to <paramref name="terminalState"/>
    /// (Completed is downgraded to PartiallyCompleted when any item or document did not make it, and becomes Quarantined when the Authority
    /// quarantined the content head of an imported record). Notifies the importer and audits.
    /// <para>
    /// Documents (AI review m4): an item's committed document versions are the version numbers of the attachment leaves in its accepted head
    /// (Authority evidence), at most the versions approved for it: the item's approved document entry count as the Authority holds it
    /// (<c>import_authorization_items.document_entry_count</c>, immutable, returned with its evidence; seventh AI review F3), on every path
    /// that ends a job or corrects its outcomes, so a BusinessDb rewrite of the rows' counts never decides between Completed and
    /// PartiallyCompleted.
    /// </para>
    /// <para>
    /// Late outcome reconciliation (WP-0 §3.14): with the Authority's complete evidence the job's <c>outcome_evidence_read_on</c> is set in the same
    /// transaction; without it (the evidence read failed at a stop) the outcomes stay provisional, the report labels them so, and the sweeper
    /// corrects them from the evidence later.
    /// </para>
    /// </summary>
    /// <param name="evidenceIntegrityFailed">The evidence read failed an integrity verification (third AI review minor 4): the caller recorded the
    /// incident; the job's evidence reconciliation is marked stopped in the terminal transaction, so the sweeper does not retry it, provided the
    /// revocation is confirmed (sixth AI review m2; otherwise the sweeper revokes the job's authorization by job first).</param>
    /// <param name="revocationConfirmed">The Authority confirmed the revocation of the job's import authorization before
    /// <paramref name="evidence"/> was read (fifth AI review F1-4). Only then is the evidence final: a first content commit is accepted only under
    /// a live authorization, so none can follow it. Otherwise (a stop or an expiry whose revocation failed or whose outcome is unknown; the
    /// default, fail closed) the committed records the evidence shows get their ledger entries, but neither the ledger nor the outcomes are
    /// marked reconciled: the job stays a holder of its keys and its outcomes provisional until the sweeper has revoked as the workload and read
    /// the evidence again.</param>
    public async Task FinalizeAsync(RequestContext? context, Guid importJobId, Guid tenantId, Guid requesterUserId, IReadOnlyList<AuthorityImportItemEvidence> evidence, string terminalState, string? reasonCode, CancellationToken cancellationToken,
        bool evidenceIntegrityFailed = false, bool revocationConfirmed = false)
    {
        ImportJob? job;
        List<ImportJobRow> rows;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            job = await scope.FindImportJobAsync(tenantId, requesterUserId, importJobId, cancellationToken).ConfigureAwait(false);
            if (job is null || ImportJobStates.IsTerminal(job.ImportJobState))
            {
                return;
            }

            rows = await scope.GetImportJobRowsAsync(importJobId, cancellationToken).ConfigureAwait(false);
        }

        // Final AI review F4 (b): the reason the caller ended the job with (for example IMPORT_EXPIRED) stays the job's last error code even when
        // the state reason becomes CONTENT_HEAD_QUARANTINED below, so a job that ended through the expiry is still erased at once.
        var requestedReasonCode = reasonCode;
        var totals = ApplyEvidence(rows, evidence, correctionOnly: false, now: null);
        var committed = totals.CommittedItemCount;
        var rejectedDocuments = totals.RejectedDocumentCount;
        var committedDocuments = totals.CommittedDocumentVersionCount;
        var incomplete = rows.Any(r => r.RowOutcomeCode is ImportRowOutcomes.DataError or ImportRowOutcomes.RegisteredNotCommitted or ImportRowOutcomes.NotStarted or ImportRowOutcomes.ChangedOutsideImport)
            || rejectedDocuments > 0 || totals.DocumentVersionsMissing > 0 || evidence.Any(e => e.ApprovedDocumentEntryCount is null)
            // C-221 (delta review M1): the central guard. An approved job is never ended Completed without its complete Authority evidence read
            // after a confirmed revocation, whichever path asks for it: its outcomes would otherwise come from BusinessDb rows (a rewritten row
            // reads as committed, a quarantined head is missed). Callers defer the end when the evidence could not be read at all; evidence that
            // was read but is incomplete ends the job PartiallyCompleted with provisional outcomes, which the sweeper's queue reconciles or
            // escalates (EvidenceIncomplete).
            || (job.AuthorityImportAuthorizationId is not null && !(revocationConfirmed && IsCompleteEvidence(job, evidence)))
            // BL-DOCSEC-01 DS-2a review M1 (owner decision): a partial package's import is never complete. The Authority's withheld count
            // decides; the job's dry-run hint can only make the outcome partial, never complete.
            || (evidence as ImportEvidenceItems)?.SourceWithheldDocumentCount > 0 || (evidence as ImportEvidenceItems)?.SourceExcludedChallengedRecordCount > 0 || job.SourceWithheldDocumentCount > 0;
        var to = terminalState == ImportJobStates.Completed && incomplete ? ImportJobStates.PartiallyCompleted : terminalState;
        if (totals.QuarantinedHeadCount > 0 && to is ImportJobStates.Completed or ImportJobStates.PartiallyCompleted)
        {
            // The Authority holds an imported record's content head in quarantine (an integrity incident on that record): the import does not
            // claim success for it; the report names the rows (CONTENT_HEAD_QUARANTINED).
            to = ImportJobStates.Quarantined;
            reasonCode = ContentHeadQuarantined; // final AI review F4 (b): also when the job ended through the expiry
        }

        // WP-0 §3.14 (late outcome reconciliation): an approved job that ends without the Authority's evidence (its read failed at the stop) has
        // provisional outcomes; its report labels them so, and the sweeper derives them from the evidence later.
        var evidenceRead = job.AuthorityImportAuthorizationId is not null && revocationConfirmed && IsCompleteEvidence(job, evidence);
        var report = ImportReportWriter.Write(rows, provisional: job.AuthorityImportAuthorizationId is not null && !evidenceRead);
        int reportSequence;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            reportSequence = (await scope.GetImportJobPartsAsync(importJobId, cancellationToken).ConfigureAwait(false)).Count(p => p.PartContentKindName == ImportPartKinds.Report) + 1;
        }

        try
        {
            await sources.WriteReportAsync(job, ImportReportKinds.Execution, reportSequence, report, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or Documents.Ports.EncryptionUnavailableException)
        {
            // The terminal state does not wait for the report; the counts below still come from the evidence (the report can be rebuilt).
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (job.DuplicateDetectionEnabled)
            {
                // The ledger entries below are written under the organization's import lock, as every ledger write is (taken first).
                await scope.AcquireImportOrganizationLockAsync(tenantId, cancellationToken).ConfigureAwait(false);
            }

            var tracked = await scope.FindImportJobAsync(tenantId, requesterUserId, importJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is null || ImportJobStates.IsTerminal(tracked.ImportJobState))
            {
                return;
            }

            var now = clock.GetUtcNow();
            var storedRows = await scope.GetImportJobRowsAsync(importJobId, cancellationToken).ConfigureAwait(false);

            // Owner decision 2026-11-29 (item 4): whatever ends the job (completion, cancellation, a stop, the sweeper's expiry), the ledger
            // entry of every record the evidence shows committed by this import is written in the same transaction as the terminal state, from
            // the MACs stored at approval. Without complete evidence (the Authority could not be read), or with stored evidence that is not whole
            // (review minor 1: the job still ends; the sweeper's reconciliation then records the integrity incident and keeps the ledger
            // unreconciled, so other imports of these keys keep treating the job's rows as possible commits), it is not marked reconciled.
            if (tracked.DuplicateDetectionEnabled && tracked.AuthorityImportAuthorizationId is not null && IsCompleteEvidence(tracked, evidence) && LedgerEvidenceIntact(tracked, storedRows))
            {
                await StageLedgerEntriesAsync(scope, tracked, storedRows, evidence, now, cancellationToken).ConfigureAwait(false);
                if (revocationConfirmed)
                {
                    tracked.LedgerReconciledOn = now; // fifth AI review F1-4: only final evidence reconciles the ledger
                }
            }

            foreach (var stored in storedRows)
            {
                var updated = rows.First(r => r.ImportJobRowId == stored.ImportJobRowId);
                if (stored.RowOutcomeCode != updated.RowOutcomeCode && stored.RowOutcomeCode != ImportRowOutcomes.Committed)
                {
                    stored.RowOutcomeCode = updated.RowOutcomeCode;
                    stored.RowModifiedOn = now;
                }

                if (stored.RowIssueCodesJson != updated.RowIssueCodesJson || stored.CommittedDocumentVersionCount != updated.CommittedDocumentVersionCount)
                {
                    stored.RowIssueCodesJson = updated.RowIssueCodesJson;
                    stored.CommittedDocumentVersionCount = updated.CommittedDocumentVersionCount;
                    stored.RowModifiedOn = now;
                }
            }

            tracked.CommittedItemCount = committed;
            tracked.RegisteredOnlyItemCount = totals.RegisteredOnlyItemCount;
            tracked.NotStartedItemCount = totals.NotStartedItemCount;
            tracked.RejectedDocumentCount = rejectedDocuments;
            tracked.CommittedDocumentVersionCount = committedDocuments;
            if (tracked.AuthorityImportAuthorizationId is not null && revocationConfirmed && IsCompleteEvidence(tracked, evidence))
            {
                tracked.OutcomeEvidenceReadOn = now;
            }
            else if (tracked.AuthorityImportAuthorizationId is not null && evidenceIntegrityFailed && revocationConfirmed)
            {
                // Sixth AI review m2: only once the job's own authorization is known revoked (or absent at the Authority). Otherwise the job
                // stays in the sweeper's queue, which revokes it by job before it marks the reconciliation stopped.
                tracked.EvidenceReconciliationStoppedOn = now;

                // C-221 (owner condition on the duplicate-ledger residual: observable and auditable): the job keeps holding its keys until an
                // operator resolves it (Phase C16); the event sits beside the integrity incident the caller records.
                Record(scope, null, tracked, AuditActions.ImportReconciliationUnresolved, "an ended import could not be reconciled from the Authority's evidence; its source record keys stay held",
                    new { importJobId, conditionCode = "IntegrityStopped", attemptCount = tracked.EvidenceReconciliationAttemptCount }, "Failed");
            }

            if ((requestedReasonCode ?? reasonCode) is { } lastError)
            {
                tracked.LastErrorCode = lastError;
            }

            ImportJobLifecycle.Move(tracked, to, now, reasonCode);
            var action = to switch
            {
                ImportJobStates.Completed => AuditActions.ImportCompleted,
                ImportJobStates.PartiallyCompleted => AuditActions.ImportPartiallyCompleted,
                ImportJobStates.Cancelled => AuditActions.ImportCancelled,
                ImportJobStates.Quarantined => AuditActions.ImportQuarantined,
                ImportJobStates.Stale => AuditActions.ImportStale,
                _ => reasonCode == ImportErrorCodes.Expired ? AuditActions.ImportExpired : AuditActions.ImportFailed,
            };
            Record(scope, context, tracked, action, "import ended", new
            {
                importJobId, committedItemCount = committed, dataErrorItemCount = rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.DataError), rejectedDocumentCount = rejectedDocuments, reasonCode,
                withheldDocumentCount = Math.Max((evidence as ImportEvidenceItems)?.SourceWithheldDocumentCount ?? 0, tracked.SourceWithheldDocumentCount),
                excludedChallengedRecordCount = (evidence as ImportEvidenceItems)?.SourceExcludedChallengedRecordCount ?? 0,
            }, to is ImportJobStates.Completed or ImportJobStates.PartiallyCompleted or ImportJobStates.Cancelled ? "Success" : "Denied");
            if (to != ImportJobStates.Cancelled)
            {
                await NotificationWriter.RecordForImportAsync(scope, tracked.TenantId, tracked.RequestedByUserId,
                    to is ImportJobStates.Completed or ImportJobStates.PartiallyCompleted ? NotificationKinds.ImportCompleted : NotificationKinds.ImportFailed, importJobId, now, cancellationToken).ConfigureAwait(false);
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>An IMPORT_* audit event: the user's own context, or a service event for the sweeper (ids, counts and codes only).</summary>
    public void Record(IBusinessScope scope, RequestContext? context, ImportJob job, string action, string description, object metadata, string outcome = "Success")
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(job);
        if (context is not null)
        {
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, action, description, formDefinitionId: job.TargetFormDefinitionId, targetEntityType: "ImportJob", targetEntityId: job.ImportJobId,
                metadata: metadata, outcome: outcome);
            return;
        }

        scope.AddAuditEvent(new AuditEvent
        {
            AuditEventId = Guid.CreateVersion7(),
            TenantId = job.TenantId,
            EventOccurredOn = clock.GetUtcNow(),
            EventCategory = AuditCategories.Record,
            EventAction = action,
            EventOutcome = outcome,
            ActorUserId = null,
            ActorType = "Service",
            FormDefinitionId = job.TargetFormDefinitionId,
            TargetEntityType = "ImportJob",
            TargetEntityId = job.ImportJobId,
            CorrelationIdentifier = Guid.CreateVersion7(),
            EventDescription = description,
            EventMetadataJson = JsonSerializer.Serialize(metadata, Json),
            EventSchemaVersion = 1,
        });
    }
}

/// <summary>The evidence-derived counts of a job's rows (<see cref="ImportEvidenceReconciler.ApplyEvidence"/>), and how many row outcomes changed.</summary>
public sealed record ImportEvidenceTotals(int CommittedItemCount, int RegisteredOnlyItemCount, int NotStartedItemCount, int RejectedDocumentCount, int CommittedDocumentVersionCount,
    int DocumentVersionsMissing, int QuarantinedHeadCount, int CorrectedRowCount);

/// <summary>
/// The evidence items of one job as <see cref="ImportEvidenceReconciler.EvidenceAsync"/> read them from the Authority, with the approved item count
/// its pages reported (third AI review minor 6). Complete only when every page reported the same count and the items are exactly that many
/// distinct item paths.
/// </summary>
#pragma warning disable CA1710 // An evidence list: the name says what it holds.
public sealed class ImportEvidenceItems : List<AuthorityImportItemEvidence>
#pragma warning restore CA1710
{
    private bool consistent = true;

    /// <summary>The approved item count the Authority reported (null before the first page).</summary>
    public int? ApprovedItemCount { get; private set; }

    public bool IsComplete => consistent && ApprovedItemCount is > 0 && Count == ApprovedItemCount && this.Select(e => e.ItemPath).Distinct(StringComparer.Ordinal).Count() == Count
        && this.All(e => e.ApprovedDocumentEntryCount is not null); // eighth AI review 2: an evidence item without its approved document count is incomplete

    /// <summary>
    /// Sixth AI review m1/m4: when the Authority revoked the job's authorization, as the <b>first</b> evidence page states it (null when not
    /// revoked then; seventh AI review F2), and the first reason it keeps. Read from the Authority's evidence, never from BusinessDb.
    /// </summary>
    public DateTimeOffset? AuthorizationRevokedOn { get; private set; }

    /// <summary>Sixth AI review m1: the first revocation reason the Authority holds (null when not revoked).</summary>
    public string? AuthorizationRevocationReasonCode { get; private set; }

    /// <summary>Sixth AI review: the authorization's expiry as the Authority holds it (from the first page).</summary>
    public DateTimeOffset? AuthorizationExpiresOn { get; private set; }

    private bool authorizationObserved;

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1/m1: the document versions the import's archive source withheld, as the Authority holds them with the
    /// authorization (its own publication's count, never BusinessDb). Above zero the import's outcome is never Completed.
    /// </summary>
    public int SourceWithheldDocumentCount { get; private set; }

    /// <summary>BL-DOCSEC-01 DS-2a (C-255): the challenged records the source export left out, as the Authority holds them; above zero the outcome is never Completed.</summary>
    public int SourceExcludedChallengedRecordCount { get; private set; }

    internal void ObserveAuthorizationState(AuthorityImportEvidence page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (authorizationObserved)
        {
            // Seventh AI review F2: only the first page's statement is kept. A revocation that first appears on a later page happened while the
            // earlier pages were being read, so they may predate a late first commit; the evidence is final only when its first page already
            // states the revocation (a caller that needs it final revokes, idempotently, and reads again).
            return;
        }

        authorizationObserved = true;
        SourceWithheldDocumentCount = page.SourceWithheldDocumentCount;
        SourceExcludedChallengedRecordCount = page.SourceExcludedChallengedRecordCount;
        AuthorizationRevokedOn = page.RevokedOn;
        AuthorizationRevocationReasonCode = page.RevokedOn is null ? null : page.RevocationReasonCode;
        AuthorizationExpiresOn = page.ExpiresOn;
    }

    internal void ObserveApprovedItemCount(int approvedItemCount)
    {
        if (ApprovedItemCount is { } seen && seen != approvedItemCount)
        {
            consistent = false;
        }

        ApprovedItemCount ??= approvedItemCount;
    }
}
