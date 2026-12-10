using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.SecurityOperations;

namespace EnterpriseForms.Application.Features.Exports.Generation;

/// <summary>What one record read for export requires (the Authority-resolved committed operation).</summary>
/// <param name="RequiredRetainedVersions">
/// BL-DOCSEC-01 DS-2a WP-D (C-255), governance exports: the retained document versions the Authority's inventory requires (each with the
/// accepted commit that last carried it). When set, retained versions are exactly these (never enumerated from BusinessDb staged rows), and
/// a version whose staged row is missing or unverifiable is an integrity failure, never skipped. Null: an ordinary export's optional
/// retained versions from the Authority's content history.
/// </param>
public sealed record ExportRecordRequest(Guid FormRecordId, Guid ExpectedCommittedOperationId, bool DocumentsIncluded, IReadOnlySet<Guid>? SelectedFieldDefinitionIds,
    IReadOnlyList<ExportRequiredRetainedVersion>? RequiredRetainedVersions = null);

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D: one retained document version an export must carry, and the accepted operation that last carried it.
/// <paramref name="RemovedFromHead"/> (review M1): the attachment is no longer on the exported head (soft-deleted or unlinked).
/// </summary>
public sealed record ExportRequiredRetainedVersion(Guid FileAttachmentId, int VersionNumber, Guid SourceCommittedOperationId, bool RemovedFromHead = false);

/// <summary>One released value (invariant wire text; option id and the label published with the record's layout version).</summary>
public sealed record ExportValue(string ItemKind, Guid ItemId, Guid FieldDefinitionId, Guid? FormRecordGroupId, string FieldDataType, string InvariantText, Guid? FieldOptionId, string? OptionLabel);

/// <summary>How to stream one admitted document version (used within the same step only; never persisted).</summary>
/// <param name="RetainedVersion">True for a retained earlier version (its release decision names its version number).</param>
/// <remarks>
/// BL-DOCSEC-01 DS-2a WP-D review M2: <paramref name="CiphertextSizeBytes"/> and <paramref name="CiphertextSha256"/> are the stored
/// ciphertext's size and SHA-256 from the Authority-verified attachment-version row (signed, in the accepted manifest); a withheld version's
/// stored object is checked against them without decryption.
/// </remarks>
public sealed record ExportDocumentHandle(Guid FormRecordId, Guid FileAttachmentId, int VersionNumber, string StorageObjectKey, VerifiedDocumentEnvelope Envelope, bool RetainedVersion = false,
    long CiphertextSizeBytes = 0, byte[]? CiphertextSha256 = null);

/// <summary>BL-DOCSEC-01 DS-1: what one export content-release decision names (recorded values only for <c>ExportDownload</c>).</summary>
public sealed record ExportDocumentReleaseRequest(Guid FormRecordId, Guid FileAttachmentId, int VersionNumber, bool RetainedVersion, string ReleasePurpose, Guid ExportAuthorizationId,
    string? RecordedDocumentSecurityLevel = null, long? RecordedRegistrationRevision = null);

/// <summary>
/// One exported document version: the current released version, or (full readers) a retained version verified from the Authority's history.
/// <paramref name="RemovedFromHead"/> (WP-D review M1, governance only): a version of an attachment no longer on the exported head (also
/// <paramref name="RetainedVersion"/>: its release decision names its version number).
/// </summary>
public sealed record ExportDocumentVersion(Guid FileAttachmentId, int VersionNumber, Guid FieldDefinitionId, string OriginalFileName, string ContentType, long ByteLength, string Sha256Hex, bool RetainedVersion, ExportDocumentHandle Handle,
    bool RemovedFromHead = false);

/// <summary>A verified record as the export includes it: exactly its verified readable items, plus its downloadable documents when requested (DR-12).</summary>
public sealed record ExportRecordContent(
    Guid FormRecordId,
    Guid FormDefinitionId,
    Guid FormVersionId,
    long ContentRevision,
    Guid CommittedOperationId,
    bool CompleteProjection,
    string? MerkleRootHex,
    long? LeafCount,
    string? RecordStatus,
    DateTimeOffset? SubmittedOn,
    IReadOnlyList<ExportValue> Values,
    IReadOnlyList<ExportDocumentVersion> Documents,
    IReadOnlyDictionary<Guid, string> FieldLabels)
{
    /// <summary>Phase C17: the signed header's creator (complete projections only; a claim in a migration package, never a grant).</summary>
    public Guid? CreatedByUserId { get; init; }

    /// <summary>Phase C17: the signed header's parent link, relationship definition and list order (complete projections only).</summary>
    public Guid? ParentFormRecordId { get; init; }

    public Guid? FormRelationshipDefinitionId { get; init; }

    public long? RelationshipSortOrder { get; init; }
}

/// <summary>Phase C17: one earlier accepted revision of a record, verified through the Authority's historic path (MigrationPackage history).</summary>
public sealed record ExportHistoricRevision(
    long ContentRevision,
    Guid CommittedOperationId,
    DateTimeOffset AcceptedOn,
    string ActorKind,
    Guid? ActorUserId,
    Guid FormVersionId,
    string? RecordStatus,
    DateTimeOffset? SubmittedOn,
    IReadOnlyList<ExportValue> Values,
    IReadOnlyList<(Guid FileAttachmentId, int VersionNumber, Guid FieldDefinitionId)> Documents,
    long LeafCount = 0);

/// <summary>What publication and download re-verify per record: the exported operation, projection kind, item identities and document versions.</summary>
public sealed record ExportRecordExpectation(Guid FormRecordId, Guid CommittedOperationId, bool CompleteProjection, IReadOnlyList<(string ItemKind, Guid ItemId)> Items, IReadOnlyList<(Guid FileAttachmentId, int VersionNumber, bool Retained)> Documents);

/// <summary>
/// C12 review finding 2: the one derivation of re-verification expectations, used by publication (from the step index) and by download
/// (from the authenticated manifest). A document version below the highest exported version of the same attachment is a retained version
/// (full readers only; the current version is always exported with it), so it is re-admitted as a historic version, never compared with
/// the current one.
/// </summary>
public static class ExportRecordExpectations
{
    public static ExportRecordExpectation For(Guid formRecordId, Guid committedOperationId, bool completeProjection, IReadOnlyList<(string ItemKind, Guid ItemId)> items,
        IEnumerable<(Guid FileAttachmentId, int VersionNumber)> documents)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(documents);
        var listed = documents.ToList();
        var current = listed.GroupBy(d => d.FileAttachmentId).ToDictionary(g => g.Key, g => g.Max(d => d.VersionNumber));
        return new ExportRecordExpectation(formRecordId, committedOperationId, completeProjection, items,
            listed.Select(d => (d.FileAttachmentId, d.VersionNumber, d.VersionNumber < current[d.FileAttachmentId])).ToList());
    }
}

