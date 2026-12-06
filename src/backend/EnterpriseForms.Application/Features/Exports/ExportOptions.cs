using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Integrity.Exports;

namespace EnterpriseForms.Application.Features.Exports;

/// <summary>
/// Business configuration section <c>Exports</c> (WP-0 §8 engineering defaults; PB-09: validated at startup, replaced by staging benchmarks).
/// <see cref="TrustedSealKeyFingerprints"/>: SHA-256 fingerprints (lower-case hex) of the export manifest seal keys this business host
/// accepts in addition to the Authority's own pins (published with release evidence, PB-12); empty means the Authority's pins alone.
/// </summary>
public sealed class ExportOptions
{
    public const string SectionName = "Exports";

    public int MaximumRecords { get; set; } = 500;

    public int MaximumDocuments { get; set; } = 1000;

    public long MaximumArtifactBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    public int MaximumOpenJobsPerUser { get; set; } = 3;

    public int StepRecordLimit { get; set; } = 25;

    public long StepByteLimit { get; set; } = 64L * 1024 * 1024;

    public int StepTimeLimitSeconds { get; set; } = 10;

    public int PublicationStepRecordLimit { get; set; } = 50;

    public int MaximumConsecutiveFailures { get; set; } = 5;

    public int LeaseSeconds { get; set; } = 120;

    public int ReadyLifetimeHours { get; set; } = 24;

    public int UncommittedAttemptSweepMinutes { get; set; } = 60;

    public int SweepIntervalSeconds { get; set; } = 60;

    /// <summary>Plaintext bytes per part before a new part attempt is opened (a larger document continues as chunks in the next part).</summary>
    public long PartPlaintextBytes { get; set; } = 64L * 1024 * 1024;

    public List<string> TrustedSealKeyFingerprints { get; set; } = [];

    /// <summary>Phase C17: records per governance export (FullTenantAuthorized, MigrationPackage), children included.</summary>
    public int MaximumGovernanceRecords { get; set; } = 2000;

    /// <summary>Phase C17: document versions per governance export.</summary>
    public int MaximumGovernanceDocuments { get; set; } = 5000;

    /// <summary>Phase C17: earlier revisions per record in a MigrationPackage (the newest are kept; the Authority enforces its own bound).</summary>
    public int MaximumHistoryRevisionsPerRecord { get; set; } = 50;

    public void Validate()
    {
        if (MaximumRecords is < 1 or > 500 || MaximumDocuments is < 1 or > 1000 || MaximumArtifactBytes is < 1 or > 2L * 1024 * 1024 * 1024 || MaximumOpenJobsPerUser is < 1 or > 3
            || StepRecordLimit is < 1 or > 25 || StepByteLimit is < 1024 or > 64L * 1024 * 1024 || StepTimeLimitSeconds is < 1 or > 10 || PublicationStepRecordLimit is < 1 or > 50
            || MaximumConsecutiveFailures is < 1 or > 5 || LeaseSeconds is < 30 or > 600 || ReadyLifetimeHours is < 1 or > 24 || UncommittedAttemptSweepMinutes is < 5 or > 60
            || SweepIntervalSeconds is < 5 or > 600 || PartPlaintextBytes is < 1024 or > 64L * 1024 * 1024
            || MaximumGovernanceRecords is < 1 or > 10000 || MaximumGovernanceDocuments is < 1 or > 20000 || MaximumHistoryRevisionsPerRecord is < 1 or > 100
            || TrustedSealKeyFingerprints.Any(f => !ExportManifestSealV1.IsDigestHex(f)))
        {
            throw new InvalidOperationException("Exports: bounds outside the WP-0 §8 defaults (never larger), or a trusted seal fingerprint that is not lower-case SHA-256 hex; refusing to start.");
        }
    }

    /// <summary>The environments where the Authority's own pins may stand alone (the synthetic Development/Test seal key).</summary>
    public static readonly IReadOnlyList<string> PinOptionalEnvironments = ["Development", "Testing"];

