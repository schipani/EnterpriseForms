using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.SecurityOperations;

namespace EnterpriseForms.Application.Features.Imports.Sweeping;

/// <summary>
/// What one sweep did. Every failure is confined to its job and counted (third AI review M-B): <c>ExpiryFailures</c>, <c>OpenJobLedgerFailures</c>,
/// <c>EvidenceReconciliationFailures</c> (also counted on the job) and <c>ErasureFailures</c>; <c>EvidenceReconciliationsStopped</c> counts jobs
/// whose reconciliation stopped on an integrity failure (minor 4); <c>UnexpectedJobFailures</c> counts the failures among them that are none of
/// the expected outage, store or integrity kinds (the Worker logs it as a warning); fourth AI review F7: <c>UnexpectedFailures</c> names each of
/// them — the job, the sweep phase and the exception's type name, never its message or any payload — and the Worker logs one warning per job.
/// Sixth AI review m6: <c>RevocationEscalations</c> names each job whose revocation the sweeper has failed to confirm for
/// <see cref="ImportSweeperService.RevocationEscalationAttempts"/> consecutive attempts, then again at twice, four times, ... as many (seventh AI
/// review: a doubling interval, since a stop may wait for the Authority's expiry); the Worker logs one warning per job (identifiers, phase,
/// failure kind and attempt count only).
/// </summary>
public sealed record ImportSweepResult(int ExpiredJobs, int ErasedJobs, int ErasureFailures, int LedgerReconciledJobs = 0, int OpenJobLedgersStaged = 0, int EvidenceReconciliationFailures = 0,
    int OutcomesReconciledJobs = 0, int ExpiryFailures = 0, int OpenJobLedgerFailures = 0, int EvidenceReconciliationsStopped = 0, int UnexpectedJobFailures = 0,
    IReadOnlyList<ImportSweepUnexpectedFailure>? UnexpectedFailures = null, IReadOnlyList<ImportSweepRevocationEscalation>? RevocationEscalations = null)
{
    /// <summary>Whether the sweep did or failed anything worth a log line.</summary>
    public bool AnyActivity => ExpiredJobs + ErasedJobs + ErasureFailures + LedgerReconciledJobs + OpenJobLedgersStaged + EvidenceReconciliationFailures + OutcomesReconciledJobs + ExpiryFailures
        + OpenJobLedgerFailures + EvidenceReconciliationsStopped + UnexpectedJobFailures > 0;
}

/// <summary>
/// Phase C16: the result of an operator release: the items the Authority shows committed under the import, the ledger entries written from
/// their stored MACs, the committed items without a stored MAC (counted, never guessed), and whether nothing was held any more.
/// </summary>
public sealed record ImportKeyRelease(Guid ImportJobId, int CommittedItemCount, int LedgerEntryCount, int CommittedWithoutStoredKeyCount, bool AlreadyResolved);

/// <summary>Fourth AI review F7: one unexpected per-job sweeper failure (identifiers and the exception's type name only; no message, no payload).</summary>
public sealed record ImportSweepUnexpectedFailure(Guid ImportJobId, string SweepPhaseName, string ExceptionTypeName);

/// <summary>
/// Sixth AI review m6: a job whose revocation the sweeper could not confirm for <paramref name="AttemptCount"/> consecutive attempts
/// (<paramref name="FailureKindName"/> is <see cref="ImportSweepPhases.RevocationNotConfirmed"/> or an exception's type name; no message, no payload).
/// </summary>
public sealed record ImportSweepRevocationEscalation(Guid ImportJobId, string SweepPhaseName, string FailureKindName, int AttemptCount);

/// <summary>Fourth AI review F7: the sweep phases an unexpected failure is reported for.</summary>
public static class ImportSweepPhases
{
    public const string Expiry = "Expiry";
    public const string OpenJobLedger = "OpenJobLedger";
    public const string EvidenceReconciliation = "EvidenceReconciliation";
    public const string Erasure = "Erasure";

    /// <summary>Sixth AI review m6: the phase of a revocation escalation.</summary>
    public const string RevocationConfirmation = "RevocationConfirmation";

    /// <summary>Sixth AI review m6: the failure kind of a revocation the Authority did not confirm (an outage or another refusal).</summary>
    public const string RevocationNotConfirmed = "RevocationNotConfirmed";

    /// <summary>Final AI review F3: the failure kind of evidence that is not complete although the revocation is confirmed.</summary>
    public const string EvidenceIncomplete = "EvidenceIncomplete";

    /// <summary>C-221: the condition of an unreconciled job whose revocation is confirmed but whose evidence or ledger write failed (an outage).</summary>
    public const string EvidenceUnavailable = "EvidenceUnavailable";

    /// <summary>C-221: the condition of a job whose evidence reconciliation stopped on an integrity failure (operator resolution, Phase C16).</summary>
    public const string IntegrityStopped = "IntegrityStopped";
}

/// <summary>
/// Phase C13 WP3 (WP-0 §3.12 "Retention", §4): the Worker's import sweeper. It makes no user decision: it revokes the Authority import
/// authorization of an expired or abandoned job with the business workload credential (revoke only), derives the final report from the
/// Authority evidence read as the workload, and erases the artifacts — source parts, reports and the sealed seed — 7 days after a job is
/// terminal (immediately for a job abandoned before approval): blobs deleted, wrapped data keys and the sealed seed erased. Job metadata and
/// the duplicate ledger stay (retention is Phase C16).
/// <para>
/// Owner decision 2026-11-29 (item 4): a terminal job with duplicate detection whose ledger was not reconciled when it ended (the Authority's
/// evidence could not be read) is reconciled here from the workload's evidence and the MACs stored on its rows at approval: the entry of every
/// record committed by the import is written, before or after its artifacts are erased (erasure does not wait for it and it does not need the
/// source, the seed or the MAC key). It creates no record and uses only the business workload evidence path.
/// </para>
/// <para>
/// Duplicate-ledger review corrections: an open job whose step lease expired without being released (a crashed step) has the ledger entries
/// of its committed records staged from the same evidence and stored MACs, which bounds the time a committed record lacks its entry (M2 b;
/// the job is not changed, its expired lease is released). Every job's work is isolated: a failure of one job (an outage, a busy organization
/// lock, an integrity failure) never ends the sweep for the others (M3 c); a failed reconciliation is counted on the job, and the least recently
/// attempted jobs are taken first (M3 a); an integrity failure records the existing integrity incident (M3 b; one active incident absorbs
/// repeats). After erasure, the stored MACs of a reconciled job's rows that did not commit are cleared (minor 5, data minimization).
/// </para>
/// <para>
/// Third AI review: (M-B) every exception of one job other than a requested cancellation — an outage, a store failure such as a concurrency
/// conflict on the job revision or a guard refusal, an integrity failure or anything unexpected — is confined to that job in every loop and
/// counted (a failed reconciliation is also counted on the job, so it cannot stay at the head of the queue); store failures are recognised by
/// type name, as <c>FieldProtectionMigrationService</c> does, so no other catch site changes. (M-A) The erasure's final update loads the job
/// first (its revision fences a concurrent late correction) and only then checks that no part is left. (minor 4) An integrity failure of a
/// reconciliation records the incident once and marks the job's reconciliation stopped; it leaves the queue.
/// </para>
/// <para>
/// Late outcome reconciliation (WP-0 §3.6 "Evidence-derived results", §3.14): an approved job that ended without readable Authority evidence
/// (its outcomes are provisional) has its row outcomes, counts and execution report derived from the workload's evidence in the same pass,
/// whether or not it uses duplicate detection: only evidence-driven corrections are taken (toward a registered or committed record, never away
/// from <c>Committed</c>), the corrected report is written first while the artifacts exist (after erasure the corrected rows and counts stay
/// readable through the job API and no report is served), and an <c>IMPORT_OUTCOMES_RECONCILED</c> event records it (ids and counts only).
/// </para>
/// </summary>
public sealed class ImportSweeperService(IBusinessStore store, IImportAuthorizationAuthority authority, ImportEvidenceReconciler reconciler, ImportSourceStore sources, ISecurityIncidentRecorder incidents, TimeProvider clock, ImportOptions options)
{
    /// <summary>The incident detection source of the sweeper's integrity failures.</summary>
    public const string DetectionSource = "ImportSweeper";