/// <summary>Preview facts: per field the number of records where it is readable, and the downloadable current documents (count and bytes).</summary>
public sealed record ExportPreviewFacts(IReadOnlyDictionary<Guid, int> ReadableFieldRecordCounts, int DocumentCount, long DocumentBytes);

public static class ExportRecordFailures
{
    public const string Integrity = "INTEGRITY_VERIFICATION_FAILED";
    public const string ContentChanged = Domain.Features.Exports.ExportInvalidationReasons.ContentChanged;
    public const string AuthorizationChanged = Domain.Features.Exports.ExportInvalidationReasons.AuthorizationChanged;
    public const string Transient = "AUTHORITY_UNAVAILABLE";
}

/// <summary>A record could not be exported as resolved: integrity (job Failed), content or access change (job Invalidated), or a transient outage (retry).</summary>
public sealed class ExportRecordException(string failure, string detailCode, Guid? formRecordId = null, Exception? inner = null) : Exception("export record refused: " + failure + " " + detailCode, inner)
{
    public string Failure { get; } = failure;

    public string DetailCode { get; } = detailCode;

    public Guid? FormRecordId { get; } = formRecordId;
}

/// <summary>
/// Phase C12 WP2: the seam between export generation and the verified record and document paths. The product implementation is
/// <see cref="VerifiedExportRecordSource"/>; contract tests substitute it to exercise job, publication and download logic.
/// </summary>
public interface IExportRecordSource
{
    Task<ExportRecordContent> ReadAsync(RequestContext context, ExportRecordRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// BL-DOCSEC-01 DS-1 (§5.5): the Authority's content-release decision for one exported document version, with an export purpose
    /// (<c>ExportGeneration</c>, <c>GovernancePackage</c> or <c>ExportDownload</c>, the last naming the level and registration revision
    /// recorded in the manifest). A refusal is returned; a failure to decide throws (fail closed).
    /// </summary>
    Task<DocumentContentReleaseDecision> AuthorizeDocumentReleaseAsync(RequestContext context, ExportDocumentReleaseRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Streams one admitted version's plaintext (Authority-verified envelope, verified decryption) into <paramref name="sink"/>, only under
    /// a released decision of the Authority for exactly that document (<paramref name="release"/>); anything else is refused before any byte.
    /// </summary>
    Task OpenDocumentAsync(RequestContext context, ExportDocumentHandle document, DocumentContentReleaseDecision release, Stream sink, CancellationToken cancellationToken);

    /// <summary>
    /// BL-DOCSEC-01 DS-2a WP-D review M2: before a version is listed as withheld, its stored ciphertext object must exist and match the
    /// size and SHA-256 of its Authority-verified row (read and hashed, never decrypted). A missing object or a mismatch is an integrity
    /// failure with a security incident (<see cref="ExportRecordException"/>, <see cref="ExportRecordFailures.Integrity"/>), never a withholding.
    /// </summary>
    Task VerifyWithheldContentAsync(RequestContext context, ExportDocumentHandle document, CancellationToken cancellationToken);

    /// <summary>Re-verifies records at their exported operations; returns one failure code per record that no longer holds (empty when all hold).</summary>
    Task<IReadOnlyDictionary<Guid, string>> VerifyAsync(RequestContext context, IReadOnlyList<ExportRecordExpectation> records, CancellationToken cancellationToken);

    Task<ExportPreviewFacts> PreviewAsync(RequestContext context, IReadOnlyList<(Guid FormRecordId, Guid CommittedOperationId)> records, bool documentsIncluded, IReadOnlySet<Guid>? selectedFieldDefinitionIds, CancellationToken cancellationToken);

    /// <summary>
    /// Phase C17 (MigrationPackage): the earlier accepted revisions of a record below <paramref name="exportedRevision"/>, newest
    /// <paramref name="maximum"/> kept, ascending, each verified through the Authority's historic path before its values are used.
    /// </summary>
    Task<IReadOnlyList<ExportHistoricRevision>> ReadHistoryAsync(RequestContext context, Guid formRecordId, long exportedRevision, int maximum, CancellationToken cancellationToken) =>
        throw new NotSupportedException("record history is not available from this source");
}

/// <summary>
/// The verified record source (WP-0 §3.3): every record through <see cref="VerifiedRecordReader"/> under the caller's own context; a
/// partial projection releases exactly its readable items (no repeating-section values) and only downloadable current documents; a full
/// reader's retained document versions are enumerated from the Authority's content history (never BusinessDb version lists) and each
/// earlier operation's manifest is verified by the Authority before a version is used. Batch verification (records without documents) and
/// per-record verification (records with documents) back publication and download re-verification.
/// </summary>
public sealed class VerifiedExportRecordSource(VerifiedRecordReader reader, RecordCandidateStager stager, IAuthorizationAuthorityClient authority, IFileStorageProvider storage, IFileEncryptionService encryption, ISecurityIncidentRecorder incidents, IDocumentSecurityAuthority documentSecurity) : IExportRecordSource
{
    private const int BatchSize = 50;
    private const int MaximumHistoryEntries = 1000;

    /// <summary>The batch verification's code for a record whose content checkpoint awaits its archive receipt (transient).</summary>
    private const string BatchAwaitingArchive = "AWAITING_ARCHIVE";

    /// <summary>
    /// C12 focused Stage B (C-211): batch verification failures that are a race or an access change, never integrity evidence. The batch
    /// answers <c>RECORD_UNAVAILABLE</c> when the caller can no longer discover or read the record (a revoked or expired share, a removed
    /// team member, a deleted record), exactly where per-record verification answers 403/404; that is an authorization change, not an incident.
    /// Phase C15: <c>RECORD_CHALLENGE_REQUIRED</c> (the record is protected by an access challenge the caller has not unlocked in this
    /// session; a worker never has one) is an access refusal too: the record fails closed as an authorization change, never an incident.
    /// </summary>
    internal static string? BatchNonIntegrityFailure(string? failureReasonCode) => failureReasonCode switch
    {
        "HEAD_CHANGED" => ExportRecordFailures.ContentChanged,
        "RECORD_UNAVAILABLE" => ExportRecordFailures.AuthorizationChanged,
        RecordChallengeErrorCodes.Required => ExportRecordFailures.AuthorizationChanged,
        RecordChallengeErrorCodes.SetupRequired => ExportRecordFailures.AuthorizationChanged, // Phase C15 outstanding (OD-AI-2)
        _ => null,
    };

    public async Task<ExportRecordContent> ReadAsync(RequestContext context, ExportRecordRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var verified = await ReadVerifiedAsync(context, request.FormRecordId, cancellationToken).ConfigureAwait(false);
        if (verified.Verification.CommittedOperationId != request.ExpectedCommittedOperationId)
        {
            throw new ExportRecordException(ExportRecordFailures.ContentChanged, "HEAD_CHANGED", request.FormRecordId);
        }

        // C12 review finding 3: a verified, released value (or document) whose field definition row is missing is never skipped silently
        // (an export claiming the projection would omit it): integrity failure, security incident.
        var definedFields = verified.Fields.Select(f => f.FieldDefinitionId).ToHashSet();
        if (verified.AuthorizedValues.Any(v => (verified.IsComplete || v.FormRecordGroupId is null) && !definedFields.Contains(v.FieldDefinitionId))
            || (request.DocumentsIncluded && verified.AuthorizedAttachments.Any(a => !definedFields.Contains(a.FieldDefinitionId))))
        {
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, request.FormRecordId, ExportIncidentSources.Generation, "EXPORT_FIELD_DEFINITION_MISSING", verified.Verification.CommittedContentRevision), cancellationToken).ConfigureAwait(false);
            throw new ExportRecordException(ExportRecordFailures.Integrity, "FIELD_DEFINITION_MISSING", request.FormRecordId);
        }

        var values = await ValuesAsync(verified, request.SelectedFieldDefinitionIds, cancellationToken).ConfigureAwait(false);
        var documents = !request.DocumentsIncluded ? []
            : request.RequiredRetainedVersions is { } required ? await RequiredDocumentsAsync(context, verified, request.SelectedFieldDefinitionIds, required, cancellationToken).ConfigureAwait(false)
            : await DocumentsAsync(context, verified, request.SelectedFieldDefinitionIds, cancellationToken).ConfigureAwait(false);
        var labels = new Dictionary<Guid, string>();
        foreach (var field in verified.Fields)
        {
            var element = verified.Layout.Elements.FirstOrDefault(e => e.FieldDefinitionId == field.FieldDefinitionId);
            labels[field.FieldDefinitionId] = !string.IsNullOrWhiteSpace(element?.Label) ? element!.Label : string.IsNullOrWhiteSpace(field.FieldDisplayName) ? field.FieldKey : field.FieldDisplayName;
        }

        var used = values.Select(v => v.FieldDefinitionId).Concat(documents.Select(d => d.FieldDefinitionId)).ToHashSet();
        return new ExportRecordContent(verified.Header.FormRecordId, verified.Header.FormDefinitionId, verified.LayoutVersion.FormVersionId, verified.Verification.CommittedContentRevision,
            verified.Verification.CommittedOperationId!.Value, verified.IsComplete,
            verified.IsComplete ? Convert.ToHexStringLower(Convert.FromBase64String(verified.Head.CommittedManifestRootBase64)) : null,
            verified.IsComplete ? verified.ObservedItems.Count : null,
            verified.IsComplete ? verified.Header.RecordStatus : null,
            verified.IsComplete ? verified.Header.SubmittedOn : null,
            values, documents, labels.Where(l => used.Contains(l.Key)).ToDictionary(l => l.Key, l => l.Value))
        {
            CreatedByUserId = verified.IsComplete ? verified.Header.CreatedByUserId : null,
            ParentFormRecordId = verified.IsComplete ? verified.Header.ParentFormRecordId : null,
            FormRelationshipDefinitionId = verified.IsComplete ? verified.Header.FormRelationshipDefinitionId : null,
            RelationshipSortOrder = verified.IsComplete ? verified.Header.RelationshipSortOrder : null,
        };
    }

