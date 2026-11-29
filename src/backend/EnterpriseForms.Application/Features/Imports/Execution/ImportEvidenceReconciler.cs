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

    /// <summary>Every evidence page of the job's authorization, as the user (or, for the sweeper, as the business workload).</summary>
    public async Task<List<AuthorityImportItemEvidence>> EvidenceAsync(RequestContext? context, ImportJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var items = new List<AuthorityImportItemEvidence>();
        int? offset = 0;
        while (offset is { } next)
        {
            // The Authority requires exactly one of the authorization id and the job id (AI review B1): the bound authorization when the
            // job has one, the job id only before approval. The page's job id is compared below either way.
            var request = job.AuthorityImportAuthorizationId is { } authorizationId
                ? new AuthorityImportEvidenceRequest(job.TenantId, authorizationId, null, next, 250)
                : new AuthorityImportEvidenceRequest(job.TenantId, null, job.ImportJobId, next, 250);
            var page = context is null
                ? await authority.GetEvidenceAsWorkloadAsync(request, cancellationToken).ConfigureAwait(false)
                : await authority.GetEvidenceAsync(context.ToDelegatedUser(), request, cancellationToken).ConfigureAwait(false);
            if (page.ImportJobId != job.ImportJobId || (job.AuthorityImportAuthorizationId is { } bound && page.ImportAuthorizationId != bound))
            {
                throw new ImportIntegrityException(ImportErrorCodes.AuthorizationRepointed, quarantine: false);
            }

            items.AddRange(page.Items);
            offset = page.NextOffset is { } n && n > next ? n : null;
        }

        return items;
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
    /// (Authority evidence), at most the versions approved for it. <paramref name="expectedDocuments"/> holds the approved version count of every
    /// item from the step's verified plan (its document entries are bound in the Authority's approved item set); without it (cancellation,
    /// stop, sweeper) the rows' counts are used, which only label the report, since such a job never ends Completed.
    /// </para>
    /// </summary>
    public async Task FinalizeAsync(RequestContext? context, Guid importJobId, Guid tenantId, Guid requesterUserId, IReadOnlyList<AuthorityImportItemEvidence> evidence, string terminalState, string? reasonCode, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, int>? expectedDocuments = null)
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

        var byPath = evidence.ToDictionary(e => e.ItemPath, StringComparer.Ordinal);
        var documentsMissing = 0;
        var quarantinedHeads = 0;
        var committedDocuments = 0;
        foreach (var row in rows.Where(r => r.RowOutcomeCode is not (ImportRowOutcomes.Invalid or ImportRowOutcomes.Excluded)))
        {
            var item = byPath.GetValueOrDefault(row.ItemPath);
            row.RowOutcomeCode = OutcomeOf(item, row.RowOutcomeCode);
            var issues = ImportRowIssues.Parse(row.RowIssueCodesJson);
            var codes = issues.Codes.ToList();
            if (item is { FirstContentCommittedUnderImport: true })
            {
                var expected = expectedDocuments?.GetValueOrDefault(row.ItemPath) ?? row.DocumentEntryCount;
                var versions = Math.Min(item.AttachmentVersions.Sum(a => a.AttachmentVersionNumber), expected);
                row.CommittedDocumentVersionCount = versions;
                committedDocuments += versions;
                if (versions < expected)
                {
                    documentsMissing += expected - versions;
                    codes.Add(DocumentVersionsNotImported);
                }
            }

            if (item is { ContentHeadQuarantined: true })
            {
                quarantinedHeads++;
                codes.Add(ContentHeadQuarantined);
            }

            row.RowIssueCodesJson = (issues with { Codes = codes.Distinct(StringComparer.Ordinal).ToList() }).Serialize();
        }

        var committed = rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.Committed);
        var rejectedDocuments = rows.Sum(r => ImportRowIssues.Parse(r.RowIssueCodesJson).RejectedAttachmentOrdinals?.Count ?? 0);
        var incomplete = rows.Any(r => r.RowOutcomeCode is ImportRowOutcomes.DataError or ImportRowOutcomes.RegisteredNotCommitted or ImportRowOutcomes.NotStarted or ImportRowOutcomes.ChangedOutsideImport)
            || rejectedDocuments > 0 || documentsMissing > 0;
        var to = terminalState == ImportJobStates.Completed && incomplete ? ImportJobStates.PartiallyCompleted : terminalState;
        if (quarantinedHeads > 0 && to is ImportJobStates.Completed or ImportJobStates.PartiallyCompleted)
        {
            // The Authority holds an imported record's content head in quarantine (an integrity incident on that record): the import does not
            // claim success for it; the report names the rows (CONTENT_HEAD_QUARANTINED).
            to = ImportJobStates.Quarantined;
            reasonCode ??= ContentHeadQuarantined;
        }
        var report = ImportReportWriter.Write(rows);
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
            var tracked = await scope.FindImportJobAsync(tenantId, requesterUserId, importJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is null || ImportJobStates.IsTerminal(tracked.ImportJobState))
            {
                return;
            }

            var now = clock.GetUtcNow();
            foreach (var stored in await scope.GetImportJobRowsAsync(importJobId, cancellationToken).ConfigureAwait(false))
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
            tracked.RegisteredOnlyItemCount = rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.RegisteredNotCommitted);
            tracked.NotStartedItemCount = rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.NotStarted);
            tracked.RejectedDocumentCount = rejectedDocuments;
            tracked.CommittedDocumentVersionCount = committedDocuments;
            if (reasonCode is not null)
            {
                tracked.LastErrorCode = reasonCode;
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