    /// <summary>
    /// C12 review finding 12 (defense in depth): outside Development/Testing this host must carry its own trusted seal fingerprints
    /// (published with release evidence, PB-12), so a manifest signature is never trusted on the Authority's pins alone. Exports are
    /// Unavailable there anyway until PRD-3; the refusal keeps that true if the signer is ever enabled.
    /// </summary>
    public void ValidateEnvironment(string environmentName)
    {
        if (!PinOptionalEnvironments.Contains(environmentName ?? string.Empty, StringComparer.OrdinalIgnoreCase) && TrustedSealKeyFingerprints.Count == 0)
        {
            throw new InvalidOperationException($"Exports:TrustedSealKeyFingerprints must be configured in {environmentName}; refusing to start.");
        }
    }
}

/// <summary>Codes of the business export API (WP-0 §5) beyond the Authority's own (which pass through unchanged).</summary>
public static class ExportErrorCodes
{
    public const string NotFound = "EXPORT_NOT_FOUND";
    public const string LimitReached = "EXPORT_LIMIT_REACHED";
    public const string NotReady = "EXPORT_NOT_READY";
    public const string Invalidated = "EXPORT_INVALIDATED";
    public const string Expired = "EXPORT_EXPIRED";
    public const string StepInProgress = "EXPORT_STEP_IN_PROGRESS";
    public const string StepConflict = "EXPORT_STEP_CONFLICT";
    public const string NotCancellable = "EXPORT_NOT_CANCELLABLE";
    public const string NotRetryable = "EXPORT_NOT_RETRYABLE";
    public const string SessionRequired = "EXPORT_SESSION_INVALID";
    public const string FieldNotExportable = "FIELD_NOT_EXPORTABLE";
    public const string ArtifactTooLarge = "EXPORT_SCOPE_TOO_LARGE";
    public const string SubmissionIncomplete = "SUBMISSION_INCOMPLETE";

    /// <summary>Failure codes a retry may continue from (transient outages); every other Failed job is final.</summary>
    public static readonly IReadOnlyList<string> Retryable = ["AUTHORITY_UNAVAILABLE", "STORAGE_UNAVAILABLE", "ENCRYPTION_UNAVAILABLE", "EXPORT_MANIFEST_SEAL_UNAVAILABLE", "AUTHORIZATION_STATE_CHANGED", "AUTHORITY_NOT_READY"];

    /// <summary>The Authority's scope refusals that end a submission (one answer; the job is never created for the requester).</summary>
    public static readonly IReadOnlySet<string> SubmissionRefusals = new HashSet<string>(StringComparer.Ordinal)
    {
        AuthorityExportErrorCodes.IntentNotAvailable, AuthorityExportErrorCodes.FormatNotAvailable, AuthorityExportErrorCodes.PermissionRequired,
        AuthorityExportErrorCodes.ScopeNotAvailable, AuthorityExportErrorCodes.ScopeTooLarge, AuthorityExportErrorCodes.FieldNotExportable,
        AuthorityExportErrorCodes.DataGovernanceGrantRequired,
    };

    /// <summary>Non-retryable refusals that end a submission at once although they are not scope answers (C12 review finding 4).</summary>
    public static readonly IReadOnlySet<string> FinalSubmissionRefusals = new HashSet<string>(StringComparer.Ordinal)
    {
        "STEP_UP_REQUIRED", "PB08_STEP_UP_NOT_AVAILABLE", AuthorityExportErrorCodes.SessionInvalid,
    };

    public static bool IsRetryable(string? code) => code is not null && Retryable.Contains(code);

    public static BusinessException JobNotFound() => new(NotFound, 404, "export not found");

    /// <summary>The uniform answer for an absent job, another user's or another organization's job (and the Authority's equivalent).</summary>
    public static Exception Map(AuthorityClientException ex) =>
        ex.ErrorCode == AuthorityExportErrorCodes.AuthorizationNotAvailable ? JobNotFound() : ex;

    public static int StatusOf(string code) => code switch
    {
        AuthorityExportErrorCodes.IntentNotAvailable or AuthorityExportErrorCodes.FormatNotAvailable or AuthorityExportErrorCodes.ScopeTooLarge or AuthorityExportErrorCodes.FieldNotExportable => 422,
        AuthorityExportErrorCodes.PermissionRequired or AuthorityExportErrorCodes.DataGovernanceGrantRequired or "STEP_UP_REQUIRED" or "PB08_STEP_UP_NOT_AVAILABLE" => 403,
        AuthorityExportErrorCodes.SessionInvalid => 401,
        AuthorityExportErrorCodes.ScopeNotAvailable => 404,
        _ => 409,
    };
}