    /// <summary>The released values of a verified record (selection applied), with option ids and the labels published with its layout.</summary>
    private static async Task<List<ExportValue>> ValuesAsync(VerifiedRecord verified, IReadOnlySet<Guid>? selection, CancellationToken cancellationToken)
    {
        var responses = await verified.ToValueResponsesAsync(cancellationToken).ConfigureAwait(false);
        var rows = verified.AuthorizedValues.GroupBy(r => r.FieldValueItemId).ToDictionary(g => g.Key, g => g.First());
        var layoutOptions = verified.Layout.Elements.Where(e => e.FieldDefinitionId is not null && e.Options is not null)
            .SelectMany(e => e.Options!.Select(o => (Field: e.FieldDefinitionId!.Value, Option: o))).GroupBy(x => x.Option.FieldOptionId).ToDictionary(g => g.Key, g => g.First().Option.Label);
        var values = new List<ExportValue>();
        foreach (var response in responses)
        {
            if (selection is { } selected && !selected.Contains(response.FieldDefinitionId))
            {
                continue;
            }

            var kind = rows.TryGetValue(response.FieldValueItemId, out var row) && row.ItemKindCode == ContentItemKindCodes.FieldSelection ? nameof(ManifestItemKind.FieldSelection) : nameof(ManifestItemKind.FieldValue);
            Guid? optionId = null;
            string? label = null;
            if (response.FieldDataType == "Option")
            {
                var option = verified.Options.FirstOrDefault(o => o.FieldDefinitionId == response.FieldDefinitionId && o.OptionKey == response.StringValue);
                optionId = option?.FieldOptionId ?? (Guid.TryParse(response.StringValue, out var raw) ? raw : null);
                label = optionId is { } id && layoutOptions.TryGetValue(id, out var published) ? published : option?.OptionDisplayText;
            }

            values.Add(new ExportValue(kind, response.FieldValueItemId, response.FieldDefinitionId, response.FormRecordGroupId, response.FieldDataType, response.StringValue, optionId, label));
        }

        return values;
    }

