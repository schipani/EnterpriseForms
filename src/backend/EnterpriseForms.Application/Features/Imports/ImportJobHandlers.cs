using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.SecurityOperations;

namespace EnterpriseForms.Application.Features.Imports;

/// <summary>One duplicate collision group as stored on <c>import_jobs.duplicate_resolution_json</c> (row numbers and the explicit choice; no source keys).</summary>
public sealed record ImportCollisionGroup(int CollisionGroup, string CollisionKind, IReadOnlyList<int> RowNumbers, string? Choice);

public static class ImportCollisionKinds
{
    public const string Ledger = "Ledger";
    public const string WithinSource = "WithinSource";
    public const string SourceReupload = "SourceReupload";
}

public static class ImportDuplicateChoices
{
    public const string Exclude = "Exclude";
    public const string ImportAsNew = "ImportAsNew";
}

/// <summary>
/// Phase C13 WP2 (WP-0 §3.2, §3.3, §3.9, §5): job creation, the PB-07 chunked source upload, source completion, mapping, duplicate choices, the
/// caller's job list and job, and report download. The Authority decides permissions (import_records and create_record at creation and at
/// completion; the approval binds everything); business rows are hints. Nothing here creates a record or an Authority security command.
/// </summary>
public sealed class ImportJobHandlers(
    IBusinessStore store,
    IImportAuthorizationAuthority imports,
    IBrowserSessionStateAuthority sessions,
    ImportSourceStore sources,
    ISecurityIncidentRecorder incidents,
    TimeProvider clock,
    ImportOptions options,
    FormRecords.Values.IOptionAvailabilitySource? availabilitySource = null)
{
    public const int PageSize = 25;

    /// <summary>The report's stored ciphertext is missing or does not authenticate (DOC-MO1 semantics; never a 500 and never a substituted report).</summary>
    public const string ReportIntegrityFailedCode = "IMPORT_REPORT_INTEGRITY_FAILED";

    public const int ResponseIssueLimit = 100;

    public async Task<ImportJobResponse> CreateAsync(RequestContext context, CreateImportRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ImportJobLifecycle.RequireSession(context);
        if (request.TargetFormDefinitionId == Guid.Empty)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a target form is required") { Reason = ErrorReason.Of("TARGET_FORM_REQUIRED") };
        }

        await RequireImportPermissionAsync(imports, context, [request.TargetFormDefinitionId], cancellationToken).ConfigureAwait(false);
        var keyDigest = ImportDigests.Sha256Hex(idempotencyKey);
        var requestDigest = ImportDigests.Sha256Hex("create:" + request.TargetFormDefinitionId.ToString("D"));
        var now = clock.GetUtcNow();
        var job = new ImportJob
        {
            ImportJobId = Guid.CreateVersion7(),
            TenantId = context.OrganizationId,
            RequestedByUserId = context.LocalUserId,
            TargetFormDefinitionId = request.TargetFormDefinitionId,
            IdempotencyKeyDigest = keyDigest,
            RequestDigestHex = requestDigest,
            ImportJobState = ImportJobStates.Created,
            ValidatorRuleSetVersion = ImportJobLifecycle.ValidatorRuleSetVersion,
            CreatedOn = now,
            JobModifiedOn = now,
            ExpiresOn = now.AddHours(options.AbandonmentHours),
        };

        // The job seed is generated with the job (design: at the dry run) so excluded JSON source keys can be stored as keyed MACs; it is
        // sealed under import-staging (object kind JobSeed) and its digest is bound at approval.
        var seed = await sources.CreateSeedAsync(job, cancellationToken).ConfigureAwait(false);
        CryptographicOperations.ZeroMemory(seed);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.EnsureTenantAndUserProjectionAsync(context.OrganizationId, context.LocalUserId, context.IssuerUri, context.SubjectIdentifier, context.DisplayName, cancellationToken).ConfigureAwait(false);
        await scope.AcquireImportSubmissionLockAsync(context.OrganizationId, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        var existing = await scope.FindImportJobByIdempotencyKeyDigestAsync(context.OrganizationId, context.LocalUserId, keyDigest, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.RequestDigestHex == requestDigest
                ? await ToResponseAsync(scope, existing, cancellationToken).ConfigureAwait(false)
                : throw new BusinessException("IDEMPOTENCY_KEY_REUSED", 422, "this Idempotency-Key was used for a different import request");
        }

        if (await scope.CountOpenImportJobsAsync(context.OrganizationId, context.LocalUserId, cancellationToken).ConfigureAwait(false) >= options.MaximumOpenJobsPerUser)
        {
            throw new BusinessException(ImportErrorCodes.LimitReached, 429, "you already have the maximum number of imports in progress");
        }

        scope.AddImportJob(job);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ImportSubmitted, "import job created", formDefinitionId: request.TargetFormDefinitionId, targetEntityType: "ImportJob", targetEntityId: job.ImportJobId,
            metadata: new { importJobId = job.ImportJobId });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await ToResponseAsync(scope, job, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One acknowledged 4 MiB source chunk (1-based). A chunk already received is acknowledged again, never replaced.</summary>
    public async Task<ImportSourceChunkReceiptResponse> AcceptChunkAsync(RequestContext context, Guid importJobId, int chunkNumber, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        if (job.ImportJobState != ImportJobStates.Created)
        {
            throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "the source of this import is already complete");
        }

        var maximumChunks = (int)((options.MaximumArchiveBytes + ImportSourceStore.ChunkBytes - 1) / ImportSourceStore.ChunkBytes);
        if (chunkNumber < 1 || chunkNumber > maximumChunks || content.Length is < 1 or > ImportSourceStore.ChunkBytes)
        {
            throw new BusinessException(ImportErrorCodes.ChunkInvalid, 422, "chunks are numbered from 1 and hold 1 byte to 4 MiB");
        }

        List<ImportJobPart> parts;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = await scope.GetImportJobPartsAsync(importJobId, cancellationToken).ConfigureAwait(false);
        }

        var committed = parts.Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).ToList();
        if (committed.FirstOrDefault(p => p.PartSequenceNumber == chunkNumber) is { } received)
        {
            return new ImportSourceChunkReceiptResponse(importJobId, chunkNumber, received.PlaintextByteLength, committed.Select(p => p.PartSequenceNumber).Order().ToList(), true);
        }

        if (committed.Sum(p => p.PlaintextByteLength) + content.Length > options.MaximumArchiveBytes)
        {
            throw new BusinessException(ImportSourceErrorCodes.LimitExceeded, 413, "the source exceeds the maximum import size");
        }

        try
        {
            var part = await sources.WriteSourceChunkAsync(job, chunkNumber, content, cancellationToken).ConfigureAwait(false);
            return new ImportSourceChunkReceiptResponse(importJobId, chunkNumber, part.PlaintextByteLength, committed.Select(p => p.PartSequenceNumber).Append(chunkNumber).Order().ToList(), false);
        }
        catch (IOException)
        {
            throw new BusinessException(ImportErrorCodes.StorageUnavailable, 503, "storage is unavailable; send the chunk again");
        }
        catch (EncryptionUnavailableException)
        {
            throw new BusinessException(ImportErrorCodes.EncryptionUnavailable, 503, "encryption is unavailable; send the chunk again");
        }
    }

    /// <summary>
    /// Completes the source: the chunks must be exactly 1..n, every chunk but the last 4 MiB, of the declared total. The format is identified
    /// from content; the parts digest (§3.3) is computed and stored; the importer's permissions are checked again.
    /// </summary>
    public async Task<ImportJobResponse> CompleteSourceAsync(RequestContext context, Guid importJobId, CompleteImportSourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        if (job.ImportJobState != ImportJobStates.Created)
        {
            return await GetAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        }

        await RequireImportPermissionAsync(imports, context, [job.TargetFormDefinitionId], cancellationToken).ConfigureAwait(false);
        List<ImportJobPart> committed;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            committed = (await scope.GetImportJobPartsAsync(importJobId, cancellationToken).ConfigureAwait(false))
                .Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).OrderBy(p => p.PartSequenceNumber).ToList();
        }

        if (request.ChunkCount < 1 || committed.Count != request.ChunkCount || committed.Where((p, i) => p.PartSequenceNumber != i + 1).Any()
            || committed.Take(committed.Count - 1).Any(p => p.PlaintextByteLength != ImportSourceStore.ChunkBytes) || committed.Sum(p => p.PlaintextByteLength) != request.SourceBytes)
        {
            throw new BusinessException(ImportErrorCodes.SourceIncomplete, 409, "the received chunks do not form the declared source");
        }

        string format;
        try
        {
            var bytes = sources.Open(job, committed);
            await using var head = await bytes.OpenAsync(0, Math.Min(4096, bytes.Length), cancellationToken).ConfigureAwait(false);
            var buffer = new byte[(int)head.Length];
            await head.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
            format = ImportSourceSniffer.Detect(buffer);
        }
        catch (ImportSourceException ex)
        {
            await RefuseSourceAsync(context, importJobId, ex.Code, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ex.Code, 422, "the import source format is not supported");
        }
        catch (IOException)
        {
            throw new BusinessException(ImportErrorCodes.StorageUnavailable, 503, "storage is unavailable; complete the source again");
        }

        var limit = format == ImportSourceFormats.JsonArchive ? options.MaximumArchiveBytes : options.MaximumTextSourceBytes;
        if (request.SourceBytes > limit)
        {
            await RefuseSourceAsync(context, importJobId, ImportSourceErrorCodes.LimitExceeded, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ImportSourceErrorCodes.LimitExceeded, 413, "the source exceeds the maximum size of its format");
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
            if (tracked.ImportJobState == ImportJobStates.Created)
            {
                tracked.ImportSourceFormat = format;
                tracked.SourceByteLength = request.SourceBytes;
                tracked.ReceivedPartCount = committed.Count;
                tracked.PartsDigestHex = ImportDigests.PartsDigest(committed);
                ImportJobLifecycle.Move(tracked, ImportJobStates.Uploaded, clock.GetUtcNow());
                AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ImportSourceUploaded, "import source uploaded and identified", formDefinitionId: tracked.TargetFormDefinitionId,
                    targetEntityType: "ImportJob", targetEntityId: importJobId,
                    metadata: new { importJobId, sourceFormat = format, partCount = committed.Count, sourceBytes = request.SourceBytes, partsDigest = tracked.PartsDigestHex });
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return await GetAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stores the mapping (If-Match). A changed mapping invalidates an earlier dry run (the job returns to Uploaded).</summary>
    public async Task<ImportJobResponse> UpdateMappingAsync(RequestContext context, Guid importJobId, UpdateImportMappingRequest request, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        ImportJobLifecycle.RequireIfMatch(job, ifMatch);
        if (job.ImportJobState is not (ImportJobStates.Uploaded or ImportJobStates.Validated or ImportJobStates.ReviewRequired) || job.AuthorityImportAuthorizationId is not null)
        {
            throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "the mapping can change only before approval, once the source is complete");
        }

        var seed = await sources.OpenSeedAsync(job, cancellationToken).ConfigureAwait(false);
        ImportMappingConfiguration mapping;
        try
        {
            mapping = ImportMappingConfiguration.From(request, job.ImportSourceFormat ?? string.Empty, key => ImportDigests.MappingKeyMac(seed, key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }

        // Phase C14b (WP-0 §3.6, m5): the interpretation time zone must be enabled for the organization (server-side, not only the picker).
        if (availabilitySource is not null)
        {
            Planning.ImportPlanner.RequireEnabledZone(mapping.Presets.TimeZone, await availabilitySource.GetAsync(context, cancellationToken).ConfigureAwait(false));
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
        ImportJobLifecycle.RequireIfMatch(tracked, ifMatch);
        tracked.MappingConfigurationJson = mapping.Serialize();
        tracked.OwnerSubjectKind = mapping.OwnerSubjectKind;
        tracked.OwnerTeamId = mapping.OwnerTeamId;
        tracked.DuplicateDetectionEnabled = mapping.DuplicateDetection;
        tracked.DuplicateResolutionJson = null;
        tracked.DryRunDigestHex = null;
        if (tracked.ImportJobState != ImportJobStates.Uploaded)
        {
            ImportJobLifecycle.Move(tracked, ImportJobStates.Uploaded, clock.GetUtcNow());
        }
        else
        {
            ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await ToResponseAsync(scope, tracked, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImportJobResponse> GetAsync(RequestContext context, Guid importJobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
        return await ToResponseAsync(scope, job, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImportJobPageResponse> ListAsync(RequestContext context, string? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        DateTimeOffset? before = null;
        Guid? beforeId = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            (before, beforeId) = ParseCursor(cursor);
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var rows = await scope.GetImportJobsOfRequesterAsync(context.OrganizationId, context.LocalUserId, before, beforeId, PageSize + 1, cancellationToken).ConfigureAwait(false);
        var page = rows.Take(PageSize).ToList();
        var responses = new List<ImportJobResponse>();
        foreach (var job in page)
        {
            responses.Add(Summary(job, [], [], []));
        }

        return new ImportJobPageResponse(responses, rows.Count > PageSize ? Cursor(page[^1]) : null);
    }

    /// <summary>
    /// A report download (§3.12): the importer only, the session and import permission rechecked (CONS-23 style), the encrypted report
    /// decrypted in memory, served as an attachment with no-store (the endpoint sets the headers).
    /// </summary>
    public async Task<(string FileName, byte[] Content)> DownloadReportAsync(RequestContext context, Guid importJobId, string reportKind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var session = ImportJobLifecycle.RequireSession(context);
        var kind = ImportReportKinds.All.FirstOrDefault(k => string.Equals(k, reportKind, StringComparison.OrdinalIgnoreCase)) ?? throw new BusinessException("NOT_FOUND", 404, "unknown report kind");
        var job = await LoadAsync(context, importJobId, cancellationToken).ConfigureAwait(false);
        var state = await sessions.ValidateSessionAsync(context.ToDelegatedUser(), session, cancellationToken).ConfigureAwait(false);
        if (!state.Valid)
        {
            throw new BusinessException(ImportErrorCodes.SessionRequired, 401, "the session ended; sign in again");
        }

        try
        {
            await RequireImportPermissionAsync(imports, context, [job.TargetFormDefinitionId], cancellationToken).ConfigureAwait(false);
        }
        catch (BusinessException)
        {
            throw ImportErrorCodes.JobNotFound();
        }

        // Third AI review M-A (defence in depth): once a job's artifacts are erased no report is served, even if a part were left unpurged (the
        // 7-day crypto-erasure, WP-0 §3.12, §3.14).
        if (job.ArtifactsErasedOn is not null)
        {
            throw new BusinessException(ImportErrorCodes.ReportNotReady, 409, "this report is not available");
        }

        ImportJobPart? part;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            part = (await scope.GetImportJobPartsAsync(importJobId, cancellationToken).ConfigureAwait(false))
                .Where(p => p.PartContentKindName == ImportPartKinds.Report && p.ReportKindName == kind && p.PartCommittedOn is not null && p.PartPurgedOn is null)
                .OrderByDescending(p => p.PartSequenceNumber).ThenByDescending(p => p.PartCreatedOn).FirstOrDefault();
        }

        if (part is null)
        {
            throw new BusinessException(ImportErrorCodes.ReportNotReady, 409, "this report is not available");
        }

        byte[] content;
        try
        {
            content = await sources.ReadReportAsync(job, part, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            throw new BusinessException(ImportErrorCodes.StorageUnavailable, 503, "storage is unavailable; try again");
        }
        catch (ImportIntegrityException ex)
        {
            // AI review m5 (DOC-MO1): a report blob that storage confirms missing, or one that fails its digest or authentication, releases
            // nothing; the integrity incident is recorded and the answer is a classified 423, not a 500.
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, null, "ImportReportDownload", ex.ReasonCode), CancellationToken.None).ConfigureAwait(false);
            await using (var failed = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false))
            {
                AuditRecorder.Record(failed, context, clock, AuditCategories.Record, AuditActions.ImportReportDownloaded, "import report not released: its stored content failed integrity verification",
                    formDefinitionId: job.TargetFormDefinitionId, targetEntityType: "ImportJob", targetEntityId: importJobId, metadata: new { importJobId, reportKind = kind }, outcome: "Failed");
                await failed.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            throw new BusinessException(ReportIntegrityFailedCode, 423, "the stored report failed integrity verification; nothing was released and the problem was reported");
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ImportReportDownloaded, "import report downloaded", formDefinitionId: job.TargetFormDefinitionId, targetEntityType: "ImportJob",
                targetEntityId: importJobId, metadata: new { importJobId, reportKind = kind });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return (string.Create(CultureInfo.InvariantCulture, $"import-{importJobId:N}-{kind.ToLowerInvariant()}.csv"), content);
    }

    /// <summary>The import permission and record creation on every named form (Authority decisions); one 403 code, no detail about which is missing.</summary>
    public static async Task RequireImportPermissionAsync(IImportAuthorizationAuthority imports, RequestContext context, IReadOnlyList<Guid> formDefinitionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(imports);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var answer = await imports.CheckPermissionAsync(context.ToDelegatedUser(), new AuthorityCheckImportPermissionRequest(context.OrganizationId, formDefinitionIds.Distinct().ToList()), cancellationToken).ConfigureAwait(false);
            if (!answer.Allowed)
            {
                throw Refused();
            }
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == FormArchival.Code)
        {
            throw FormArchival.Exception(); // Phase C16: an archived form takes no imports
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityImportErrorCodes.PermissionRequired || ex.HttpStatusCode is 403 or 404)
        {
            throw Refused();
        }

        static BusinessException Refused() => new(AuthorityImportErrorCodes.PermissionRequired, 403, "importing records into this form requires the import permission and record creation");
    }

    internal async Task<ImportJob> LoadAsync(RequestContext context, Guid importJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrorCodes.JobNotFound();
    }

    private async Task RefuseSourceAsync(RequestContext context, Guid importJobId, string code, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
        var job = await scope.FindImportJobAsync(context.OrganizationId, context.LocalUserId, importJobId, CancellationToken.None).ConfigureAwait(false);
        if (job is not null && !ImportJobStates.IsTerminal(job.ImportJobState))
        {
            job.LastErrorCode = code;
            ImportJobLifecycle.Move(job, ImportJobStates.Failed, clock.GetUtcNow(), code);
        }

        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ImportSourceRejected, "import source rejected", targetEntityType: "ImportJob", targetEntityId: importJobId,
            metadata: new { importJobId, reasonCode = code }, outcome: "Denied");
        await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        _ = cancellationToken;
    }

    private static int IssuePriority(ImportJobRow row)
    {
        if (row.RowOutcomeCode != ImportRowOutcomes.Valid && row.RowOutcomeCode != ImportRowOutcomes.Committed)
        {
            return 0;
        }

        var parsed = ImportRowIssues.Parse(row.RowIssueCodesJson);
        return parsed.FieldKeys.Count > 0 || parsed.Codes.Any(c => c != ImportIssueCodes.OwnerClaimIgnored) ? 1 : 2;
    }

    public static async Task<ImportJobResponse> ToResponseAsync(IBusinessScope scope, ImportJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(job);
        var parts = await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
        var rows = await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
        var received = parts.Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).Select(p => p.PartSequenceNumber).Distinct().Order().ToList();
        var reports = parts.Where(p => job.ArtifactsErasedOn is null && p.PartContentKindName == ImportPartKinds.Report && p.PartCommittedOn is not null && p.PartPurgedOn is null).Select(p => p.ReportKindName!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var issues = rows.Where(r => r.RowOutcomeCode != ImportRowOutcomes.Valid && r.RowOutcomeCode != ImportRowOutcomes.Committed
                || (r.RowIssueCodesJson is not null && (ImportRowIssues.Parse(r.RowIssueCodesJson) is var hinted) && (hinted.Codes.Count > 0 || hinted.FieldKeys.Count > 0 || hinted.ColumnIndexes.Count > 0)))
            .OrderBy(IssuePriority) // C-221 re-review m-4: stable; errors first, then other hints, then rows whose only hint is an ignored ownership column
            .Take(ResponseIssueLimit)
            .Select(r =>
            {
                var parsed = ImportRowIssues.Parse(r.RowIssueCodesJson);
                return new ImportRowIssueResponse(r.RowNumber, r.ItemPath, r.RowOutcomeCode, parsed.Codes, parsed.FieldKeys, parsed.ColumnIndexes);
            }).ToList();
        return Summary(job, received, reports, issues) with { SavedMapping = SavedMapping(job) };
    }

    /// <summary>
    /// The stored mapping as the importer saved it (structure only: no value, no header; JSON exclusions are keyed MACs and are only counted).
    /// Null while no mapping is saved, or when the stored form cannot be read (the dry run then refuses it with IMPORT_MAPPING_INVALID).
    /// </summary>
    public static ImportSavedMappingResponse? SavedMapping(ImportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrEmpty(job.MappingConfigurationJson))
        {
            return null;
        }

        ImportMappingConfiguration mapping;
        try
        {
            mapping = ImportMappingConfiguration.Parse(job.MappingConfigurationJson);
        }
        catch (BusinessException)
        {
            return null;
        }

        return new ImportSavedMappingResponse(mapping.Columns, mapping.ExcludedFieldIds, mapping.ExcludedSourceKeyMacs.Count, mapping.ExcludeFieldsNotInTargetVersion, mapping.Presets,
            mapping.OwnerSubjectKind, mapping.OwnerTeamId, mapping.DuplicateDetection);
    }

    public static IReadOnlyList<ImportCollisionGroup> CollisionGroups(ImportJob job) =>
        string.IsNullOrEmpty(job.DuplicateResolutionJson) ? [] : JsonSerializer.Deserialize<List<ImportCollisionGroup>>(job.DuplicateResolutionJson, JsonOptions) ?? [];

    public static string? SerializeCollisionGroups(IReadOnlyList<ImportCollisionGroup> groups) => groups.Count == 0 ? null : JsonSerializer.Serialize(groups, JsonOptions);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static ImportJobResponse Summary(ImportJob job, IReadOnlyList<int> received, IReadOnlyList<string> reports, IReadOnlyList<ImportRowIssueResponse> issues) =>
        new(job.ImportJobId, job.TenantId, job.TargetFormDefinitionId, job.TargetFormVersionId, job.ImportSourceFormat, job.ImportJobState, job.ImportJobRevision, ImportJobLifecycle.ETag(job),
            job.SourceByteLength, received, job.ItemCount, job.ValidItemCount, job.ErrorItemCount, job.ExcludedItemCount, job.DocumentEntryCount, job.CommittedItemCount, job.RegisteredOnlyItemCount,
            job.NotStartedItemCount, job.RejectedDocumentCount, job.CommittedDocumentVersionCount, job.OwnerSubjectKind, job.OwnerTeamId, job.DuplicateDetectionEnabled, job.MappingConfigurationJson is not null,
            job.LastErrorCode, job.StateReasonCode, (job.ImportJobState is ImportJobStates.Paused or ImportJobStates.ScanPending) || (!ImportJobStates.IsTerminal(job.ImportJobState) && ImportErrorCodes.IsRetryable(job.LastErrorCode)),
            job.CreatedOn, job.DryRunCompletedOn, job.ApprovedOn, job.ExpiresOn, job.TerminalOn, true, reports,
            CollisionGroups(job).Select(g => new ImportCollisionGroupResponse(g.CollisionGroup, g.CollisionKind, g.RowNumbers, g.Choice)).ToList(), issues,
            OutcomesProvisional: Execution.ImportEvidenceReconciler.OutcomesProvisional(job), OutcomesCorrectionStopped: Execution.ImportEvidenceReconciler.OutcomesCorrectionStopped(job),
            SourceWithheldDocumentCount: job.SourceWithheldDocumentCount, PartialSource: job.SourceWithheldDocumentCount > 0, SourceManifestSha256Hex: job.SourceManifestSha256Hex);

    private static string Cursor(ImportJob job) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(job.CreatedOn.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":" + job.ImportJobId.ToString("N"))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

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