/// <summary>The normalized scope of a request, shared by preview, submission, resume and the final publication re-resolution.</summary>
public sealed record ExportScope(string Intent, string Format, string ScopeKind, Guid? FormDefinitionId, IReadOnlyList<Guid>? FormRecordIds, bool DocumentsIncluded, bool RelatedRecordsIncluded,
    IReadOnlyList<Guid>? SelectedFieldDefinitionIds, string TimeZone, Guid? DataGovernanceGrantId = null, bool RecordHistoryIncluded = false)
{
    public bool IsGovernance => DataGovernanceGrantId is not null;

    public static ExportScope From(ExportScopeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return From(request.ExportIntent, request.ExportFormat, request.ScopeKind, request.FormDefinitionId, request.FormRecordIds, request.DocumentsIncluded, request.RelatedRecordsIncluded,
            request.SelectedFieldDefinitionIds, request.PresentationIanaTimeZoneId, request.DataGovernanceGrantId, request.RecordHistoryIncluded);
    }

    public static ExportScope From(CreateExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return From(request.ExportIntent, request.ExportFormat, request.ScopeKind, request.FormDefinitionId, request.FormRecordIds, request.DocumentsIncluded, request.RelatedRecordsIncluded,
            request.SelectedFieldDefinitionIds, request.PresentationIanaTimeZoneId, request.DataGovernanceGrantId, request.RecordHistoryIncluded);
    }

    public static ExportScope From(ExportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new(job.ExportIntentName, job.ExportFormatName, job.ExportScopeKindName, job.ScopeFormDefinitionId,
            job.RequestedFormRecordIds is null ? null : JsonSerializer.Deserialize<List<Guid>>(job.RequestedFormRecordIds),
            job.DocumentsIncluded, job.RelatedRecordsIncluded,
            job.SelectedFieldDefinitionIds is null ? null : JsonSerializer.Deserialize<List<Guid>>(job.SelectedFieldDefinitionIds), job.PresentationIanaTimeZoneId,
            job.DataGovernanceGrantId, job.RecordHistoryIncluded);
    }

    /// <summary>
    /// Validates what the business can validate locally (the Authority decides everything else). Unavailable intents and formats are refused
    /// with the Authority's codes so the answer is the same whichever side refuses; CSV is one form without documents or related records.
    /// </summary>
    private static ExportScope From(string? intent, string? format, string? scopeKind, Guid? formDefinitionId, IReadOnlyList<Guid>? recordIds, bool documents, bool related, IReadOnlyList<Guid>? selected, string? zone,
        Guid? grantId = null, bool history = false)
    {
        if (intent is ExportIntents.FullTenantAuthorized or ExportIntents.MigrationPackage)
        {
            return Governance(intent, format, scopeKind, formDefinitionId, recordIds, documents, related, selected, zone, grantId, history);
        }

        if (intent != ExportIntents.AuthorizedProjection)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "export_intent must be AuthorizedProjection, FullTenantAuthorized or MigrationPackage") { Reason = ErrorReason.Of("EXPORT_INTENT_INVALID") };
        }

        if (grantId is not null || history)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a data-governance grant and record history belong to the FullTenantAuthorized and MigrationPackage intents") { Reason = ErrorReason.Of("EXPORT_INTENT_INVALID") };
        }

        if (format is null || !ExportFormats.All.Contains(format))
        {
            throw new BusinessException(AuthorityExportErrorCodes.FormatNotAvailable, 422, "export_format must be JsonArchive or Csv");
        }

        if (format == ExportFormats.Csv && (documents || related))
        {
            throw new BusinessException(AuthorityExportErrorCodes.FormatNotAvailable, 422, "a CSV export has no documents or related records; use JsonArchive");
        }

        if (scopeKind == ExportScopeKinds.Form)
        {
            if (formDefinitionId is not { } form || form == Guid.Empty || recordIds is { Count: > 0 })
            {
                throw new BusinessException("INVALID_REQUEST", 422, "a Form scope names form_definition_id and no form_record_ids") { Reason = ErrorReason.Of("FORM_SCOPE_INVALID") };
            }
        }
        else if (scopeKind == ExportScopeKinds.RecordList)
        {
            if (formDefinitionId is not null || recordIds is not { Count: >= 1 and <= 500 } || recordIds.Distinct().Count() != recordIds.Count || recordIds.Contains(Guid.Empty))
            {
                throw new BusinessException("INVALID_REQUEST", 422, "a RecordList scope names 1..500 distinct form_record_ids and no form_definition_id") { Reason = ErrorReason.Of("RECORD_LIST_SCOPE_INVALID").Number("maxRecords", 500) };
            }
        }
        else
        {
            throw new BusinessException("INVALID_REQUEST", 422, "scope_kind must be Form or RecordList") { Reason = ErrorReason.Of("SCOPE_KIND_INVALID") };
        }

        if (selected is { } fields && (fields.Count is 0 or > 250 || fields.Distinct().Count() != fields.Count || fields.Contains(Guid.Empty)))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "selected_field_definition_ids, when given, are 1..250 distinct ids (null means all readable fields)") { Reason = ErrorReason.Of("SELECTED_FIELDS_INVALID").Number("maxFields", 250) };
        }

        if (string.IsNullOrWhiteSpace(zone) || zone.Length > 64)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "presentation_iana_time_zone_id is required") { Reason = ErrorReason.Of("TIME_ZONE_REQUIRED") };
        }

        _ = ArtifactFormat.ExportJson.Zone(zone);
        return new ExportScope(intent, format, scopeKind!, formDefinitionId, scopeKind == ExportScopeKinds.RecordList ? recordIds!.ToList() : null, documents, related,
            selected?.Order().ToList(), zone);
    }

    /// <summary>
    /// Phase C17 (OD-AI-15): a governance intent needs its data-governance grant (403 <c>DATA_GOVERNANCE_GRANT_REQUIRED</c> without one,
    /// the Authority's answer), is a JsonArchive with documents and related records, has no field selection, and is scoped to the
    /// organization or one form. History is a MigrationPackage option.
    /// </summary>
    private static ExportScope Governance(string intent, string? format, string? scopeKind, Guid? formDefinitionId, IReadOnlyList<Guid>? recordIds, bool documents, bool related, IReadOnlyList<Guid>? selected,
        string? zone, Guid? grantId, bool history)
    {
        if (grantId is not { } grant || grant == Guid.Empty)
        {
            throw new BusinessException(AuthorityExportErrorCodes.DataGovernanceGrantRequired, 403, "this export needs an approved data-governance grant");
        }

        if (format != ExportFormats.JsonArchive || !documents || !related)
        {
            throw new BusinessException(AuthorityExportErrorCodes.FormatNotAvailable, 422, "a governance export is a JsonArchive with documents and related records");
        }

        if (selected is not null || recordIds is { Count: > 0 } || (history && intent != ExportIntents.MigrationPackage))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a governance export has no field selection or record list; record history is a MigrationPackage option") { Reason = ErrorReason.Of("EXPORT_INTENT_INVALID") };
        }

        if (scopeKind == ExportScopeKinds.Organization ? formDefinitionId is not null : scopeKind != ExportScopeKinds.Form || formDefinitionId is not { } form || form == Guid.Empty)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a governance export has scope_kind Organization, or Form with form_definition_id") { Reason = ErrorReason.Of("SCOPE_KIND_INVALID") };
        }

        if (string.IsNullOrWhiteSpace(zone) || zone.Length > 64)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "presentation_iana_time_zone_id is required") { Reason = ErrorReason.Of("TIME_ZONE_REQUIRED") };
        }

        _ = ArtifactFormat.ExportJson.Zone(zone);
        return new ExportScope(intent, format, scopeKind!, formDefinitionId, null, true, true, null, zone, grant, history);
    }

    public AuthorityExportScopeRequest ToAuthority(Guid organizationId, string sessionDigestBase64, string mode, Guid? exportJobId, string? stepUpEvidence) =>
        new(organizationId, sessionDigestBase64, mode, exportJobId, Intent, Format, ScopeKind, FormDefinitionId, FormRecordIds, RelatedRecordsIncluded, DocumentsIncluded, SelectedFieldDefinitionIds, TimeZone, stepUpEvidence,
            DataGovernanceGrantId, RecordHistoryIncluded);

    /// <summary>SHA-256 (hex) of the canonical request: binds an Idempotency-Key to one body; also the request digest of refusal audits.</summary>
    public string Digest()
    {
        var text = string.Join('\n',
            Intent, Format, ScopeKind, FormDefinitionId?.ToString("D") ?? "-", string.Join(',', (FormRecordIds ?? []).Select(id => id.ToString("D"))),
            DocumentsIncluded ? "1" : "0", RelatedRecordsIncluded ? "1" : "0", SelectedFieldDefinitionIds is null ? "*" : string.Join(',', SelectedFieldDefinitionIds.Select(id => id.ToString("D"))), TimeZone);
        if (DataGovernanceGrantId is { } grant)
        {
            // Phase C17: governance requests bind their grant and history option too (AuthorizedProjection digests are unchanged).
            text += "\n" + grant.ToString("D") + "\n" + (RecordHistoryIncluded ? "1" : "0");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

/// <summary>Job state changes and the wire projection.</summary>
public static class ExportJobLifecycle
{
    public const string StepUpMarker = "synthetic-development-step-up";

    public static string? StepUp(bool useDevelopmentStepUp) => useDevelopmentStepUp ? StepUpMarker : null;

    public static void Move(ExportJob job, string to, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!ExportJobStates.CanTransition(job.ExportJobState, to))
        {
            throw new InvalidOperationException($"export job state {job.ExportJobState} cannot become {to}");
        }

        job.ExportJobState = to;
        if (ExportJobStates.IsTerminal(to))
        {
            job.TerminalOn = now;
        }
        else
        {
            job.TerminalOn = null;
        }

        Touch(job, now);
    }

    public static void Touch(ExportJob job, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        job.JobRevisionNumber++;
        job.JobModifiedOn = now;
    }

    public static string ETag(ExportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return "\"" + job.ExportJobId.ToString("D") + ":" + job.JobRevisionNumber.ToString(CultureInfo.InvariantCulture) + "\"";
    }

    /// <summary>Parses <c>If-Match: "{id}:{revision}"</c> (or a bare revision); 428 when missing, 412 when it does not name this job's revision.</summary>
    public static void RequireIfMatch(ExportJob job, string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(job);
        var value = (ifMatch ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            throw new BusinessException("PRECONDITION_REQUIRED", 428, "If-Match with the export job ETag is required");
        }

        if (value != ETag(job) && value.Trim('"') != job.JobRevisionNumber.ToString(CultureInfo.InvariantCulture))
        {
            throw new BusinessException("PRECONDITION_FAILED", 412, "the export job changed; reload it and try again");
        }
    }

    /// <param name="includeWithheldDocuments">
    /// BL-DOCSEC-01 DS-2a review m7: only the single-export read lists the withheld document versions (capped, with a truncation flag); every
    /// other response carries the count only.
    /// </param>
    public static ExportJobResponse ToResponse(ExportJob job) => ToResponse(job, includeWithheldDocuments: false);

    public static ExportJobResponse ToResponse(ExportJob job, bool includeWithheldDocuments)
    {
        ArgumentNullException.ThrowIfNull(job);
        var withheld = includeWithheldDocuments ? Withheld(job.WithheldDocumentsJson) : null;
        return new ExportJobResponse(job.ExportJobId, job.TenantId, job.ExportIntentName, job.ExportFormatName, job.ExportScopeKindName, job.ScopeFormDefinitionId, job.DocumentsIncluded,
            job.RelatedRecordsIncluded, job.PresentationIanaTimeZoneId, job.ExportJobState, job.JobRevisionNumber, job.TotalRecordCount, job.ProcessedRecordCount, job.PublicationCursorNumber,
            job.CommittedPartCount, job.ExportedDocumentCount, job.ArtifactPlaintextBytes, job.ManifestSha256Hex, job.LastErrorCode,
            job.ExportJobState == ExportJobStates.Failed ? ExportErrorCodes.IsRetryable(job.LastErrorCode) && job.AuthorityExportAuthorizationId is not null : ExportErrorCodes.IsRetryable(job.LastErrorCode),
            job.InvalidationReasonCode, job.CreatedOn, job.GenerationDeadlineOn, job.ScopeExpiresOn, job.ReadyOn, job.ExpiresOn, job.TerminalOn, job.ExportFormatName == ExportFormats.Csv,
            job.DataGovernanceGrantId, job.RecordHistoryIncluded, job.ExcludedChallengedRecordCount, job.WithheldDocumentCount,
            withheld?.Take(ExportJobResponse.MaximumWithheldDocumentsInResponse).ToList(), IsFullFidelity(job),
            withheld is { Count: > ExportJobResponse.MaximumWithheldDocumentsInResponse });
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a: a ready, lossless export with no withheld document and no excluded challenged record. A partial export is never
    /// labelled full fidelity; anything not yet ready is not labelled full fidelity either. A display hint from the job row (review m1): the
    /// Authority checked its published withheld count against this job at publication, and a download refuses a job whose withheld hint
    /// differs from the signed manifest (<see cref="WithheldHintMatches"/>); the signed manifest is authoritative.
    /// </summary>
    public static bool IsFullFidelity(ExportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.ExportJobState == ExportJobStates.Ready && job.ExportFormatName != ExportFormats.Csv && job.WithheldDocumentCount == 0 && job.ExcludedChallengedRecordCount == 0;
    }

    /// <summary>BL-DOCSEC-01 DS-2a: appends one step's withheld document versions to the job's hint list (identifiers and reason only).</summary>
    public static string AppendWithheld(string? existingJson, IReadOnlyList<ExportManifestWithheldDocumentV1> withheld)
    {
        ArgumentNullException.ThrowIfNull(withheld);
        var list = existingJson is null ? [] : JsonSerializer.Deserialize<List<ExportWithheldDocumentResponse>>(existingJson, WithheldJsonOptions) ?? [];
        list.AddRange(withheld.Select(w => new ExportWithheldDocumentResponse(w.FormRecordId, w.FileAttachmentId, w.VersionNumber, w.WithheldReasonCode)));
        return JsonSerializer.Serialize(list, WithheldJsonOptions);
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review m1: whether the job's withheld hint (count and list) is exactly the signed manifest's withheld list. A
    /// hostile business database that edits the hint cannot make a partial export look complete or change what it lists: the download
    /// refuses the mismatch.
    /// </summary>
    public static bool WithheldHintMatches(ExportJob job, IReadOnlyList<ExportManifestWithheldDocumentV1>? signedWithheld)
    {
        ArgumentNullException.ThrowIfNull(job);
        var listed = signedWithheld ?? [];
        var hinted = Withheld(job.WithheldDocumentsJson) ?? [];
        return job.WithheldDocumentCount == listed.Count && hinted.Count == listed.Count
            && hinted.Select(h => (h.FormRecordId, h.FileAttachmentId, h.VersionNumber, h.WithheldReasonCode)).ToHashSet()
                .SetEquals(listed.Select(w => (w.FormRecordId, w.FileAttachmentId, w.VersionNumber, w.WithheldReasonCode)));
    }

    private static List<ExportWithheldDocumentResponse>? Withheld(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<List<ExportWithheldDocumentResponse>>(json, WithheldJsonOptions);

    private static readonly JsonSerializerOptions WithheldJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The record-set digest (§3.8.1) recomputed from the job's record rows (hints): a remapped, added or deleted row changes it.</summary>
    public static string RecordSetDigest(IEnumerable<ExportJobRecord> records) =>
        ExportManifestSealV1.RecordSetDigest(records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.ExportedCommittedOperationId)));

    public static IReadOnlySet<Guid>? Selection(ExportJob job) =>
        job.SelectedFieldDefinitionIds is null ? null : JsonSerializer.Deserialize<List<Guid>>(job.SelectedFieldDefinitionIds)!.ToHashSet();

    public static string RequireSession(RequestContext context) =>
        context.SessionDigestBase64 is { Length: > 0 } digest ? digest : throw new BusinessException(ExportErrorCodes.SessionRequired, 401, "exports need a browser session (bearer callers cannot export)");
}