    /// <summary>
    /// Sixth AI review m6: consecutive failed reconciliation attempts of a job whose revocation was not confirmed (the job's attempt counter)
    /// after which, and every as many attempts after that, a warning names the job.
    /// </summary>
    public const int RevocationEscalationAttempts = 5;

    /// <summary>
    /// Eighth AI review 3: the clock-skew margin past the <b>Authority-held</b> expiry of a job's own authorization (its first evidence page,
    /// read by job as the workload) after which a job whose reconciliation must stop on an integrity failure is marked stopped although the
    /// Authority never answered its revocation. An expired authorization admits nothing and cannot be rebound (a rebind needs a live one), so
    /// nothing it could admit remains. No business-held time (approval, end) is used, so a BusinessDb rewrite can neither shorten the wait nor
    /// end it; while the Authority cannot be read at all, the job stays in the queue (fail closed, escalated).
    /// </summary>
    public static readonly TimeSpan AuthorityExpirySkew = TimeSpan.FromHours(1);

    /// <summary>What one reconciliation pass of a job established before it ended or failed.</summary>
    private sealed class ReconciliationProgress
    {
        /// <summary>Final AI review F3: the job's authorization is known revoked but its evidence is not complete (for example no document count).</summary>
        public bool EvidenceIncomplete { get; set; }

        /// <summary>
        /// The job's own Authority authorization is known revoked: the Authority's evidence states it, or a revocation by job answered (a
        /// revocation of the job whose authorization id is not the bound one revoked the job's own; one refused as absent leaves nothing).
        /// </summary>
        public bool RevocationConfirmed { get; set; }

        /// <summary>C-221: the pass read the job's evidence at least once (else the condition is an evidence outage).</summary>
        public bool EvidenceRead { get; set; }
    }

