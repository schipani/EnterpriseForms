using System.Globalization;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Exports;

namespace EnterpriseForms.Application.Features.Exports;

/// <summary>
/// Phase C12 WP2 (WP-0 §3.2, §3.5, §3.6, §5): preview, submission, the caller's job list and job, cancellation and retry. Every decision about
/// scope, permission and step-up is the Authority's (WP1 port); the business validates the request shape, binds the Idempotency-Key, applies the
/// per-user open-job limit under an advisory lock and keeps job state as a hint.
/// </summary>
public sealed class ExportJobHandlers(IBusinessStore store, IExportAuthorizationAuthority authority, IExportRecordSource source, TimeProvider clock, ExportOptions options, ExportTimeZoneGuard? timeZoneGuard = null)
{
    public const int PageSize = 25;

    /// <summary>How long an Admitted submission without an Authority authorization counts toward the open-job limit (C12 review finding 4).</summary>
    public static readonly TimeSpan AdmissionWindow = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Preview (no job, no step-up, nothing decrypted): the Authority resolves the complete scope (one non-enumerating refusal), then the
    /// items of every record are verified (not their values) to build the field picker with Authority-held classification badges.
    /// </summary>
    public async Task<ExportPreviewResponse> PreviewAsync(RequestContext context, ExportScopeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var scope = ExportScope.From(request);
        // Phase C14b (m5): a disabled presentation zone is refused server-side (the guard is always registered in the composition root).
        if (timeZoneGuard is not null)
        {
            await timeZoneGuard.RequireEnabledAsync(context, scope.TimeZone, cancellationToken).ConfigureAwait(false);
        }

        var session = ExportJobLifecycle.RequireSession(context);
        AuthorityExportScopeResolution resolution;
        try
        {
            resolution = await authority.ResolveAsync(context.ToDelegatedUser(), scope.ToAuthority(context.OrganizationId, session, AuthorityExportResolveModes.Preview, null, null), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw ExportErrorCodes.Map(ex);
        }

        if (scope.IsGovernance)
        {
            // Phase C17: a governance preview reads no record (the grant is executed only at submission): counts and the forms'
            // Authority-held field classifications; challenged records the export will leave out are counted.
            var formLabels = await LabelsAsync(context, resolution.FormDefinitionIds, cancellationToken).ConfigureAwait(false);
            var governanceFields = resolution.Fields.GroupBy(f => f.FieldDefinitionId).Select(g => g.First())
                .Select(f => new ExportPreviewField(f.FieldDefinitionId, f.FormDefinitionId, formLabels.GetValueOrDefault(f.FieldDefinitionId, f.FieldDefinitionId.ToString("D")), f.FieldDataType, f.FieldClassification, 0))
                .OrderBy(f => f.FormDefinitionId).ThenBy(f => f.FieldLabel, StringComparer.Ordinal).ToList();
            return new ExportPreviewResponse(resolution.Records.Count, 0, 0, governanceFields,
                resolution.Fields.Where(f => f.FieldDataType == "File").Select(f => f.FieldClassification).Distinct().Order(StringComparer.Ordinal).ToList(), resolution.FormDefinitionIds,
                resolution.Records.Count <= options.MaximumGovernanceRecords, options.MaximumGovernanceRecords, options.MaximumGovernanceDocuments, options.MaximumArtifactBytes, false, resolution.ExcludedChallengedRecordCount);
        }

        var facts = await source.PreviewAsync(context, resolution.Records.Select(r => (r.FormRecordId, r.CommittedOperationId)).ToList(), scope.DocumentsIncluded,
            scope.SelectedFieldDefinitionIds?.ToHashSet(), cancellationToken).ConfigureAwait(false);
        var labels = await LabelsAsync(context, resolution.FormDefinitionIds, cancellationToken).ConfigureAwait(false);
        var classified = resolution.Fields.GroupBy(f => f.FieldDefinitionId).ToDictionary(g => g.Key, g => g.First());
        var fields = facts.ReadableFieldRecordCounts
            .Where(f => classified.ContainsKey(f.Key) && (scope.SelectedFieldDefinitionIds is null || scope.SelectedFieldDefinitionIds.Contains(f.Key)))
            .Select(f => new ExportPreviewField(f.Key, classified[f.Key].FormDefinitionId, labels.GetValueOrDefault(f.Key, f.Key.ToString("D")), classified[f.Key].FieldDataType, classified[f.Key].FieldClassification, f.Value))
            .OrderBy(f => f.FormDefinitionId).ThenBy(f => f.FieldLabel, StringComparer.Ordinal).ToList();
        var documentClassifications = scope.DocumentsIncluded
            ? resolution.Fields.Where(f => f.FieldDataType == "File").Select(f => f.FieldClassification).Distinct().Order(StringComparer.Ordinal).ToList()
            : [];
        var boundsHold = resolution.Records.Count <= options.MaximumRecords && facts.DocumentCount <= options.MaximumDocuments && facts.DocumentBytes <= options.MaximumArtifactBytes;
        return new ExportPreviewResponse(resolution.Records.Count, facts.DocumentCount, facts.DocumentBytes, fields, documentClassifications, resolution.FormDefinitionIds, boundsHold,
            options.MaximumRecords, options.MaximumDocuments, options.MaximumArtifactBytes, scope.Format == ExportFormats.Csv);
    }

    /// <summary>
    /// Submission (§3.5): (1) under the per-user advisory lock, a replay of the Idempotency-Key returns the same job; otherwise the open-job
    /// limit is checked and the job row inserted (Admitted) <b>before</b> the Authority call, so a retry never reaches a different authorization;
    /// (2) Resolve (Submit, step-up) creates the Authority authorization; (3) its resolved record list is stored as hints.
    /// A scope refusal is one answer and leaves no visible job (AC-C12-08); it is audited with the requested ids (DR-14).
    /// </summary>
    public async Task<ExportJobResponse> SubmitAsync(RequestContext context, CreateExportRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var scope = ExportScope.From(request);
        // Phase C14b (m5): a disabled presentation zone is refused server-side (the guard is always registered in the composition root).
        if (timeZoneGuard is not null)
        {
            await timeZoneGuard.RequireEnabledAsync(context, scope.TimeZone, cancellationToken).ConfigureAwait(false);
        }

        var session = ExportJobLifecycle.RequireSession(context);
        var digest = scope.Digest();
        ExportJob job;
        await using (var business = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            await business.EnsureTenantAndUserProjectionAsync(context.OrganizationId, context.LocalUserId, context.IssuerUri, context.SubjectIdentifier, context.DisplayName, cancellationToken).ConfigureAwait(false);
            await business.AcquireExportSubmissionLockAsync(context.OrganizationId, context.LocalUserId, cancellationToken).ConfigureAwait(false);
            var existing = await business.FindExportJobByIdempotencyKeyAsync(context.OrganizationId, context.LocalUserId, idempotencyKey, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                if (existing.RequestDigestHex != digest)
                {
                    throw new BusinessException("IDEMPOTENCY_KEY_REUSED", 422, "this Idempotency-Key was used for a different export request");
                }

                job = existing;
            }
            else
            {
                // C12 review finding 4: the limit counts jobs that hold an Authority authorization, plus submissions still being admitted
                // (at most AdmissionWindow old); a submission left without an authorization by an outage never locks the user out.
                if (await business.CountOpenExportJobsAsync(context.OrganizationId, context.LocalUserId, clock.GetUtcNow() - AdmissionWindow, cancellationToken).ConfigureAwait(false) >= options.MaximumOpenJobsPerUser)
                {
                    throw new BusinessException(ExportErrorCodes.LimitReached, 429, "you already have the maximum number of exports in progress");
                }

                var now = clock.GetUtcNow();
                job = new ExportJob
                {
                    ExportJobId = Guid.CreateVersion7(),
                    TenantId = context.OrganizationId,
                    RequestedByUserId = context.LocalUserId,
                    ExportIntentName = scope.Intent,
                    ExportFormatName = scope.Format,
                    ExportScopeKindName = scope.ScopeKind,
                    ScopeFormDefinitionId = scope.FormDefinitionId,
                    RequestedFormRecordIds = scope.FormRecordIds is null ? null : JsonSerializer.Serialize(scope.FormRecordIds),
                    SelectedFieldDefinitionIds = scope.SelectedFieldDefinitionIds is null ? null : JsonSerializer.Serialize(scope.SelectedFieldDefinitionIds),
                    DocumentsIncluded = scope.DocumentsIncluded,
                    RelatedRecordsIncluded = scope.RelatedRecordsIncluded,
                    DataGovernanceGrantId = scope.DataGovernanceGrantId,
                    RecordHistoryIncluded = scope.RecordHistoryIncluded,
                    PresentationIanaTimeZoneId = scope.TimeZone,
                    IdempotencyKeyText = idempotencyKey,
                    RequestDigestHex = digest,
                    ExportJobState = ExportJobStates.Admitted,
                    CreatedOn = now,
                    JobModifiedOn = now,
                };
                business.AddExportJob(job);
                await business.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        if (job.AuthorityExportAuthorizationId is not null)
        {
            return ExportJobLifecycle.ToResponse(job);
        }

        if (job.ExportJobState == ExportJobStates.Failed && job.LastErrorCode is { } refused)
        {
            // The replay of a refused submission gets the same single answer.
            throw new BusinessException(refused, ExportErrorCodes.StatusOf(refused), "the export request was refused");
        }

        AuthorityExportScopeResolution resolution;
        try
        {
            resolution = await authority.ResolveAsync(context.ToDelegatedUser(), scope.ToAuthority(context.OrganizationId, session, AuthorityExportResolveModes.Submit, job.ExportJobId, ExportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ExportErrorCodes.SubmissionRefusals.Contains(ex.ErrorCode))
        {
            await RefuseAsync(context, job.ExportJobId, scope, digest, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (AuthorityClientException ex) when (ExportErrorCodes.FinalSubmissionRefusals.Contains(ex.ErrorCode))
        {
            // C12 review finding 4: a missing or unavailable step-up, or an invalid session, ends this submission at once (Failed; a replay of
            // the same key gets the same answer); the user submits again (a new key) once step-up or the session is available.
            await RefuseAsync(context, job.ExportJobId, scope, digest, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (AuthorityClientException ex)
        {
            // A transient outage: the job stays Admitted without an authorization, so the same key can try again (it stops counting toward
            // the open-job limit after AdmissionWindow, and the sweeper ends it).
            throw ExportErrorCodes.Map(ex);
        }

        // Phase C17: a governance export may have no record (definitions only); a projection export always has one.
        if (resolution.ExportJobId != job.ExportJobId || resolution.ExportAuthorizationId is not { } authorizationId || (resolution.Records.Count == 0 && !scope.IsGovernance))
        {
            throw new BusinessException("AUTHORITY_RESPONSE_INVALID", 502, "the Authority's export authorization did not match the request");
        }

        await using (var business = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await business.FindExportJobAsync(context.OrganizationId, context.LocalUserId, job.ExportJobId, cancellationToken).ConfigureAwait(false) ?? throw ExportErrorCodes.JobNotFound();
            if (tracked.AuthorityExportAuthorizationId is null)
            {
                var now = clock.GetUtcNow();
                var rows = resolution.Records.Select((r, i) => new ExportJobRecord
                {
                    ExportJobRecordId = Guid.CreateVersion7(),
                    TenantId = context.OrganizationId,
                    ExportJobId = tracked.ExportJobId,
                    FormRecordId = r.FormRecordId,
                    FormDefinitionId = r.FormDefinitionId,
                    ParentFormRecordId = r.ParentFormRecordId,
                    RecordSequenceNumber = i + 1,
                    ExportedCommittedOperationId = r.CommittedOperationId,
                    ExportedContentRevision = r.CommittedContentRevision,
                }).ToList();
                if (ExportJobLifecycle.RecordSetDigest(rows) != resolution.RecordSetDigestHex)
                {
                    throw new BusinessException("AUTHORITY_RESPONSE_INVALID", 502, "the Authority's record set does not match its digest");
                }

                tracked.AuthorityExportAuthorizationId = authorizationId;
                tracked.ScopeDigestHex = resolution.ScopeDigestHex;
                tracked.RecordSetDigestHex = resolution.RecordSetDigestHex;
                tracked.ScopeExpiresOn = resolution.ScopeExpiresOn;
                tracked.GenerationDeadlineOn = resolution.GenerationDeadlineOn;
                tracked.TotalRecordCount = rows.Count;
                tracked.ExcludedChallengedRecordCount = resolution.ExcludedChallengedRecordCount;
                ExportJobLifecycle.Touch(tracked, now);
                business.AddExportJobRecords(rows);
                AuditRecorder.Record(business, context, clock, AuditCategories.Record, AuditActions.ExportRequested, "export authorized by the Authority and queued", formDefinitionId: scope.FormDefinitionId,
                    targetEntityType: "ExportJob", targetEntityId: tracked.ExportJobId,
                    metadata: new { exportJobId = tracked.ExportJobId, exportIntent = scope.Intent, exportFormat = scope.Format, scopeKind = scope.ScopeKind, recordCount = rows.Count, scopeDigest = resolution.ScopeDigestHex, recordSetDigest = resolution.RecordSetDigestHex,
                        dataGovernanceGrantId = scope.DataGovernanceGrantId, recordHistoryIncluded = scope.RecordHistoryIncluded, excludedChallengedRecordCount = resolution.ExcludedChallengedRecordCount });
                await business.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return ExportJobLifecycle.ToResponse(tracked);
        }
    }

    public async Task<ExportJobResponse> GetAsync(RequestContext context, Guid exportJobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        return job is null || job.AuthorityExportAuthorizationId is null ? throw ExportErrorCodes.JobNotFound() : ExportJobLifecycle.ToResponse(job, includeWithheldDocuments: true);
    }

    public async Task<ExportJobPageResponse> ListAsync(RequestContext context, string? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        DateTimeOffset? before = null;
        Guid? beforeId = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            (before, beforeId) = ParseCursor(cursor);
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var rows = await scope.GetExportJobsOfRequesterAsync(context.OrganizationId, context.LocalUserId, before, beforeId, PageSize + 1, cancellationToken).ConfigureAwait(false);
        var page = rows.Take(PageSize).ToList();
        var next = rows.Count > PageSize ? Cursor(page[^1]) : null;
        return new ExportJobPageResponse(page.Select(ExportJobLifecycle.ToResponse).ToList(), next);
    }

    /// <summary>Cancel (If-Match): the requester, any non-terminal state or Ready. The Authority revokes at once; an in-flight step fails its next check.</summary>
    public async Task<ExportJobResponse> CancelAsync(RequestContext context, Guid exportJobId, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var job = await GetTrackedAsync(context, exportJobId, cancellationToken).ConfigureAwait(false);
        ExportJobLifecycle.RequireIfMatch(job, ifMatch);
        if (ExportJobStates.IsTerminal(job.ExportJobState))
        {
            throw new BusinessException(ExportErrorCodes.NotCancellable, 409, "the export has already ended");
        }

        try
        {
            await authority.RevokeAsync(context.ToDelegatedUser(), new AuthorityRevokeExportRequest(context.OrganizationId, job.AuthorityExportAuthorizationId, null, "CANCELLED"), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw ExportErrorCodes.Map(ex);
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false) ?? throw ExportErrorCodes.JobNotFound();
        if (!ExportJobStates.IsTerminal(tracked.ExportJobState))
        {
            ExportJobLifecycle.Move(tracked, ExportJobStates.Cancelled, clock.GetUtcNow());
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ExportCancelled, "export cancelled by the requester", targetEntityType: "ExportJob", targetEntityId: exportJobId, metadata: new { exportJobId });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return ExportJobLifecycle.ToResponse(tracked);
    }

    /// <summary>Retry (If-Match): a Failed job with a retryable code continues from its last committed part (Failed → Generating).</summary>
    public async Task<ExportJobResponse> RetryAsync(RequestContext context, Guid exportJobId, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        if (job is null || job.AuthorityExportAuthorizationId is null)
        {
            throw ExportErrorCodes.JobNotFound();
        }

        ExportJobLifecycle.RequireIfMatch(job, ifMatch);
        var now = clock.GetUtcNow();
        if (job.ExportJobState != ExportJobStates.Failed || !ExportErrorCodes.IsRetryable(job.LastErrorCode) || now >= (job.GenerationDeadlineOn ?? DateTimeOffset.MinValue))
        {
            throw new BusinessException(ExportErrorCodes.NotRetryable, 409, "only an export that failed for a transient reason, before its deadline, can be retried");
        }

        job.ConsecutiveFailureCount = 0;
        job.LastErrorCode = null;
        ExportJobLifecycle.Move(job, ExportJobStates.Generating, now);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ExportJobLifecycle.ToResponse(job);
    }

    private async Task<ExportJob> GetTrackedAsync(RequestContext context, Guid exportJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        return job is null || job.AuthorityExportAuthorizationId is null ? throw ExportErrorCodes.JobNotFound() : job;
    }

    private async Task RefuseAsync(RequestContext context, Guid exportJobId, ExportScope scope, string digest, string code, CancellationToken cancellationToken)
    {
        await using var business = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
        var job = await business.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, CancellationToken.None).ConfigureAwait(false);
        if (job is not null && job.ExportJobState == ExportJobStates.Admitted && job.AuthorityExportAuthorizationId is null)
        {
            job.LastErrorCode = code;
            ExportJobLifecycle.Move(job, ExportJobStates.Failed, clock.GetUtcNow());
        }

        // DR-14: the reason, the request digest and the requested ids exactly as supplied (non-enumeration constrains the response, not the audit).
        AuditRecorder.Record(business, context, clock, AuditCategories.Record, AuditActions.ExportRefused, "export request refused", formDefinitionId: scope.FormDefinitionId, targetEntityType: "ExportJob", targetEntityId: exportJobId,
            metadata: new { reasonCode = code, exportFormat = scope.Format, scopeKind = scope.ScopeKind, requestDigest = digest, requestedFormRecordIds = (scope.FormRecordIds ?? []).Select(id => id.ToString("D")).ToList() }, outcome: "Denied");
        await business.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        _ = cancellationToken;
    }

    private async Task<Dictionary<Guid, string>> LabelsAsync(RequestContext context, IReadOnlyList<Guid> formDefinitionIds, CancellationToken cancellationToken)
    {
        var labels = new Dictionary<Guid, string>();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        foreach (var formId in formDefinitionIds)
        {
            var definition = await scope.FindFormDefinitionAsync(context.OrganizationId, formId, cancellationToken).ConfigureAwait(false);
            if (definition is null)
            {
                continue;
            }

            var layout = definition.CurrentFormVersionId is { } versionId && await scope.FindFormVersionAsync(versionId, cancellationToken).ConfigureAwait(false) is { } version && version.FormDefinitionId == formId
                ? FormLayoutCodec.Parse(version.LayoutJson) : null;
            foreach (var field in await scope.GetFieldDefinitionsAsync(formId, cancellationToken).ConfigureAwait(false))
            {
                var element = layout?.Elements.FirstOrDefault(e => e.FieldDefinitionId == field.FieldDefinitionId);
                labels[field.FieldDefinitionId] = !string.IsNullOrWhiteSpace(element?.Label) ? element!.Label : string.IsNullOrWhiteSpace(field.FieldDisplayName) ? field.FieldKey : field.FieldDisplayName;
            }
        }

        return labels;
    }

    private static string Cursor(ExportJob job) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(job.CreatedOn.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":" + job.ExportJobId.ToString("N"))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (DateTimeOffset, Guid) ParseCursor(string cursor)
    {
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - (padded.Length % 4)) % 4);
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split(':');
            if (parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && Guid.TryParseExact(parts[1], "N", out var id))
            {
                return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
            }
        }
        catch (FormatException)
        {
        }

        throw new BusinessException("INVALID_CURSOR", 422, "cursor is not valid");
    }
}