    public async Task<IReadOnlyList<ExportHistoricRevision>> ReadHistoryAsync(RequestContext context, Guid formRecordId, long exportedRevision, int maximum, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var entries = new List<ContentHistoryEntry>();
        if (maximum <= 0 || exportedRevision <= 1)
        {
            return [];
        }

        // BL-DOCSEC-01 DS-2a WP-D: paging starts just below the newest `maximum` revisions under the exported one (format §4 keeps only
        // those), so a long history never reaches the entry cap; paging stops once the exported revision is reached.
        long? after = exportedRevision - maximum - 1 > 0 ? exportedRevision - maximum - 1 : null;
        while (true)
        {
            ContentHistoryPage page;
            try
            {
                page = await authority.GetContentHistoryAsync(context.ToDelegatedUser(), context.OrganizationId, formRecordId, after, 100, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw Classify(ex, formRecordId);
            }

            entries.AddRange(page.Entries.Where(e => e.ContentRevision < exportedRevision && !e.IsCurrent));
            if (entries.Count > MaximumHistoryEntries)
            {
                throw new ExportRecordException(ExportRecordFailures.Integrity, "HISTORY_TOO_LONG", formRecordId);
            }

            if (page.NextAfterRevision is not { } next || next >= exportedRevision - 1)
            {
                break;
            }

            after = next;
        }

        var result = new List<ExportHistoricRevision>();
        foreach (var entry in entries.OrderBy(e => e.ContentRevision).TakeLast(maximum))
        {
            if (!entry.VerifiableNow)
            {
                // A revision the Authority can no longer verify is never exported as history (fail closed, never unverified).
                throw new ExportRecordException(ExportRecordFailures.Integrity, "HISTORY_REVISION_UNVERIFIABLE", formRecordId);
            }

            VerifiedRecord historic;
            try
            {
                historic = await reader.ReadHistoricAsync(context, formRecordId, entry.CommittedOperationId, cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessException ex) when (ex.ErrorCode == "INTEGRITY_VERIFICATION_FAILED")
            {
                throw new ExportRecordException(ExportRecordFailures.Integrity, ex.ErrorCode, formRecordId, ex);
            }
            catch (BusinessException ex) when (ex.HttpStatusCode is 403 or 404)
            {
                throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, ex.ErrorCode, formRecordId, ex);
            }
            catch (AuthorityClientException ex)
            {
                throw Classify(ex, formRecordId);
            }

            if (!historic.IsComplete || historic.Verification.CommittedOperationId != entry.CommittedOperationId)
            {
                throw new ExportRecordException(ExportRecordFailures.Integrity, "HISTORIC_VERIFICATION_FAILED", formRecordId);
            }

            var values = await ValuesAsync(historic, null, cancellationToken).ConfigureAwait(false);
            result.Add(new ExportHistoricRevision(entry.ContentRevision, entry.CommittedOperationId, entry.AcceptedOn, entry.ActorKind, entry.ActorAuthorityUserId,
                historic.LayoutVersion.FormVersionId, historic.Header.RecordStatus, historic.Header.SubmittedOn, values,
                historic.AuthorizedAttachments.Select(a => (a.FileAttachmentId, a.VersionNumber, a.FieldDefinitionId)).OrderBy(a => a.FileAttachmentId).ThenBy(a => a.VersionNumber).ToList(),
                entry.ManifestLeafCount));
        }

        return result;
    }

    public async Task<DocumentContentReleaseDecision> AuthorizeDocumentReleaseAsync(RequestContext context, ExportDocumentReleaseRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            // The current version is named without a number (the Authority's current accepted version); a retained version by its number.
            return await documentSecurity.DecideAsync(context, request.FormRecordId, request.FileAttachmentId, request.ReleasePurpose, cancellationToken,
                attachmentVersionNumber: request.RetainedVersion ? request.VersionNumber : null, exportAuthorizationId: request.ExportAuthorizationId,
                recordedDocumentSecurityLevel: request.RecordedDocumentSecurityLevel, recordedRegistrationRevision: request.RecordedRegistrationRevision).ConfigureAwait(false);
        }
        catch (BusinessException ex) when (ex.HttpStatusCode >= 500)
        {
            throw new ExportRecordException(ExportRecordFailures.Transient, ex.ErrorCode, request.FormRecordId, ex);
        }
        catch (BusinessException ex)
        {
            // A permission or challenge refusal of the decision itself (concealment-safe 404, challenge required): an access change.
            throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, ex.ErrorCode, request.FormRecordId, ex);
        }
    }

    public async Task OpenDocumentAsync(RequestContext context, ExportDocumentHandle document, DocumentContentReleaseDecision release, Stream sink, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(release);
        if (!release.Released)
        {
            // BL-DOCSEC-01 DS-1 (§5.5): nothing is decrypted without a released decision of the Authority.
            throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, release.RefusalReasonCode ?? DocumentSecurityErrorCodes.DecisionUnavailable, document.FormRecordId);
        }

        if (!release.Covers(document.FormRecordId, document.FileAttachmentId, document.VersionNumber, document.RetainedVersion))
        {
            // Defence in depth (C-253 review 2, B-m4): a released decision about another record, attachment or version opens nothing.
            throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, DocumentSecurityErrorCodes.DecisionUnavailable, document.FormRecordId);
        }

        Stream opened;
        try
        {
            opened = await storage.OpenReadAsync(StorageArea.Documents, document.StorageObjectKey, cancellationToken).ConfigureAwait(false);
        }
        catch (StoredObjectMissingException ex)
        {
            // DOC-MO1 (G14): an exported document version's accepted ciphertext is gone: an integrity failure (job Failed, incident), never
            // the transient storage pause an IOException produces.
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, document.FormRecordId, ExportIncidentSources.Generation, "EXPORT_DOCUMENT_CONTENT_MISSING"), CancellationToken.None).ConfigureAwait(false);
            throw new ExportRecordException(ExportRecordFailures.Integrity, "DOCUMENT_CONTENT_MISSING", document.FormRecordId, ex);
        }

        await using var ciphertext = opened;
        try
        {
            await encryption.DecryptVerifiedAsync(ciphertext, sink, document.Envelope, new FileEncryptionContext(context.OrganizationId, document.FormRecordId, document.FileAttachmentId, document.VersionNumber), cancellationToken).ConfigureAwait(false);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            // C12 review finding 13: stored document ciphertext that does not authenticate (or an envelope refused before any key use) is
            // tampering, never a 500: the job fails as an integrity failure and a security incident is recorded.
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, document.FormRecordId, ExportIncidentSources.Generation, "EXPORT_DOCUMENT_DECRYPTION_FAILED"), CancellationToken.None).ConfigureAwait(false);
            throw new ExportRecordException(ExportRecordFailures.Integrity, "DOCUMENT_DECRYPTION_FAILED", document.FormRecordId, ex);
        }
    }

    public async Task VerifyWithheldContentAsync(RequestContext context, ExportDocumentHandle document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(document);
        if (document.CiphertextSha256 is not { Length: 32 } expectedDigest || document.CiphertextSizeBytes <= 0)
        {
            // The verified row carries no usable ciphertext evidence: the withheld version cannot be shown intact.
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, document.FormRecordId, ExportIncidentSources.Generation, "EXPORT_WITHHELD_DOCUMENT_EVIDENCE_MISSING"), CancellationToken.None).ConfigureAwait(false);
            throw new ExportRecordException(ExportRecordFailures.Integrity, "WITHHELD_DOCUMENT_EVIDENCE_MISSING", document.FormRecordId);
        }

        Stream opened;
        try
        {
            opened = await storage.OpenReadAsync(StorageArea.Documents, document.StorageObjectKey, cancellationToken).ConfigureAwait(false);
        }
        catch (StoredObjectMissingException ex)
        {
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, document.FormRecordId, ExportIncidentSources.Generation, "EXPORT_WITHHELD_DOCUMENT_CONTENT_MISSING"), CancellationToken.None).ConfigureAwait(false);
            throw new ExportRecordException(ExportRecordFailures.Integrity, "WITHHELD_DOCUMENT_CONTENT_MISSING", document.FormRecordId, ex);
        }

        // Hashed in bounded chunks; reading stops as soon as the object is longer than the accepted size. Nothing is decrypted and no
        // key is used. A transient storage failure (IOException) propagates as for every other document read.
        bool intact;
        await using (var ciphertext = opened)
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await ciphertext.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > document.CiphertextSizeBytes)
                {
                    break;
                }

                hash.AppendData(buffer, 0, read);
            }

            intact = total == document.CiphertextSizeBytes && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), expectedDigest);
        }

        if (!intact)
        {
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, document.FormRecordId, ExportIncidentSources.Generation, "EXPORT_WITHHELD_DOCUMENT_CONTENT_MISMATCH"), CancellationToken.None).ConfigureAwait(false);
            throw new ExportRecordException(ExportRecordFailures.Integrity, "WITHHELD_DOCUMENT_CONTENT_MISMATCH", document.FormRecordId);
        }
    }

    public async Task<IReadOnlyDictionary<Guid, string>> VerifyAsync(RequestContext context, IReadOnlyList<ExportRecordExpectation> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(records);
        var failures = new Dictionary<Guid, string>();
        foreach (var batch in records.Where(r => r.Documents.Count == 0).Chunk(BatchSize))
        {
            var items = new List<BatchVerificationItem>();
            foreach (var record in batch)
            {
                var staged = await ReadStagedAsync(context, record.FormRecordId, record.CommittedOperationId, ExportIncidentSources.Publication, cancellationToken).ConfigureAwait(false);
                items.Add(new BatchVerificationItem(record.FormRecordId, record.CommittedOperationId, staged.Items));
            }

            VerifyRecordProjectionsResponse response;
            try
            {
                response = await authority.VerifyRecordProjectionsAsync(context.ToDelegatedUser(), new VerifyRecordProjectionsRequest(context.OrganizationId, items), cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw Classify(ex, null);
            }

            foreach (var record in batch)
            {
                var result = response.Results.FirstOrDefault(r => r.FormRecordId == record.FormRecordId);
                if (result is null || !result.Verified)
                {
                    if (result?.FailureReasonCode == BatchAwaitingArchive)
                    {
                        // The record's latest content checkpoint awaits its archive receipt: transient, the step is retried (no incident).
                        throw new ExportRecordException(ExportRecordFailures.Transient, "AUTHORITY_NOT_READY", record.FormRecordId);
                    }

                    if (BatchNonIntegrityFailure(result?.FailureReasonCode) is { } changed)
                    {
                        failures[record.FormRecordId] = changed;
                        continue;
                    }

                    if (result is not null && SecurityIncidentClassifier.FromVerificationFailure(result.FailureReasonCode) is { } incidentType)
                    {
                        await incidents.RecordAsync(SecurityIncidentObservation.For(context, incidentType, record.FormRecordId, ExportIncidentSources.Publication, result.FailureReasonCode ?? string.Empty, result.CommittedContentRevision), cancellationToken).ConfigureAwait(false);
                    }

                    failures[record.FormRecordId] = result is null ? ExportRecordFailures.AuthorizationChanged : ExportRecordFailures.Integrity;
                    continue;
                }

                if (result.IsCompleteProjection != record.CompleteProjection || result.CommittedOperationId != record.CommittedOperationId)
                {
                    failures[record.FormRecordId] = ExportRecordFailures.AuthorizationChanged;
                    continue;
                }

                if (!record.CompleteProjection && !ItemsHeld(record, result.ReadableItems))
                {
                    failures[record.FormRecordId] = ExportRecordFailures.AuthorizationChanged;
                }
            }
        }

        foreach (var record in records.Where(r => r.Documents.Count > 0))
        {
            VerifiedRecord fresh;
            try
            {
                fresh = await ReadVerifiedAsync(context, record.FormRecordId, cancellationToken).ConfigureAwait(false);
            }
            catch (ExportRecordException ex) when (ex.Failure != ExportRecordFailures.Transient)
            {
                failures[record.FormRecordId] = ex.Failure;
                continue;
            }

            if (fresh.Verification.CommittedOperationId != record.CommittedOperationId)
            {
                failures[record.FormRecordId] = ExportRecordFailures.ContentChanged;
                continue;
            }

            if (fresh.IsComplete != record.CompleteProjection || (!record.CompleteProjection && !ItemsHeld(record, fresh.Verification.ReadableItems ?? fresh.Verification.AuthorizedItems)))
            {
                failures[record.FormRecordId] = ExportRecordFailures.AuthorizationChanged;
                continue;
            }

            foreach (var (attachment, version, retained) in record.Documents)
            {
                var current = fresh.AuthorizedAttachments.FirstOrDefault(a => a.FileAttachmentId == attachment);
                if (current is null)
                {
                    failures[record.FormRecordId] = ExportRecordFailures.AuthorizationChanged;
                    break;
                }

                // CONS-23 admission rule: the exported current version must still be the current version and downloadable; a retained
                // version needs full read (DocumentStreamAdmission semantics, DR-7).
                if (!retained && current.VersionNumber != version)
                {
                    failures[record.FormRecordId] = ExportRecordFailures.ContentChanged;
                    break;
                }

                var admission = new Documents.Documents.DocumentStreamAdmission(attachment, retained ? Guid.Empty : current.FileAttachmentVersionId, retained, fresh.Verification.AuthorizationRevision);
                if (admission.Evaluate(fresh) is { } reason)
                {
                    failures[record.FormRecordId] = reason == "DOCUMENT_VERSION_CHANGED" ? ExportRecordFailures.ContentChanged : ExportRecordFailures.AuthorizationChanged;
                    break;
                }
            }
        }

        return failures;
    }

    public async Task<ExportPreviewFacts> PreviewAsync(RequestContext context, IReadOnlyList<(Guid FormRecordId, Guid CommittedOperationId)> records, bool documentsIncluded, IReadOnlySet<Guid>? selectedFieldDefinitionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(records);
        var counts = new Dictionary<Guid, int>();
        var documentCount = 0;
        long documentBytes = 0;
        foreach (var batch in records.Chunk(BatchSize))
        {
            var snapshots = new Dictionary<Guid, StagedSnapshotView>();
            var items = new List<BatchVerificationItem>();
            foreach (var (id, operation) in batch)
            {
                var staged = await ReadStagedAsync(context, id, operation, ExportIncidentSources.Preview, cancellationToken).ConfigureAwait(false);
                snapshots[id] = new StagedSnapshotView(staged.Rows, staged.Items);
                items.Add(new BatchVerificationItem(id, operation, staged.Items));
            }

            VerifyRecordProjectionsResponse response;
            try
            {
                response = await authority.VerifyRecordProjectionsAsync(context.ToDelegatedUser(), new VerifyRecordProjectionsRequest(context.OrganizationId, items), cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw Classify(ex, null);
            }

            foreach (var result in response.Results)
            {
                if (!result.Verified)
                {
                    if (RecordChallengeErrorCodes.IsLockReason(result.FailureReasonCode))
                    {
                        // Phase C15: a record of the scope is locked by an access challenge; exports never include challenged records
                        // (the Authority refuses their authorization), so the preview refuses with the same code instead of a retry.
                        throw RecordChallengeDenial.Exception();
                    }

                    if (result.FailureReasonCode == BatchAwaitingArchive || BatchNonIntegrityFailure(result.FailureReasonCode) is not null)
                    {
                        throw new BusinessException("AUTHORIZATION_STATE_CHANGED", 503, "a record changed while the export was previewed; try again");
                    }

                    if (SecurityIncidentClassifier.FromVerificationFailure(result.FailureReasonCode) is { } incidentType)
                    {
                        await incidents.RecordAsync(SecurityIncidentObservation.For(context, incidentType, result.FormRecordId, ExportIncidentSources.Preview, result.FailureReasonCode ?? string.Empty, result.CommittedContentRevision), cancellationToken).ConfigureAwait(false);
                    }

                    throw new BusinessException("INTEGRITY_VERIFICATION_FAILED", 423, "a record in the export scope failed integrity verification");
                }

                var rows = snapshots[result.FormRecordId].Rows;
                var readable = result.ReadableItems.Select(i => ((byte)i.ItemKind, i.ItemId)).ToHashSet();
                bool Readable(ISignedContentRow row) => result.IsCompleteProjection || readable.Contains((row.ItemKindCode, row.ItemId));
                foreach (var field in rows.OfType<FieldValueRowBase>().Where(r => Readable(r) && (result.IsCompleteProjection || r.FormRecordGroupId is null)).Select(r => r.FieldDefinitionId).Distinct())
                {
                    counts[field] = counts.GetValueOrDefault(field) + 1;
                }

                if (documentsIncluded)
                {
                    // C12 review finding 13: counts and bytes of the documents that would be exported — downloadable ones only (the batch
                    // result carries no downloadable items, so a partial reader's record is verified individually) of selected file fields.
                    var attachments = rows.OfType<FileAttachmentVersion>().Where(a => selectedFieldDefinitionIds is null || selectedFieldDefinitionIds.Contains(a.FieldDefinitionId)).ToList();
                    if (!result.IsCompleteProjection && attachments.Count > 0)
                    {
                        var downloadable = await DownloadableAsync(context, result.FormRecordId, result.CommittedOperationId, snapshots[result.FormRecordId].Items, cancellationToken).ConfigureAwait(false);
                        attachments = attachments.Where(a => downloadable.Contains(a.FileAttachmentId)).ToList();
                    }

                    foreach (var attachment in attachments)
                    {
                        documentCount++;
                        documentBytes += attachment.PlaintextSizeBytes;
                    }
                }
            }
        }

        return new ExportPreviewFacts(counts, documentCount, documentBytes);
    }

    private sealed record StagedSnapshotView(IReadOnlyList<ISignedContentRow> Rows, IReadOnlyList<StagedContentItem> Items);

    /// <summary>The downloadable attachments of a partial reader's record at the previewed operation (per-record verification).</summary>
    private async Task<HashSet<Guid>> DownloadableAsync(RequestContext context, Guid formRecordId, Guid? committedOperationId, IReadOnlyList<StagedContentItem> items, CancellationToken cancellationToken)
    {
        VerifyRecordProjectionResult verification;
        try
        {
            verification = await authority.VerifyRecordProjectionAsync(context.ToDelegatedUser(), new VerifyRecordProjectionRequest(context.OrganizationId, formRecordId, ProtectedAction.Read, items), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw Classify(ex, formRecordId);
        }

        if (!verification.Verified || verification.CommittedOperationId != committedOperationId)
        {
            throw new BusinessException("AUTHORIZATION_STATE_CHANGED", 503, "a record changed while the export was previewed; try again");
        }

        return (verification.DownloadableItems ?? []).Where(i => i.ItemKind == ManifestItemKind.Attachment).Select(i => i.ItemId).ToHashSet();
    }

    /// <summary>
    /// C12 review finding 13: staged rows that cannot be read or canonically encoded (an unregistered row type or schema version, a
    /// malformed value) are an integrity failure with a security incident, never an unclassified 500.
    /// </summary>
    private async Task<RecordCandidateStager.StagedSnapshot> ReadStagedAsync(RequestContext context, Guid formRecordId, Guid operationId, string source, CancellationToken cancellationToken)
    {
        try
        {
            return await stager.ReadStagedAsync(formRecordId, operationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is EnterpriseForms.Integrity.IntegrityFormatException or ArgumentOutOfRangeException)
        {
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, formRecordId, source, "EXPORT_STAGED_ROWS_UNREADABLE"), CancellationToken.None).ConfigureAwait(false);
            throw new ExportRecordException(ExportRecordFailures.Integrity, "STAGED_ROWS_UNREADABLE", formRecordId, ex);
        }
    }

    private static bool ItemsHeld(ExportRecordExpectation record, IReadOnlyList<VerifiedProjectionItem>? readable)
    {
        var held = (readable ?? []).Select(i => (i.ItemKind.ToString(), i.ItemId)).ToHashSet();
        return record.Items.All(i => held.Contains((i.ItemKind, i.ItemId)));
    }

    private async Task<VerifiedRecord> ReadVerifiedAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadAsync(context, formRecordId, ProtectedAction.Read, cancellationToken).ConfigureAwait(false);
        }
        catch (BusinessException ex) when (ex.ErrorCode == "INTEGRITY_VERIFICATION_FAILED")
        {
            throw new ExportRecordException(ExportRecordFailures.Integrity, ex.ErrorCode, formRecordId, ex);
        }
        catch (BusinessException ex) when (ex.HttpStatusCode is 403 or 404)
        {
            throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, ex.ErrorCode, formRecordId, ex);
        }
        catch (AuthorityClientException ex)
        {
            throw Classify(ex, formRecordId);
        }
        catch (Exception ex) when (ex is EnterpriseForms.Integrity.IntegrityFormatException or ArgumentOutOfRangeException)
        {
            // C12 review finding 13: the verified reader could not read or encode the staged rows.
            await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, formRecordId, ExportIncidentSources.Generation, "EXPORT_STAGED_ROWS_UNREADABLE"), CancellationToken.None).ConfigureAwait(false);
            throw new ExportRecordException(ExportRecordFailures.Integrity, "STAGED_ROWS_UNREADABLE", formRecordId, ex);
        }
    }

    private static ExportRecordException Classify(AuthorityClientException ex, Guid? formRecordId) =>
        ex.ErrorCode == "INTEGRITY_QUARANTINE" || ex.HttpStatusCode == 423 ? new ExportRecordException(ExportRecordFailures.Integrity, ex.ErrorCode, formRecordId, ex)
        : ex.Retryable || ex.HttpStatusCode >= 500 || ex.HttpStatusCode == 409 ? new ExportRecordException(ExportRecordFailures.Transient, ex.ErrorCode, formRecordId, ex)
        : new ExportRecordException(ExportRecordFailures.AuthorizationChanged, ex.ErrorCode, formRecordId, ex);

    /// <summary>
    /// Current released versions (partial readers: downloadable ones only, D-3) and, for full readers, every retained version — of the
    /// selected file fields only (C12 review finding 7: a document is exported when its file field is selected, or for "all readable fields").
    /// </summary>
    private async Task<List<ExportDocumentVersion>> DocumentsAsync(RequestContext context, VerifiedRecord verified, IReadOnlySet<Guid>? selection, CancellationToken cancellationToken)
    {
        var result = new List<ExportDocumentVersion>();
        var current = verified.AuthorizedAttachments
            .Where(a => verified.IsComplete || verified.Verification.DownloadableItems?.Any(i => i.ItemKind == ManifestItemKind.Attachment && i.ItemId == a.FileAttachmentId) == true)
            .Where(a => selection is null || selection.Contains(a.FieldDefinitionId))
            .ToList();
        foreach (var attachment in current)
        {
            result.Add(Version(verified.Header.FormRecordId, attachment, retained: false));
        }

        if (!verified.IsComplete || current.Count == 0)
        {
            return result;
        }

        var currentVersions = current.ToDictionary(a => a.FileAttachmentId, a => a.VersionNumber);
        var collected = result.Select(d => (d.FileAttachmentId, d.VersionNumber)).ToHashSet();
        long? after = null;
        var visited = 0;
        while (true)
        {
            ContentHistoryPage page;
            try
            {
                page = await authority.GetContentHistoryAsync(context.ToDelegatedUser(), context.OrganizationId, verified.Header.FormRecordId, after, 100, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw Classify(ex, verified.Header.FormRecordId);
            }

            foreach (var entry in page.Entries.Where(e => !e.IsCurrent && e.CommittedOperationId != verified.Verification.CommittedOperationId))
            {
                if (++visited > MaximumHistoryEntries)
                {
                    throw new ExportRecordException(ExportRecordFailures.Integrity, "HISTORY_TOO_LONG", verified.Header.FormRecordId);
                }

                var snapshot = await ReadStagedAsync(context, verified.Header.FormRecordId, entry.CommittedOperationId, ExportIncidentSources.Generation, cancellationToken).ConfigureAwait(false);
                var added = snapshot.Rows.OfType<FileAttachmentVersion>()
                    .Where(v => currentVersions.TryGetValue(v.FileAttachmentId, out var latest) && v.VersionNumber < latest && !collected.Contains((v.FileAttachmentId, v.VersionNumber)))
                    .ToList();
                if (added.Count == 0)
                {
                    continue;
                }

                if (!entry.VerifiableNow)
                {
                    throw new ExportRecordException(ExportRecordFailures.Integrity, "RETAINED_VERSION_UNVERIFIABLE", verified.Header.FormRecordId);
                }

                VerifyRecordProjectionResult historic;
                try
                {
                    historic = await authority.VerifyRecordProjectionAsync(context.ToDelegatedUser(), new VerifyRecordProjectionRequest(context.OrganizationId, verified.Header.FormRecordId, ProtectedAction.Read, snapshot.Items, entry.CommittedOperationId), cancellationToken).ConfigureAwait(false);
                }
                catch (AuthorityClientException ex)
                {
                    throw Classify(ex, verified.Header.FormRecordId);
                }

                if (!historic.Verified || !historic.IsCompleteProjection || historic.CommittedOperationId != entry.CommittedOperationId)
                {
                    if (!historic.Verified && SecurityIncidentClassifier.FromVerificationFailure(historic.FailureReasonCode) is { } incidentType)
                    {
                        await incidents.RecordAsync(SecurityIncidentObservation.For(context, incidentType, verified.Header.FormRecordId, SecurityIncidentDetectionSources.DocumentVersionDownload, historic.FailureReasonCode ?? string.Empty, historic.CommittedContentRevision), cancellationToken).ConfigureAwait(false);
                    }

                    throw new ExportRecordException(ExportRecordFailures.Integrity, historic.FailureReasonCode ?? "HISTORIC_VERIFICATION_FAILED", verified.Header.FormRecordId);
                }

                foreach (var version in added.GroupBy(v => (v.FileAttachmentId, v.VersionNumber)).Select(g => g.First()))
                {
                    collected.Add((version.FileAttachmentId, version.VersionNumber));
                    result.Add(Version(verified.Header.FormRecordId, version, retained: true));
                }
            }

            if (page.NextAfterRevision is not { } next)
            {
                break;
            }

            after = next;
        }

        return result.OrderBy(d => d.FileAttachmentId).ThenBy(d => d.VersionNumber).ToList();
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a WP-D (C-255): a governance export's documents. Current versions as for every complete reader; retained versions
    /// exactly as the Authority's inventory requires, including (review M1) every non-disposed version of an attachment no longer on the head
    /// (its field from its verified staged row, which must be a field of the record's form). Each source operation's staged snapshot is read once and verified through the
    /// Authority's historic path (complete, at that operation) before its rows are used; each required version must have exactly one staged
    /// <see cref="FileAttachmentVersion"/> row there. A missing or duplicated row, an attachment the verified projection does not carry or a
    /// version that is not below the current one is an integrity failure with a security incident: never skipped, never withheld.
    /// </summary>
    private async Task<List<ExportDocumentVersion>> RequiredDocumentsAsync(RequestContext context, VerifiedRecord verified, IReadOnlySet<Guid>? selection,
        IReadOnlyList<ExportRequiredRetainedVersion> required, CancellationToken cancellationToken)
    {
        var recordId = verified.Header.FormRecordId;
        if (!verified.IsComplete)
        {
            throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, "GOVERNANCE_PROJECTION_PARTIAL", recordId);
        }

        var attachments = verified.AuthorizedAttachments.GroupBy(a => a.FileAttachmentId).ToDictionary(g => g.Key, g => g.First());
        var result = attachments.Values.Where(a => selection is null || selection.Contains(a.FieldDefinitionId)).Select(a => Version(recordId, a, retained: false)).ToList();
        var wanted = new List<ExportRequiredRetainedVersion>();
        foreach (var version in required)
        {
            // A version of a head attachment is below its current version; a removed-from-head version belongs to an attachment the head
            // no longer carries (review M1).
            var onHead = attachments.TryGetValue(version.FileAttachmentId, out var current);
            if (version.VersionNumber < 1 || onHead == version.RemovedFromHead || (onHead && version.VersionNumber >= current!.VersionNumber)
                || wanted.Any(w => w.FileAttachmentId == version.FileAttachmentId && w.VersionNumber == version.VersionNumber))
            {
                await RetainedIncidentAsync(context, recordId, "EXPORT_RETAINED_VERSION_INVENTORY_INCONSISTENT", cancellationToken).ConfigureAwait(false);
                throw new ExportRecordException(ExportRecordFailures.Integrity, "RETAINED_VERSION_INVENTORY_INCONSISTENT", recordId);
            }

            // A removed-from-head version's field is checked against the selection from its staged row below.
            if (version.RemovedFromHead || selection is null || selection.Contains(current!.FieldDefinitionId))
            {
                wanted.Add(version);
            }
        }

        var definedFields = verified.Fields.Select(f => f.FieldDefinitionId).ToHashSet();

        foreach (var group in wanted.GroupBy(w => w.SourceCommittedOperationId))
        {
            if (group.Key == verified.Verification.CommittedOperationId)
            {
                // A retained version is below the current one, so the head's operation never carries it.
                await RetainedIncidentAsync(context, recordId, "EXPORT_RETAINED_VERSION_INVENTORY_INCONSISTENT", cancellationToken).ConfigureAwait(false);
                throw new ExportRecordException(ExportRecordFailures.Integrity, "RETAINED_VERSION_INVENTORY_INCONSISTENT", recordId);
            }

            var snapshot = await ReadStagedAsync(context, recordId, group.Key, ExportIncidentSources.Generation, cancellationToken).ConfigureAwait(false);
            VerifyRecordProjectionResult historic;
            try
            {
                historic = await authority.VerifyRecordProjectionAsync(context.ToDelegatedUser(), new VerifyRecordProjectionRequest(context.OrganizationId, recordId, ProtectedAction.Read, snapshot.Items, group.Key), cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw Classify(ex, recordId);
            }

            if (!historic.Verified || !historic.IsCompleteProjection || historic.CommittedOperationId != group.Key)
            {
                if (!historic.Verified && SecurityIncidentClassifier.FromVerificationFailure(historic.FailureReasonCode) is { } incidentType)
                {
                    await incidents.RecordAsync(SecurityIncidentObservation.For(context, incidentType, recordId, SecurityIncidentDetectionSources.DocumentVersionDownload, historic.FailureReasonCode ?? string.Empty, historic.CommittedContentRevision), cancellationToken).ConfigureAwait(false);
                }

                throw new ExportRecordException(ExportRecordFailures.Integrity, historic.FailureReasonCode ?? "HISTORIC_VERIFICATION_FAILED", recordId);
            }

            var rows = snapshot.Rows.OfType<FileAttachmentVersion>().ToList();
            foreach (var version in group)
            {
                var matching = rows.Where(r => r.FileAttachmentId == version.FileAttachmentId && r.VersionNumber == version.VersionNumber).ToList();
                if (matching.Count != 1)
                {
                    await RetainedIncidentAsync(context, recordId, "EXPORT_RETAINED_VERSION_STAGED_ROW_MISSING", cancellationToken).ConfigureAwait(false);
                    throw new ExportRecordException(ExportRecordFailures.Integrity, "RETAINED_VERSION_STAGED_ROW_MISSING", recordId);
                }

                if (version.RemovedFromHead)
                {
                    // Review M1: the removed attachment's field (from its verified staged row) is a defined field of the record's form.
                    if (!definedFields.Contains(matching[0].FieldDefinitionId))
                    {
                        await RetainedIncidentAsync(context, recordId, "EXPORT_FIELD_DEFINITION_MISSING", cancellationToken).ConfigureAwait(false);
                        throw new ExportRecordException(ExportRecordFailures.Integrity, "FIELD_DEFINITION_MISSING", recordId);
                    }

                    if (selection is not null && !selection.Contains(matching[0].FieldDefinitionId))
                    {
                        continue;
                    }
                }

                result.Add(Version(recordId, matching[0], retained: true, version.RemovedFromHead));
            }
        }

        return result.OrderBy(d => d.FileAttachmentId).ThenBy(d => d.VersionNumber).ToList();
    }

    private Task RetainedIncidentAsync(RequestContext context, Guid formRecordId, string detail, CancellationToken cancellationToken) =>
        incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, formRecordId, ExportIncidentSources.Generation, detail), cancellationToken);

    private static ExportDocumentVersion Version(Guid formRecordId, FileAttachmentVersion version, bool retained, bool removedFromHead = false) =>
        new(version.FileAttachmentId, version.VersionNumber, version.FieldDefinitionId, version.OriginalFileName, version.DetectedContentType, version.PlaintextSizeBytes,
            Convert.ToHexStringLower(version.PlaintextSha256), retained, new ExportDocumentHandle(formRecordId, version.FileAttachmentId, version.VersionNumber, version.StorageObjectKey, VerifiedDocumentEnvelope.Of(version), retained,
                version.CiphertextSizeBytes, version.CiphertextSha256),
            removedFromHead);
}

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255): the Authority cannot prove a governance record's retained versions complete
/// (<c>RETAINED_VERSION_EVIDENCE_MISSING</c>, <c>RETAINED_VERSION_INVENTORY_BOUND_EXCEEDED</c>, review M3
/// <c>RETAINED_VERSION_INVENTORY_BUDGET_EXCEEDED</c>). The export fails closed and is final.
/// </summary>
public sealed class ExportRetainedVersionEvidenceException(string code, Guid formRecordId) : Exception("retained-version evidence refused: " + code)
{
    public string Code { get; } = code;

    public Guid FormRecordId { get; } = formRecordId;
}

/// <summary>Detection sources of export security incidents (codes only).</summary>
public static class ExportIncidentSources
{
    public const string Preview = "ExportPreview";
    public const string Generation = "ExportGeneration";
    public const string Publication = "ExportPublication";
    public const string Download = "ExportDownload";
}