    public async Task<ImportSweepResult> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var batch = options.SweepBatchSize;
        List<ImportJob> due;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            due = await scope.GetImportJobsDueForSweepAsync(now, now.AddDays(-options.ArtifactRetentionDays), batch, cancellationToken).ConfigureAwait(false);
        }

        var expired = 0;
        var expiryFailures = 0;
        var unexpected = new List<ImportSweepUnexpectedFailure>();
        void Unexpected(ImportJob job, string phase, Exception ex)
        {
            if (!IsExpectedJobFailure(ex))
            {
                unexpected.Add(new ImportSweepUnexpectedFailure(job.ImportJobId, phase, ex.GetType().Name));
            }
        }

        foreach (var job in due.Where(j => !ImportJobStates.IsTerminal(j.ImportJobState) && j.ExpiresOn <= now))
        {
            try
            {
                if (await ExpireAsync(job, cancellationToken).ConfigureAwait(false))
                {
                    expired++;
                }
                else
                {
                    expiryFailures++; // final AI review F1: deferred until the job's evidence can be read completely; retried by the next sweep
                }
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                // Retried by the next sweep; the Authority's own expiry bounds the authorization regardless.
                expiryFailures++;
                Unexpected(job, ImportSweepPhases.Expiry, ex);
            }
        }

        // Review M2 (b): open jobs whose step crashed (an expired, unreleased lease) get the ledger entries of their committed records now.
        var staged = 0;
        var stagingFailures = 0;
        List<ImportJob> crashed;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            crashed = await scope.GetOpenImportJobsWithExpiredLeaseAsync(now, batch, cancellationToken).ConfigureAwait(false);
        }

        foreach (var job in crashed)
        {
            try
            {
                if (await StageOpenJobLedgerAsync(job, cancellationToken).ConfigureAwait(false))
                {
                    staged++;
                }
            }
            catch (ImportIntegrityException ex)
            {
                await IntegrityIncidentAsync(job, ex).ConfigureAwait(false);
                stagingFailures++;
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                // Retried by the next sweep while the lease stays expired; the job's own next step backfills the same entries.
                stagingFailures++;
                Unexpected(job, ImportSweepPhases.OpenJobLedger, ex);
            }
        }

        var reconciled = 0;
        var stopped = 0;
        var outcomesReconciled = 0;
        var reconciliationFailures = 0;
        List<ImportJob> unreconciled;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            unreconciled = await scope.GetImportJobsAwaitingEvidenceReconciliationAsync(batch, cancellationToken).ConfigureAwait(false);
        }

        var escalations = new List<ImportSweepRevocationEscalation>();
        foreach (var job in unreconciled)
        {
            var progress = new ReconciliationProgress();
            string failureKind;
            string? integrityCondition = null;
            try
            {
                var (ledger, outcomes, ledgerBroken) = await ReconcileAsync(job, progress, cancellationToken).ConfigureAwait(false);
                reconciled += ledger ? 1 : 0;
                outcomesReconciled += outcomes ? 1 : 0;
                if (ledgerBroken)
                {
                    // The job's stored duplicate-ledger evidence is not whole (its outcomes may have been corrected in this pass).
                    throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
                }

                if (ledger || outcomes)
                {
                    continue;
                }

                failureKind = progress.EvidenceIncomplete ? ImportSweepPhases.EvidenceIncomplete : ImportSweepPhases.RevocationNotConfirmed;
            }
            catch (ImportIntegrityException ex)
            {
                // Third AI review minor 4: not an outage. The incident is recorded (the recorder folds repeats into one active incident) and the
                // job's reconciliation is marked stopped (it leaves the queue); its ledger stays unreconciled, so its rows keep blocking their
                // keys (fail closed). Sixth AI review m2: it is marked only once the job's own authorization is known revoked, so it never leaves
                // the queue with that authorization live; until then each sweep revokes it by job again.
                await IntegrityIncidentAsync(job, ex).ConfigureAwait(false);
                if (await StopReconciliationAsync(job, progress, cancellationToken).ConfigureAwait(false))
                {
                    stopped++;
                    continue;
                }

                failureKind = ImportSweepPhases.RevocationNotConfirmed;
                integrityCondition = progress.RevocationConfirmed ? ImportSweepPhases.IntegrityStopped : null; // C-221 re-review m-2
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                // Retried by a later sweep: the stored MACs and the Authority's evidence do not expire with the artifacts.
                Unexpected(job, ImportSweepPhases.EvidenceReconciliation, ex);
                failureKind = ex.GetType().Name;
            }

            reconciliationFailures++;
            var condition = integrityCondition ?? (progress.EvidenceIncomplete ? ImportSweepPhases.EvidenceIncomplete
                : progress.EvidenceRead && !progress.RevocationConfirmed ? ImportSweepPhases.RevocationNotConfirmed : ImportSweepPhases.EvidenceUnavailable);
            var attempts = await RecordReconciliationAttemptAsync(job, condition, cancellationToken).ConfigureAwait(false);

            // Sixth AI review m6: a revocation that cannot be confirmed is escalated per job, at RevocationEscalationAttempts attempts and then at
            // each doubling (not each sweep).
            // Final AI review F3: evidence that stays incomplete after the revocation (for example an Authority that omits the document counts)
            // is escalated on the same schedule, with its own failure kind.
            if ((!progress.RevocationConfirmed || progress.EvidenceIncomplete) && attempts is { } count && IsEscalationAttempt(count))
            {
                escalations.Add(new ImportSweepRevocationEscalation(job.ImportJobId,
                    progress.EvidenceIncomplete ? ImportSweepPhases.EvidenceReconciliation : ImportSweepPhases.RevocationConfirmation, failureKind, count));
            }
        }

        var erased = 0;
        var failures = 0;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            due = await scope.GetImportJobsDueForSweepAsync(now, now.AddDays(-options.ArtifactRetentionDays), batch, cancellationToken).ConfigureAwait(false);
        }

        // §3.12 "Retention": 7 days after a job is terminal, or as soon as an abandoned job expired (24 h after creation before approval, or when
        // the approval itself expired; AI review m6), whether or not it had been approved.
        foreach (var job in due.Where(j => ImportJobStates.IsTerminal(j.ImportJobState) && j.ArtifactsErasedOn is null
            && (j.TerminalOn <= now.AddDays(-options.ArtifactRetentionDays) || EndedThroughExpiry(j))))
        {
            bool done;
            try
            {
                done = await EraseAsync(job, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                done = false;
                Unexpected(job, ImportSweepPhases.Erasure, ex);
            }

            if (done)
            {
                erased++;
            }
            else
            {
                failures++;
            }
        }

        return new ImportSweepResult(expired, erased, failures, reconciled, staged, reconciliationFailures, outcomesReconciled, expiryFailures, stagingFailures, stopped, unexpected.Count, unexpected,
            escalations);
    }

    /// <summary>
    /// A failure confined to one job: the sweep continues with the next one (review M3 c; third AI review M-B). Every exception is one, except a
    /// requested cancellation (the Worker is stopping), so neither a store failure nor an unexpected exception of one job ends the sweep or keeps
    /// the job from being counted.
    /// </summary>
    private static bool IsJobFailure(Exception ex, CancellationToken cancellationToken) => !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested);

    /// <summary>
    /// The failures the sweeper expects of one job: an outage (the Authority, storage, the key service, a timeout), a business refusal (a busy
    /// organization lock), an integrity failure, or a store failure — a concurrency conflict on the job revision (another sweeper or a step
    /// updated the job), a guard or constraint refusal, a lost connection — recognised by type name (EF Core's <c>DbUpdateException</c>, which
    /// <c>DbUpdateConcurrencyException</c> derives from, and Npgsql's <c>NpgsqlException</c>, which <c>PostgresException</c> derives from) because
    /// Application references neither (the precedent of <c>FieldProtectionMigrationService</c>; no exception translation is added to the store,
    /// so no other catch site changes). Anything else is still confined and counted, as unexpected.
    /// </summary>
    internal static bool IsExpectedJobFailure(Exception ex) =>
        ex is AuthorityClientException or HttpRequestException or IOException or ImportIntegrityException or BusinessException or Documents.Ports.EncryptionUnavailableException
            or OperationCanceledException or TimeoutException
        || IsStoreFailure(ex);

    /// <summary>Whether <paramref name="ex"/> is a database store failure (by type name; see <see cref="IsExpectedJobFailure"/>).</summary>
    internal static bool IsStoreFailure(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        for (var type = ex.GetType(); type is not null; type = type.BaseType)
        {
            if (type.Name is "DbUpdateException" or "NpgsqlException")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The evidence reconciliation of a terminal, approved job, from the workload's evidence (item 4, review minor 1, and WP-0 §3.14):
    /// <list type="bullet">
    /// <item>Outcomes still provisional (the job ended without readable evidence): the evidence-driven corrections of its row outcomes and the
    /// counts derived from them are committed with <c>outcome_evidence_read_on</c> and an <c>IMPORT_OUTCOMES_RECONCILED</c> event. While the
    /// job's artifacts exist, the corrected execution report is written <i>before</i> that commit (a failed write leaves the job provisional and
    /// is retried), so the latest report is never older than the outcomes. The job update and the erasure's final update are exclusive (the
    /// job revision is a concurrency token) and the erasure re-checks its parts there: a part left on a job that is erased by then (a report
    /// written by this pass, or by a concurrent one that lost the race) is crypto-erased in this transaction, and a report this pass wrote that
    /// is no longer needed (another pass reconciled the outcomes first) is crypto-erased too.</item>
    /// <item>Duplicate detection with an unreconciled ledger: the ledger entries of the committed records, then the job is marked reconciled;
    /// stored evidence that is not whole is reported (<c>LedgerBroken</c>, after the outcome correction commits; the ledger stays unreconciled)
    /// and handled by the caller as an integrity failure.</item>
    /// </list>
    /// When the artifacts are already erased, the MACs of the job's rows that did not commit are cleared afterwards (minor 5). Returns which of
    /// the two reconciliations this pass completed.
    /// </summary>
    private async Task<(bool Ledger, bool Outcomes, bool LedgerBroken)> ReconcileAsync(ImportJob job, ReconciliationProgress progress, CancellationToken cancellationToken)
    {
        // Fifth AI review F1-4: the evidence is final only once the job's authorization can admit no further first commit. A stop or an expiry
        // whose revocation failed left it possibly live. Sixth AI review m4: the evidence is read first (by job, as the workload; its ids must be
        // the bound ones) and, when the Authority states the authorization revoked, it is final as read (no revocation, no Authority
        // organization lock). Otherwise the sweeper revokes it by job (M1; the answer must be of the bound authorization; C-226: with the fixed
        // reason STOPPED, never the job's own BusinessDb reason) and reads the evidence again, which must then state the revocation; without it
        // nothing is reconciled (a counted attempt) and the job stays a holder of its keys.
        var evidence = await WorkloadEvidenceAsync(job, cancellationToken).ConfigureAwait(false);
        progress.EvidenceRead = true;
        if (evidence.AuthorizationRevokedOn is null)
        {
            bool confirmed;
            try
            {
                confirmed = (await ConfirmRevokedAsync(job, ImportRevocations.Stopped, cancellationToken).ConfigureAwait(false)).Confirmed;
            }
            catch (ImportIntegrityException)
            {
                progress.RevocationConfirmed = true; // the revocation by job revoked the job's own authorization (or none exists)
                throw;
            }

            if (!confirmed)
            {
                return (false, false, false);
            }

            // C-221 re-review m-2: a failure of this second read is an evidence outage, not an unconfirmed revocation.
            progress.EvidenceRead = false;
            evidence = await WorkloadEvidenceAsync(job, cancellationToken).ConfigureAwait(false);
            progress.EvidenceRead = true;
            if (evidence.AuthorizationRevokedOn is null)
            {
                return (false, false, false);
            }
        }

        progress.RevocationConfirmed = true;
        if (!ImportEvidenceReconciler.IsCompleteEvidence(job, evidence))
        {
            progress.EvidenceIncomplete = true;
            return (false, false, false);
        }

        ImportJobPart? report = null;
        if (job.OutcomeEvidenceReadOn is null && job.ArtifactsErasedOn is null)
        {
            List<ImportJobRow> preview;
            int sequence;
            await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                preview = await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
                sequence = (await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Count(p => p.PartContentKindName == ImportPartKinds.Report) + 1;
            }

            ImportEvidenceReconciler.ApplyEvidence(preview, evidence, correctionOnly: true, now: null);
            report = await sources.WriteReportAsync(job, ImportReportKinds.Execution, sequence, ImportReportWriter.Write(preview), cancellationToken).ConfigureAwait(false);
        }

        bool ledgerDone = false, outcomesDone = false, ledgerBroken = false, erased;
        var leftovers = new List<ImportJobPart>();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (job.DuplicateDetectionEnabled)
            {
                // Every ledger write is made under the organization's import lock (taken first).
                await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
            }

            var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is null || !ImportJobStates.IsTerminal(tracked.ImportJobState) || tracked.AuthorityImportAuthorizationId != job.AuthorityImportAuthorizationId)
            {
                return (false, false, false);
            }

            var now = clock.GetUtcNow();
            var rows = await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
            var regenerated = tracked.OutcomeEvidenceReadOn is null && tracked.ArtifactsErasedOn is null && report is not null;
            if (tracked.OutcomeEvidenceReadOn is null)
            {
                var totals = ImportEvidenceReconciler.ApplyEvidence(rows, evidence, correctionOnly: true, now: now);
                tracked.CommittedItemCount = totals.CommittedItemCount;
                tracked.RegisteredOnlyItemCount = totals.RegisteredOnlyItemCount;
                tracked.NotStartedItemCount = totals.NotStartedItemCount;
                tracked.CommittedDocumentVersionCount = totals.CommittedDocumentVersionCount;
                tracked.OutcomeEvidenceReadOn = now;
                reconciler.Record(scope, null, tracked, AuditActions.ImportOutcomesReconciled, "the outcomes of an import that ended without readable Authority evidence were derived from that evidence", new
                {
                    importJobId = tracked.ImportJobId, correctedRowCount = totals.CorrectedRowCount, committedItemCount = totals.CommittedItemCount, registeredOnlyItemCount = totals.RegisteredOnlyItemCount,
                    notStartedItemCount = totals.NotStartedItemCount, reportRegenerated = regenerated,
                });
                outcomesDone = true;
            }

            if (tracked.DuplicateDetectionEnabled && tracked.LedgerReconciledOn is null)
            {
                if (ImportEvidenceReconciler.LedgerEvidenceIntact(tracked, rows))
                {
                    await ImportEvidenceReconciler.StageLedgerEntriesAsync(scope, tracked, rows, evidence, now, cancellationToken).ConfigureAwait(false);
                    tracked.LedgerReconciledOn = now;
                    ledgerDone = true;
                }
                else
                {
                    ledgerBroken = true;
                }
            }

            if (tracked.ArtifactsErasedOn is not null || (report is not null && !regenerated))
            {
                // Parts left on an erased job, or this pass's report when it was not needed: crypto-erased here, their blobs deleted below.
                foreach (var part in (await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false))
                    .Where(p => p.PartPurgedOn is null && (tracked.ArtifactsErasedOn is not null || p.ImportJobPartId == report!.ImportJobPartId)))
                {
                    part.WrappedDataKeyBytes = null;
                    part.PartPurgedOn = now;
                    leftovers.Add(part);
                }
            }

            if (outcomesDone || ledgerDone)
            {
                ImportJobLifecycle.Touch(tracked, now);
            }

            erased = tracked.ArtifactsErasedOn is not null;
            if (outcomesDone || ledgerDone || leftovers.Count > 0)
            {
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var part in leftovers)
        {
            try
            {
                await sources.DeleteAsync(part, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Its data key is already erased, so the remaining ciphertext cannot be read.
            }
        }

        if (erased && (ledgerDone || outcomesDone))
        {
            await ClearUncommittedMacsAsync(job, cancellationToken).ConfigureAwait(false);
        }

        return (ledgerDone, outcomesDone, ledgerBroken);
    }

    /// <summary>
    /// Review M2 (b): an open job whose step lease expired without being released. The ledger entries of the records the workload's evidence
    /// shows committed by it are staged from the MACs stored at approval (the same path as every other ledger write), under the organization's
    /// import lock; the job itself is not changed (a later step of the importer continues it unchanged), and the expired lease is released so
    /// the next sweep does not take the job again. True when entries were staged.
    /// </summary>
    private async Task<bool> StageOpenJobLedgerAsync(ImportJob job, CancellationToken cancellationToken)
    {
        var evidence = await reconciler.EvidenceAsync(null, job, cancellationToken).ConfigureAwait(false);
        var staged = 0;
        if (evidence.Any(e => e.FirstContentCommittedUnderImport))
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
            var rows = await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (!ImportEvidenceReconciler.LedgerEvidenceIntact(job, rows))
            {
                throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
            }

            staged = await ImportEvidenceReconciler.StageLedgerEntriesAsync(scope, job, rows, evidence, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            if (staged > 0)
            {
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // Only the crashed owner's expired lease: a step that took the lease meanwhile holds it under another owner and is not affected.
        await using (var release = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            await release.ReleaseImportJobLeaseAsync(job.ImportJobId, job.JobLeaseOwnerText!, cancellationToken).ConfigureAwait(false);
            await release.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return staged > 0;
    }

    /// <summary>
    /// Review M3 (a): a failed reconciliation is counted on the terminal job, which moves it behind the jobs attempted less recently. Returns the
    /// job's attempt count after this one (null when it was not counted).
    /// </summary>
    /// <summary>The escalation schedule (sixth AI review m6): at <see cref="RevocationEscalationAttempts"/> failed attempts, then at each doubling.</summary>
    internal static bool IsEscalationAttempt(int attemptCount) =>
        attemptCount > 0 && attemptCount % RevocationEscalationAttempts == 0 && int.IsPow2(attemptCount / RevocationEscalationAttempts);

    /// <summary>
    /// Counts a failed reconciliation attempt of a terminal job. C-221 (owner condition: observable and auditable): on the escalation schedule
    /// (<see cref="IsEscalationAttempt"/>), whatever the failure, the same transaction records <c>IMPORT_RECONCILIATION_UNRESOLVED</c> (service
    /// actor; the job, the condition and the attempt count; no value), so a job that keeps holding its keys is visible in the audit explorer.
    /// </summary>
    private async Task<int?> RecordReconciliationAttemptAsync(ImportJob job, string condition, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is null || !ImportJobStates.IsTerminal(tracked.ImportJobState)
                || (tracked.OutcomeEvidenceReadOn is not null && (!tracked.DuplicateDetectionEnabled || tracked.LedgerReconciledOn is not null)))
            {
                return null;
            }

            var now = clock.GetUtcNow();
            tracked.EvidenceReconciliationAttemptCount++;
            tracked.EvidenceReconciliationAttemptedOn = tracked.EvidenceReconciliationAttemptedOn is { } last && last > now ? last : now;
            ImportJobLifecycle.Touch(tracked, now);
            if (IsEscalationAttempt(tracked.EvidenceReconciliationAttemptCount))
            {
                RecordUnresolved(scope, tracked, condition);
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return tracked.EvidenceReconciliationAttemptCount;
        }
        catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
        {
            // The attempt is not counted (most often a concurrent update of the job, which is then the newer state); the job is retried.
            return null;
        }
    }

    /// <summary>
    /// Third AI review minor 4: marks a terminal job's evidence reconciliation stopped after an integrity failure (set once, with the failed attempt
    /// counted), so the sweeper does not retry it every sweep; true when the job is marked (or already was).
    /// <para>
    /// Sixth AI review m2: a job leaves the queue only with its own Authority authorization known revoked. When this pass did not establish it
    /// (the integrity failure came before any revocation: for example evidence of another authorization than the bound one), the job's
    /// authorization is revoked by job first (idempotent; as the workload; an answer of another authorization than the bound one, or the
    /// Authority's own <c>IMPORT_AUTHORIZATION_NOT_AVAILABLE</c> by job, is expected here and confirms it in substance; no further incident).
    /// Seventh AI review F1: any other refusal (an unbodied 403/404 of a proxy or workload misconfiguration) is not a confirmation. A revocation
    /// that is not confirmed leaves the job in the queue (false: a counted attempt, retried by the next sweep) until the Authority states the
    /// authorization revoked or expired (<see cref="AuthorizationEndedAsync"/>), after which it is marked stopped all the same.
    /// </para>
    /// </summary>
    private async Task<bool> StopReconciliationAsync(ImportJob job, ReconciliationProgress progress, CancellationToken cancellationToken)
    {
        if (!progress.RevocationConfirmed && ImportRevocations.MayHoldAuthorization(job))
        {
            bool confirmed;
            try
            {
                confirmed = (await ConfirmRevokedAsync(job, ImportRevocations.Stopped, cancellationToken).ConfigureAwait(false)).Confirmed;
            }
            catch (ImportIntegrityException)
            {
                confirmed = true;
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                confirmed = false;
            }

            progress.RevocationConfirmed = confirmed;
            if (!confirmed && !await AuthorizationEndedAsync(job, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        try
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is null || !ImportJobStates.IsTerminal(tracked.ImportJobState) || tracked.AuthorityImportAuthorizationId is null)
            {
                return false;
            }

            if (tracked.EvidenceReconciliationStoppedOn is not null)
            {
                return true;
            }

            var now = clock.GetUtcNow();
            tracked.EvidenceReconciliationAttemptCount++;
            tracked.EvidenceReconciliationAttemptedOn = tracked.EvidenceReconciliationAttemptedOn is { } last && last > now ? last : now;
            tracked.EvidenceReconciliationStoppedOn = now;
            ImportJobLifecycle.Touch(tracked, now);
            RecordUnresolved(scope, tracked, ImportSweepPhases.IntegrityStopped);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
        {
            return false; // counted as a failed attempt instead; the next sweep records the (deduplicated) incident again and retries the stop
        }
    }

    /// <summary>
    /// Phase C16 (C13 WP-0 §18 R4; C-221): executes an operator release that a second Security Administrator or Organization Owner approved at
    /// the Authority (the caller verified the approval there). It releases the source keys an ended import holds — its duplicate ledger is
    /// marked reconciled and its outcomes evidence-derived — <b>only from the Authority's evidence, never from BusinessDb claims</b>:
    /// <list type="bullet">
    /// <item>the job's own authorization is revoked by job (as the workload, reason STOPPED) and must be stated ended by the Authority itself
    /// (revoked, or past its Authority-held expiry plus <see cref="AuthorityExpirySkew"/>); the Authority's own "no authorization of this job"
    /// answer is evidence that nothing was imported under the job;</item>
    /// <item>the evidence is read by job (as the workload) and must be complete; the authorization id the Authority reports is the job's,
    /// whatever the business-held binding says (a repointed binding is exactly what stops a reconciliation, R1/R7);</item>
    /// <item>outcome corrections are evidence-driven only; a ledger entry is written for an item only when the Authority shows its first content
    /// committed under the import, with the MAC stored on its row (an item without a stored MAC is counted, never guessed: a later import of
    /// that key becomes a new, importer-approved Draft record, the accepted R1 data-quality boundary);</item>
    /// <item>a job whose rows belong to another organization (a rewritten <c>import_jobs.tenant_id</c>) is refused: its rows keep holding their
    /// keys in both organizations (fail closed).</item>
    /// </list>
    /// Idempotent: a job that holds nothing any more returns its counts unchanged. Throws <see cref="BusinessException"/> with
    /// <c>IMPORT_RELEASE_EVIDENCE_UNAVAILABLE</c> (retryable) or <c>IMPORT_RELEASE_TENANT_MISMATCH</c>.
    /// </summary>
    public async Task<ImportKeyRelease> ReleaseHeldKeysAsync(RequestContext context, Guid importJobId, Guid importOperatorApprovalId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tenantId = context.OrganizationId;
        ImportJob job;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            job = await scope.FindImportJobOfTenantAsync(tenantId, importJobId, cancellationToken).ConfigureAwait(false)
                  ?? throw new BusinessException(ImportErrorCodes.NotFound, 404, "import job not found");
            if ((await scope.GetImportJobRowsAsync(importJobId, cancellationToken).ConfigureAwait(false)).Any(r => r.TenantId != tenantId))
            {
                throw new BusinessException(ImportErrorCodes.ReleaseTenantMismatch, 409, "the import's rows belong to another organization; its keys stay held");
            }
        }

        if (!ImportJobStates.IsTerminal(job.ImportJobState))
        {
            throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "only an ended import can be released");
        }

        if (job.OutcomeEvidenceReadOn is not null && (!job.DuplicateDetectionEnabled || job.LedgerReconciledOn is not null))
        {
            return new ImportKeyRelease(job.ImportJobId, job.CommittedItemCount, 0, 0, AlreadyResolved: true);
        }

        // C16-AIR-11: the Authority is always asked by job; only its own "no authorization for this job" answer means empty evidence.
        // Nothing in the business job row (authorization id, approval time, state) can make the release skip the Authority's evidence.
        var evidence = await OperatorEvidenceAsync(job, cancellationToken).ConfigureAwait(false);

        var ledgerEntries = 0;
        var withoutKey = 0;
        var committed = evidence.Count(e => e.FirstContentCommittedUnderImport);
        bool erased;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            await scope.AcquireImportOrganizationLockAsync(tenantId, cancellationToken).ConfigureAwait(false);
            var tracked = await scope.FindImportJobOfTenantAsync(tenantId, importJobId, cancellationToken).ConfigureAwait(false)
                          ?? throw new BusinessException(ImportErrorCodes.NotFound, 404, "import job not found");
            var rows = await scope.GetImportJobRowsAsync(importJobId, cancellationToken).ConfigureAwait(false);
            if (rows.Any(r => r.TenantId != tenantId))
            {
                throw new BusinessException(ImportErrorCodes.ReleaseTenantMismatch, 409, "the import's rows belong to another organization; its keys stay held");
            }

            var now = clock.GetUtcNow();
            // The recorded outcome counts are a business projection bound to the job's authorization (schema rule
            // ck_import_jobs_outcome_evidence); the ledger below is staged from the Authority's evidence either way (C16-AIR-11).
            if (tracked.OutcomeEvidenceReadOn is null && tracked.AuthorityImportAuthorizationId is not null)
            {
                var totals = ImportEvidenceReconciler.ApplyEvidence(rows, evidence, correctionOnly: true, now: now);
                tracked.CommittedItemCount = totals.CommittedItemCount;
                tracked.RegisteredOnlyItemCount = totals.RegisteredOnlyItemCount;
                tracked.NotStartedItemCount = totals.NotStartedItemCount;
                tracked.CommittedDocumentVersionCount = totals.CommittedDocumentVersionCount;
                tracked.OutcomeEvidenceReadOn = now;
            }

            if (tracked.DuplicateDetectionEnabled && tracked.LedgerReconciledOn is null)
            {
                var keyed = rows.Where(r => r.SourceKeyMacHex is { Length: 64 } && r.DuplicateMacKeyVersion is >= 1).Select(r => r.ItemPath).ToHashSet(StringComparer.Ordinal);
                withoutKey = evidence.Count(e => e.FirstContentCommittedUnderImport && !keyed.Contains(e.ItemPath));
                ledgerEntries = await ImportEvidenceReconciler.StageLedgerEntriesAsync(scope, tracked, rows, evidence, now, cancellationToken).ConfigureAwait(false);
                tracked.LedgerReconciledOn = now;
            }

            ImportJobLifecycle.Touch(tracked, now);
            erased = tracked.ArtifactsErasedOn is not null;
            reconciler.Record(scope, context, tracked, AuditActions.ImportSourceKeysReleased, "an operator release of an ended import's source keys was executed from the Authority's evidence", new
            {
                importJobId = tracked.ImportJobId, importOperatorApprovalId, committedItemCount = committed, ledgerEntryCount = ledgerEntries, committedWithoutStoredKeyCount = withoutKey,
                reconciliationStopped = tracked.EvidenceReconciliationStoppedOn is not null,
            });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (erased)
        {
            await ClearUncommittedMacsAsync(job, cancellationToken).ConfigureAwait(false);
        }

        return new ImportKeyRelease(job.ImportJobId, committed, ledgerEntries, withoutKey, AlreadyResolved: false);
    }

    /// <summary>
    /// Phase C16: the job's complete Authority evidence for an operator release (as the workload, by job). The authorization must be stated
    /// ended by the Authority; the Authority's "no authorization of this job" answer yields no evidence (nothing was imported under it).
    /// </summary>
    private async Task<List<AuthorityImportItemEvidence>> OperatorEvidenceAsync(ImportJob job, CancellationToken cancellationToken)
    {
        static BusinessException Unavailable() => new(ImportErrorCodes.ReleaseEvidenceUnavailable, 409, "the Authority has not confirmed that the import's authorization ended, or its evidence is incomplete; try again later");
        try
        {
            await authority.RevokeAsWorkloadAsync(ImportRevocations.ForJob(job.TenantId, job, ImportRevocations.Stopped), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ImportRevocations.IsNoAuthorizationRefusal(ex))
        {
            return [];
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
        {
            if (!await AuthorizationEndedAsync(job, cancellationToken).ConfigureAwait(false))
            {
                throw Unavailable();
            }
        }

        var items = new ImportEvidenceItems();
        Guid? authorizationId = null;
        int? offset = 0;
        try
        {
            while (offset is { } next)
            {
                var page = await authority.GetEvidenceAsWorkloadAsync(new AuthorityImportEvidenceRequest(job.TenantId, job.ImportJobId, next, 250), cancellationToken).ConfigureAwait(false);
                if (page.ImportJobId != job.ImportJobId || (authorizationId is { } seen && page.ImportAuthorizationId != seen))
                {
                    throw Unavailable();
                }

                authorizationId = page.ImportAuthorizationId;
                items.AddRange(page.Items);
                items.ObserveApprovedItemCount(page.ApprovedItemCount);
                items.ObserveAuthorizationState(page);
                offset = page.NextOffset is { } n && n > next ? n : null;
            }
        }
        catch (AuthorityClientException ex) when (ImportRevocations.IsNoAuthorizationRefusal(ex))
        {
            return [];
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
        {
            throw Unavailable();
        }

        var ended = items.AuthorizationRevokedOn is not null
                    || (items.AuthorizationExpiresOn is { } expires && expires > DateTimeOffset.UnixEpoch && clock.GetUtcNow() >= expires + AuthorityExpirySkew);
        if (!ended || !items.IsComplete)
        {
            throw Unavailable();
        }

        return items;
    }

    /// <summary>C-221: the <c>IMPORT_RECONCILIATION_UNRESOLVED</c> event of a terminal job (ids, the condition and the attempt count only).</summary>
    private void RecordUnresolved(IBusinessScope scope, ImportJob tracked, string condition) =>
        reconciler.Record(scope, null, tracked, AuditActions.ImportReconciliationUnresolved, "an ended import could not be reconciled from the Authority's evidence; its source record keys stay held",
            new { importJobId = tracked.ImportJobId, conditionCode = condition, attemptCount = tracked.EvidenceReconciliationAttemptCount }, "Failed");

    /// <summary>
    /// Review M3 (b): the existing integrity incident (ConfirmedIntegrityMismatch) for a job whose stored duplicate-ledger evidence or Authority
    /// binding failed verification, as the execution paths record it (ids and codes only; the recorder's deduplication folds repeats into one
    /// active incident; recording never throws).
    /// <para>
    /// C-221 (delta review m2): the incident goes to the job's tenant and to every other tenant its rows belong to. A BusinessDb rewrite of
    /// <c>import_jobs.tenant_id</c> would otherwise send it only to the organization the attacker chose; the rows (and the Authority
    /// authorization) still belong to the real organization, whose security administrators must see it.
    /// </para>
    /// </summary>
    private async Task IntegrityIncidentAsync(ImportJob job, ImportIntegrityException ex)
    {
        var tenants = new List<Guid> { job.TenantId };
        try
        {
            await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
            tenants.AddRange((await scope.GetImportJobRowsAsync(job.ImportJobId, CancellationToken.None).ConfigureAwait(false)).Select(r => r.TenantId).Where(t => t != job.TenantId).Distinct());
        }
        catch (Exception failure) when (IsJobFailure(failure, CancellationToken.None))
        {
            // The job's own tenant is always recorded; the rows' tenants are added when they can be read.
        }

        foreach (var tenant in tenants)
        {
            await incidents.RecordAsync(new SecurityIncidentObservation(tenant, null, Guid.CreateVersion7(), SecurityIncidentTypes.ConfirmedIntegrityMismatch, null, DetectionSource,
                SecurityIncidentClassifier.SanitizeCode(ex.ReasonCode)), CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Review minor 5 (data minimization): once a terminal job's ledger is reconciled and its artifacts are erased, the stored source-key MACs
    /// of its rows whose final outcome is not a commit are cleared (the guard allows exactly this). Their ledger role is over: a committed
    /// record's entry is already in the ledger, and nothing is ever written from a row that did not commit. Committed rows keep theirs.
    /// </summary>
    private async Task ClearUncommittedMacsAsync(ImportJob job, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
        if (tracked is not { TerminalOn: not null, ArtifactsErasedOn: not null, LedgerReconciledOn: not null, OutcomeEvidenceReadOn: not null })
        {
            return;
        }

        var now = clock.GetUtcNow();
        var cleared = 0;
        foreach (var row in await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false))
        {
            if (row.SourceKeyMacHex is not null && ImportRowOutcomes.FinalNotCommitted.Contains(row.RowOutcomeCode))
            {
                row.SourceKeyMacHex = null;
                row.DuplicateMacKeyVersion = null;
                row.RowModifiedOn = now;
                cleared++;
            }
        }

        if (cleared > 0)
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>C-221 (delta review m1): a deferred expiry touches the job (revision and modification time only), so the next sweeps take it last.</summary>
    private async Task TouchDeferredAsync(ImportJob job, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is null || ImportJobStates.IsTerminal(tracked.ImportJobState))
            {
                return;
            }

            ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
        {
            // Best effort: the deferral itself stands (nothing was finalized); the job is only taken again in its old place.
        }
    }

    /// <summary>Ends an expired job; false when its end is deferred to a later sweep (final AI review F1).</summary>
    private async Task<bool> ExpireAsync(ImportJob job, CancellationToken cancellationToken)
    {
        // Seventh AI review F6: whenever the job may hold an authorization (by its id, its approval time or its state), not only when the
        // business-held id is set: a BusinessDb rewrite that clears the id no longer lets the expiry skip the revocation.
        if (ImportRevocations.MayHoldAuthorization(job))
        {
            // Fifth AI review F1-4: the expiry is not blocked by a revocation that fails (or whose outcome is unknown), nor by evidence that
            // cannot be read; without a confirmed revocation the job ends unreconciled, a holder of its keys, until a later reconciliation
            // (ReconcileAsync) has revoked and read the evidence again.
            // Sixth AI review M1: the revocation names the job (never the business-held authorization id) and its answer must be of the bound
            // authorization; an answer of another one (the job's own was revoked) or a refusal saying the Authority holds none of the job is an
            // integrity failure: the incident is recorded, the job expires with its reconciliation stopped, and no evidence is used.
            List<AuthorityImportItemEvidence> evidence = [];
            ImportIntegrityException? integrity = null;
            var revoked = false;
            var revokedByCompletion = false;
            try
            {
                (revoked, revokedByCompletion) = await ConfirmRevokedAsync(job, ImportRevocations.Expired, cancellationToken).ConfigureAwait(false);
            }
            catch (ImportIntegrityException ex)
            {
                revoked = true; // the Authority answered (another authorization: the job's own was revoked) or holds none of the job by job
                integrity = ex;
            }

            if (integrity is null && job.AuthorityImportAuthorizationId is not null)
            {
                try
                {
                    evidence = await WorkloadEvidenceAsync(job, cancellationToken).ConfigureAwait(false);
                }
                catch (ImportIntegrityException ex)
                {
                    // Third AI review minor 4: the job still expires; its outcomes stay provisional and its reconciliation is marked stopped
                    // (sixth AI review m2: once its revocation is confirmed; otherwise the queue revokes it by job first).
                    integrity = ex;
                }
                catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
                {
                    evidence = []; // provisional outcomes and an unreconciled ledger, derived by a later reconciliation
                }
            }

            if (integrity is not null)
            {
                await IntegrityIncidentAsync(job, integrity).ConfigureAwait(false);
                evidence = [];
            }

            // Seventh AI review F5: the job's own completing step had revoked it (its answer was lost and the job was then abandoned): it completed.
            // Eighth AI review 6: the reason stays IMPORT_EXPIRED either way, so the artifacts of a job that ends through the expiry are erased at
            // once (§3.12; the erasure keys on it), and the user-visible state is the outcome (a completed job shows no reason).
            // Final AI review F1: and only with the job's complete evidence. After an evidence outage its outcomes would come from BusinessDb rows
            // only, so the end is deferred: nothing is finalized in this sweep (the authorization is already revoked; the next sweep tries again).
            // C-221 (delta review m1): deferred only when the evidence could not be read (an outage). Evidence that was read but is not complete (for
            // example an Authority that omits the approved document counts) is not deferred for ever: the job ends with provisional outcomes (never
            // Completed: FinalizeAsync's central guard, delta review M1) and the reconciliation queue escalates it as EvidenceIncomplete. A deferral
            // touches the job, so it moves behind the other due jobs (the due query takes the least recently modified first).
            var completed = revokedByCompletion && integrity is null && ImportJobStates.CanTransition(job.ImportJobState, ImportJobStates.Completed);
            if (completed && evidence is not ImportEvidenceItems)
            {
                await TouchDeferredAsync(job, cancellationToken).ConfigureAwait(false);
                return false;
            }

            await reconciler.FinalizeAsync(null, job.ImportJobId, job.TenantId, job.RequestedByUserId, evidence, completed ? ImportJobStates.Completed : ImportJobStates.Failed,
                ImportErrorCodes.Expired, cancellationToken, evidenceIntegrityFailed: integrity is not null, revocationConfirmed: revoked).ConfigureAwait(false);
            return true;
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
        if (tracked is null || ImportJobStates.IsTerminal(tracked.ImportJobState))
        {
            return true;
        }

        tracked.LastErrorCode = ImportErrorCodes.Expired;
        ImportJobLifecycle.Move(tracked, ImportJobStates.CanTransition(tracked.ImportJobState, ImportJobStates.Failed) ? ImportJobStates.Failed : ImportJobStates.Cancelled, clock.GetUtcNow(), ImportErrorCodes.Expired);
        reconciler.Record(scope, null, tracked, AuditActions.ImportExpired, "an abandoned import expired before approval", new { importJobId = tracked.ImportJobId, reasonCode = ImportErrorCodes.Expired });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Fifth AI review F1-4: revokes the job's import authorization through the existing workload route and answers whether the Authority
    /// confirmed that it can admit no further first content commit: a successful revocation (an authorization already revoked is acknowledged
    /// as such, and an expired one is revocable). An outage or any other refusal is no confirmation (fail closed: the caller reconciles nothing
    /// final; a later evidence read that states the revocation is).
    /// <para>
    /// Sixth AI review M1: the request names the job (<see cref="ImportRevocations.ForJob"/>), never the business-held authorization id, so a
    /// rewritten binding can neither keep the job's own authorization live (a nonexistent or another organization's id answered 404, which
    /// used to be retried every sweep without an incident) nor revoke another live import of the organization. The answer must name the job
    /// and its bound authorization; an answer of another authorization (the job's own was revoked), or the Authority's own
    /// <c>IMPORT_AUTHORIZATION_NOT_AVAILABLE</c> for the job (as the workload, by job: the Authority holds none in the organization, nothing is
    /// left to revoke) throws <see cref="ImportIntegrityException"/> (<see cref="ImportErrorCodes.AuthorizationRepointed"/>; the caller records
    /// the incident, takes the revocation as confirmed and stops the job's reconciliation).
    /// </para>
    /// <para>
    /// Seventh AI review: F1, every other refusal (including the client's unbodied <c>FORBIDDEN</c>/<c>NOT_FOUND</c> of a proxy or workload
    /// misconfiguration) is no confirmation and is retried; F6, the revocation is sent whenever the job may hold an authorization, even with its
    /// business-held id cleared; F5, <c>RevokedByCompletion</c> reports an answer saying the job's own completing step had revoked it.
    /// </para>
    /// </summary>
    private async Task<(bool Confirmed, bool RevokedByCompletion)> ConfirmRevokedAsync(ImportJob job, string reasonCode, CancellationToken cancellationToken)
    {
        if (!ImportRevocations.MayHoldAuthorization(job))
        {
            return (true, false);
        }

        AuthorityImportRevocation revocation;
        try
        {
            revocation = await authority.RevokeAsWorkloadAsync(ImportRevocations.ForJob(job.TenantId, job, reasonCode), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ImportRevocations.IsNoAuthorizationRefusal(ex))
        {
            throw new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false, ex);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
        {
            return (false, false);
        }

        ImportRevocations.RequireOwn(job, revocation, job.AuthorityImportAuthorizationId);
        return (true, ImportRevocations.RevokedByCompletion(revocation));
    }

    /// <summary>
    /// Eighth AI review 3: whether the Authority itself states that the job's own authorization can admit nothing further: its first evidence
    /// page (by job, as the workload; the authorization id may differ from the business-held one, the page is still the job's) reports it
    /// revoked, or its Authority-held expiry plus <see cref="AuthorityExpirySkew"/> has passed. False when it cannot be read.
    /// </summary>
    private async Task<bool> AuthorizationEndedAsync(ImportJob job, CancellationToken cancellationToken)
    {
        try
        {
            var page = await authority.GetEvidenceAsWorkloadAsync(new AuthorityImportEvidenceRequest(job.TenantId, job.ImportJobId, 0, 1), cancellationToken).ConfigureAwait(false);
            // Final AI review F8: an expiry that is not a real one (a default value, for example a field the Authority did not send) is unknown.
            return page.ImportJobId == job.ImportJobId && (page.RevokedOn is not null || (page.ExpiresOn > DateTimeOffset.UnixEpoch && clock.GetUtcNow() >= page.ExpiresOn + AuthorityExpirySkew));
        }
        catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
        {
            return false;
        }
    }

    /// <summary>
    /// The job's evidence as the workload (by job; the ids must be the bound ones, <see cref="ImportEvidenceReconciler.EvidenceAsync"/>). Sixth AI
    /// review M1: the Authority's own <c>IMPORT_AUTHORIZATION_NOT_AVAILABLE</c> for a job the business shows approved is an integrity failure,
    /// never an outage retried every sweep (seventh AI review F1: only that code; an unbodied 403/404 is retried).
    /// </summary>
    private async Task<ImportEvidenceItems> WorkloadEvidenceAsync(ImportJob job, CancellationToken cancellationToken)
    {
        try
        {
            return await reconciler.EvidenceAsync(null, job, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ImportRevocations.IsNoAuthorizationRefusal(ex))
        {
            throw new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false, ex);
        }
    }

    /// <summary>
    /// Final AI review F4 (b): whether a terminal job ended through the expiry (erased at once, §3.12): its state reason, or its last error code
    /// when the state reason is another one (a job that the expiry ended Quarantined keeps CONTENT_HEAD_QUARANTINED as its state reason).
    /// </summary>
    private static bool EndedThroughExpiry(ImportJob job) => job.StateReasonCode == ImportErrorCodes.Expired || job.LastErrorCode == ImportErrorCodes.Expired;

    /// <summary>Crypto-erase: every blob deleted first; a key is erased only once its blob is gone (a failed delete is retried by the next sweep).</summary>
    private async Task<bool> EraseAsync(ImportJob job, CancellationToken cancellationToken)
    {
        List<ImportJobPart> parts;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
        }

        var complete = true;
        var purged = 0;
        foreach (var part in parts.Where(p => p.PartPurgedOn is null))
        {
            try
            {
                await sources.DeleteAsync(part, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                complete = false;
                continue;
            }

            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var tracked = (await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Single(p => p.ImportJobPartId == part.ImportJobPartId);
            if (tracked.PartPurgedOn is null)
            {
                tracked.WrappedDataKeyBytes = null;
                tracked.PartPurgedOn = clock.GetUtcNow();
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                purged++;
            }
        }

        if (!complete)
        {
            return false;
        }

        var reconciled = false;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            // Third AI review M-A: the job is loaded first, then the parts are checked. A late outcome reconciliation writes its corrected report
            // (a part) before it commits its job update (WP-0 §3.14), so either that report is already visible here (the job is not marked
            // erased; the next sweep erases the report first), or the reconciliation's job update commits after this load and this update then
            // fails on the job revision (a concurrency token; the next sweep erases the report first), or this update commits first and the
            // reconciliation's update fails (the job stays provisional and erased, and its next pass crypto-erases the report it left).
            var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if ((await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Any(p => p.PartPurgedOn is null))
            {
                return false;
            }

            if (tracked is not null && tracked.ArtifactsErasedOn is null)
            {
                tracked.SealedJobSeedBytes = null;
                tracked.JobSeedWrappedKeyBytes = null;
                tracked.ArtifactsErasedOn = clock.GetUtcNow();
                ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
                reconciler.Record(scope, null, tracked, AuditActions.ImportArtifactsErased, "import source parts, reports and the sealed seed were erased", new { importJobId = tracked.ImportJobId, partCount = purged });
                reconciled = tracked.LedgerReconciledOn is not null;
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        if (reconciled)
        {
            await ClearUncommittedMacsAsync(job, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }
}
