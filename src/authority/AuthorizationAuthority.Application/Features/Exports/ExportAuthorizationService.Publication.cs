using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Exports;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>Bind publication (WP-0 §3.8.1, C12-DR2-1, C12-DR2-6): validate the manifest against Authority facts, then compose and sign the statement, once per job.</summary>
public sealed partial class ExportAuthorizationService
{
    private const int MaximumParts = 10_000;

    /// <summary>Internal marker of <see cref="ValidateManifestAsync"/>: the readable projection changed (mapped to 409 EXPORT_SCOPE_CHANGED).</summary>
    private const string ScopeChangedFailure = "SCOPE_CHANGED";

    private const int MaximumEntries = 5_000;

    /// <summary>Phase C17: governance archives also carry definitions, identities and history entries.</summary>
    private const int MaximumGovernanceEntries = 200_000;

    private const int MaximumItemsPerRecord = 10_000;

    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Receives the exact <c>manifest.json</c> bytes and the committed part list. The Authority computes <c>manifestSha256</c> itself and
    /// checks, against its own facts: (1) its authorization row (same user, organization, job; not revoked or expired; scope unchanged;
    /// session = current binding); (2) the record ids, Authority-bound form ids and committed operation ids equal its record set; (3) the
    /// Merkle roots and leaf counts equal the accepted heads and appear only for complete projections; (4) the child links equal exactly
    /// the parent edges from in-scope records to resolved children; (5) every item identity is in the caller's current readable or
    /// downloadable items of the authority-complete leaf index (retained document versions against earlier accepted commits of the same
    /// record; a version the Authority cannot confirm is refused); (6) every field's data type and classification equal the Authority's;
    /// (7) the manifest's ids and value conventions are consistent. Only then is the statement composed and signed (ES256, separate key).
    /// Bind once per job: an identical retry returns the stored statement and signature; different inputs refuse and revoke.
    /// </summary>
    public async Task<ExportPublication> BindPublicationAsync(VerifiedActor actor, Guid exportAuthorizationId, BindExportPublicationRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sessionDigest = SessionDigest(request.SessionDigestBase64);
        byte[] manifestBytes;
        try
        {
            manifestBytes = Convert.FromBase64String(request.ManifestBase64 ?? string.Empty);
        }
        catch (FormatException)
        {
            throw AuthorityException.Invalid("manifest_base64 must be base64");
        }

        if (manifestBytes.Length is 0 or > ExportManifestJsonV1.MaximumManifestBytes || request.Parts is null || request.Parts.Count is 0 or > MaximumParts
            || (request.ContentSha256Hex is not null && !ExportManifestSealV1.IsDigestHex(request.ContentSha256Hex)))
        {
            throw AuthorityException.Invalid("a bounded manifest, 1..10000 parts and (CSV) a lower-case SHA-256 content digest are required");
        }

        string partsDigest;
        try
        {
            partsDigest = ExportManifestSealV1.PartsDigest(request.Parts.Select(p => new ExportArtifactPartV1(p.PartSequence, p.PartAttemptId, p.CiphertextSha256Hex)));
        }
        catch (IntegrityFormatException ex)
        {
            throw AuthorityException.Invalid(ex.Message);
        }

        var manifestSha256 = SHA256.HashData(manifestBytes);
        var requestDigest = CanonicalJson.Digest(CanonicalJson.SerializeBytes(new BindDigestBody(Hex(manifestSha256), partsDigest, request.ContentSha256Hex)));

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound, authorization) = await RequireOwnAsync(scope, request.OrganizationId, exportAuthorizationId, actor, cancellationToken, lockOrganization: true).ConfigureAwait(false);
        var session = await RequireSessionAsync(scope, state.OrganizationId, sessionDigest, bound, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        const string operation = "BindPublication";

        if (authorization.PublishedOn is not null)
        {
            if (authorization.PublicationRequestDigest is { } stored && stored.AsSpan().SequenceEqual(requestDigest) && authorization.AuthorizationRevokedOn is null)
            {
                // C12-DR2-6: a retry after a crash with identical inputs returns the stored statement and signature (no second signature).
                return ToPublication(authorization)!;
            }

            if (authorization.AuthorizationRevokedOn is null)
            {
                Revoke(scope, state, authorization, ExportRevocationReasons.PublicationConflict, ExportRevokers.Authority, now, correlationId);
                throw await RefuseLockedAsync(scope, state, authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, operation,
                    new AuthorityException(ExportErrorCodes.PublicationConflict, 409, false, "the export is already published with other inputs; it is no longer available"), authorization.ExportScopeKindName,
                    authorization.ScopeDigest, authorization.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
            }
        }

        if (authorization.AuthorizationRevokedOn is not null)
        {
            throw await RefuseLockedAsync(scope, state, authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, operation, Revoked(), authorization.ExportScopeKindName,
                authorization.ScopeDigest, authorization.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
        }

        if (authorization.BoundAuthenticatedSessionId != session.AuthenticatedSessionId)
        {
            throw ResumeRequired();
        }

        if (now >= authorization.GenerationDeadlineOn || (authorization.ScopeExpiresOn is { } scopeExpiry && now >= scopeExpiry))
        {
            throw await RefuseLockedAsync(scope, state, authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, operation, ExpiredError(), authorization.ExportScopeKindName,
                authorization.ScopeDigest, authorization.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
        }

        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var (failure, manifest) = await ValidateManifestAsync(scope, state, bound, authorization, manifestBytes, request.ContentSha256Hex, now, correlationId, cancellationToken).ConfigureAwait(false);
        if (failure == ScopeChangedFailure)
        {
            // C12 review finding 9: the caller's readable projection is no longer the one resolved at submission or resume (narrowed or
            // widened during generation): the export is invalidated as a scope change, never published.
            Revoke(scope, state, authorization, ExportRevocationReasons.ScopeChanged, ExportRevokers.Authority, now, correlationId);
            throw await RefuseLockedAsync(scope, state, authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, operation,
                new AuthorityException(ExportErrorCodes.ScopeChanged, 409, false, "the readable projection changed since the export was authorized"), authorization.ExportScopeKindName,
                authorization.ScopeDigest, authorization.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
        }

        if (failure is not null)
        {
            Revoke(scope, state, authorization, ExportRevocationReasons.ManifestRejected, ExportRevokers.Authority, now, correlationId);
            throw await RefuseLockedAsync(scope, state, authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, operation,
                new AuthorityException(ExportErrorCodes.ManifestRejected, 422, false, failure), authorization.ExportScopeKindName, authorization.ScopeDigest, authorization.RecordSetDigest,
                correlationId, cancellationToken).ConfigureAwait(false);
        }

        var publishedOn = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero);
        var statement = new ExportManifestStatementV1(state.OrganizationId, authorization.ExportJobId, authorization.ExportAuthorizationId, authorization.RequestedByAuthorityUserId,
            Hex(authorization.RecordSetDigest), Hex(manifestSha256), request.ContentSha256Hex, partsDigest, authorization.ExportIntentName, authorization.ExportFormatName, publishedOn,
            seal.KeyName, seal.KeyVersion);
        byte[] statementBytes;
        byte[] signature;
        try
        {
            statementBytes = ExportManifestSealV1.Serialize(statement);
            signature = await seal.SignAsync(statementBytes, statement, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ExportManifestSealUnavailableException or IntegrityFormatException)
        {
            // Outside Development/Testing the seal is always Unavailable (C12-DR2-5, PRD-3): exports fail closed at publication.
            throw await RefuseLockedAsync(scope, state, authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, operation,
                new AuthorityException(ExportErrorCodes.SealUnavailable, 503, seal.Operational, "the export manifest seal is not available"), authorization.ExportScopeKindName,
                authorization.ScopeDigest, authorization.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
        }

        authorization.PublicationRequestDigest = requestDigest;
        authorization.PublishedManifestSha256 = manifestSha256;
        authorization.PublishedPartsDigest = Convert.FromHexString(partsDigest);
        authorization.PublishedContentSha256 = request.ContentSha256Hex is null ? null : Convert.FromHexString(request.ContentSha256Hex);
        authorization.PublishedPartListJson = CanonicalJson.Serialize(request.Parts.OrderBy(p => p.PartSequence).ToList());
        authorization.PublishedStatementBytes = statementBytes;
        authorization.PublishedStatementSignature = signature;
        authorization.PublicationSigningKeyName = seal.KeyName;
        authorization.PublicationSigningKeyVersion = seal.KeyVersion;
        authorization.PublishedOn = publishedOn;
        authorization.ArtifactExpiresOn = publishedOn.AddHours(options.ReadyLifetimeHours);
        authorization.PublishedRecordCount = manifest!.Records.Count;
        authorization.PublishedDocumentCount = manifest.Documents.Count;
        // BL-DOCSEC-01 DS-2a: the withheld document versions the Authority re-verified (identifiers, level revision and reason only).
        authorization.PublishedWithheldDocumentCount = manifest.WithheldDocuments?.Count ?? 0;
        authorization.PublishedWithheldDocumentsJson = manifest.WithheldDocuments is { } withheldDocuments
            ? CanonicalJson.Serialize(withheldDocuments.OrderBy(w => w.FormRecordId).ThenBy(w => w.FileAttachmentId).ThenBy(w => w.VersionNumber).ToList())
            : null;
        AuditJournal.Append(scope, state, ExportJournalKinds.Published, new PublishedBody(authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, authorization.ExportFormatName,
            Hex(manifestSha256), Hex(authorization.RecordSetDigest), partsDigest, request.ContentSha256Hex, request.Parts.Count, manifest.Records.Count, manifest.Documents.Count, seal.KeyName, seal.KeyVersion,
            publishedOn, authorization.ArtifactExpiresOn.Value, state.AuthorizationRevision, correlationId, authorization.PublishedWithheldDocumentCount), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToPublication(authorization)!;
    }

    /// <summary>Returns a failure reason code (never values) or null with the parsed manifest. Transient conditions throw (503/423) and revoke nothing.</summary>
    private async Task<(string? Failure, ExportManifestV1? Manifest)> ValidateManifestAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, ExportAuthorization authorization,
        byte[] manifestBytes, string? contentSha256Hex, DateTimeOffset now, Guid correlationId, CancellationToken cancellationToken)
    {
        ExportManifestV1 manifest;
        try
        {
            manifest = ExportManifestJsonV1.Parse(manifestBytes);
        }
        catch (IntegrityFormatException)
        {
            return ("MANIFEST_UNREADABLE", null);
        }

        // (1)/(7) The manifest's own ids and conventions.
        var csv = authorization.ExportFormatName == ExportFormats.Csv;
        // C14: schema 1 (C12) and schema 2 (adds the source-label languages, a business claim like the labels themselves) are accepted.
        // C17: schema 3 for governance intents and only for them.
        if (!ExportManifestJsonV1.IsSupportedSchemaVersion(manifest.SchemaVersion) || (manifest.SchemaVersion == ExportManifestJsonV1.SchemaVersion3) != authorization.IsGovernance
            || manifest.ExportJobId != authorization.ExportJobId || manifest.OrganizationId != state.OrganizationId
            || manifest.ExportAuthorizationId != authorization.ExportAuthorizationId || manifest.RequestedByUserId != authorization.RequestedByAuthorityUserId
            || manifest.Intent != authorization.ExportIntentName || manifest.Format != authorization.ExportFormatName)
        {
            return ("MANIFEST_IDENTITY_MISMATCH", manifest);
        }

        if (manifest.ValueConventions.ValueFormat != ExportManifestJsonV1.InvariantValueFormat || manifest.ValueConventions.DateTimeTimeZone != authorization.PresentationIanaTimeZoneId
            || manifest.IdentityMapping.IdentifierScope != ExportManifestJsonV1.OrganizationLocalIdentifiers || !manifest.IdentityMapping.ReimportRequiresIdentityMapping
            || manifest.Lossy != csv || (csv ? manifest.CsvContentSha256 is null || manifest.CsvContentSha256 != contentSha256Hex : manifest.CsvContentSha256 is not null || contentSha256Hex is not null)
            || manifest.AuthorizationRevision < authorization.ResolvedAuthorizationRevision || manifest.AuthorizationRevision > state.AuthorizationRevision
            || manifest.CreatedOn < authorization.AuthorizedOn - ClockTolerance || manifest.CreatedOn > now + ClockTolerance)
        {
            return ("MANIFEST_CONVENTIONS_INVALID", manifest);
        }

        var governance = authorization.IsGovernance;
        if (manifest.Records.Count > (governance ? options.MaximumGovernanceRecords : options.MaximumRecords) || manifest.Documents.Count > (governance ? options.MaximumGovernanceDocuments : options.MaximumDocuments)
            || manifest.Entries.Count is 0 || manifest.Entries.Count > (governance ? MaximumGovernanceEntries : MaximumEntries)
            || manifest.Records.Any(r => r.Items.Count > MaximumItemsPerRecord) || manifest.Fields.Count > 10_000)
        {
            return ("MANIFEST_BOUNDS_EXCEEDED", manifest);
        }

        if (!EntriesValid(manifest.Entries))
        {
            return ("MANIFEST_ENTRIES_INVALID", manifest);
        }

        // (2) The record set: exactly the Authority's resolved set, forms and committed operations.
        var resolved = ResolvedRecords(authorization).ToDictionary(r => r.FormRecordId);
        string manifestRecordSet;
        try
        {
            manifestRecordSet = ExportManifestSealV1.RecordSetDigest(manifest.Records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId)));
        }
        catch (IntegrityFormatException)
        {
            return ("RECORD_SET_MISMATCH", manifest);
        }

        if (manifest.RecordSetDigest != Hex(authorization.RecordSetDigest) || manifestRecordSet != manifest.RecordSetDigest || manifest.Records.Count != resolved.Count
            || manifest.Records.Any(r => !resolved.TryGetValue(r.FormRecordId, out var known) || known.FormDefinitionId != r.FormDefinitionId || known.CommittedOperationId != r.CommittedOperationId
                || known.CommittedContentRevision != r.ContentRevision || r.FormVersionId == Guid.Empty))
        {
            return ("RECORD_SET_MISMATCH", manifest);
        }

        // (7) Documents and children consistent with the format and options; the top-level document list equals the records' references.
        var references = manifest.Records.SelectMany(r => r.Documents.Select(d => (r.FormRecordId, d.FileAttachmentId, d.VersionNumber))).ToList();
        var listed = manifest.Documents.Select(d => (d.FormRecordId, d.FileAttachmentId, d.VersionNumber)).ToList();
        if (references.Distinct().Count() != references.Count || listed.Distinct().Count() != listed.Count || !references.ToHashSet().SetEquals(listed)
            || manifest.Documents.Any(d => !ExportManifestSealV1.IsDigestHex(d.Sha256) || d.ByteLength < 0 || d.VersionNumber < 1 || string.IsNullOrWhiteSpace(d.ContentType) || d.ContentType.Length > 255)
            || (!authorization.DocumentsIncluded && (references.Count > 0 || manifest.WithheldDocuments is not null))
            || (!authorization.RelatedRecordsIncluded && manifest.Records.Any(r => r.ChildFormRecordIds.Count > 0)))
        {
            return ("DOCUMENTS_INCONSISTENT", manifest);
        }

        // (6) Fields: unique, of an exported form, Authority-held data type and classification, and inside the selection.
        var forms = Forms(authorization).ToHashSet();
        if (manifest.Fields.Select(f => f.FieldDefinitionId).Distinct().Count() != manifest.Fields.Count || manifest.Fields.Any(f => !forms.Contains(f.FormDefinitionId) || string.IsNullOrEmpty(f.FieldLabel) || f.FieldLabel.Length > 500))
        {
            return ("FIELD_LIST_INVALID", manifest);
        }

        var selection = authorization.SelectedFieldDefinitionIdsJson is { } selectedJson ? System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(selectedJson, CanonicalJson.Options)!.ToHashSet() : null;
        var classifications = (await ClassificationsAsync(scope, state.OrganizationId, forms, cancellationToken).ConfigureAwait(false)).ToDictionary(c => (c.FormDefinitionId, c.FieldDefinitionId));

        foreach (var field in manifest.Fields)
        {
            if (!classifications.TryGetValue((field.FormDefinitionId, field.FieldDefinitionId), out var known) || known.FieldClassification != field.FieldClassification || known.FieldDataType != field.FieldDataType)
            {
                return ("FIELD_CLASSIFICATION_MISMATCH", manifest);
            }

            if (selection is not null && !selection.Contains(field.FieldDefinitionId))
            {
                return ("FIELD_NOT_SELECTED", manifest);
            }
        }

        var fieldsById = manifest.Fields.ToDictionary(f => f.FieldDefinitionId);
        var itemIds = manifest.Records.SelectMany(r => r.Items.Select(i => i.ItemId)).ToList();
        if (itemIds.Distinct().Count() != itemIds.Count
            || manifest.Records.Any(r => r.Items.Any(i => i.ItemKind is not (nameof(ManifestItemKind.FieldValue) or nameof(ManifestItemKind.FieldSelection))
                || !fieldsById.TryGetValue(i.FieldDefinitionId, out var f) || f.FormDefinitionId != r.FormDefinitionId)))
        {
            return ("ITEM_NOT_AUTHORIZED", manifest);
        }

        var identities = itemIds.Count == 0 ? [] : (await scope.FindItemIdentitiesAsync(itemIds, cancellationToken).ConfigureAwait(false)).ToDictionary(i => i.ManifestItemId);

        // Authority facts per record, at one pinned decision: discover/read, heads and leaves, readable and downloadable items.
        var pin = await verifier.PinAsync(scope, state, organizationLocked: true, correlationId, cancellationToken).ConfigureAwait(false);
        var subject = bound.AuthorityUserId.ToString("D");
        var recordIds = manifest.Records.Select(r => r.FormRecordId).ToList();
        var formIds = forms.Order().ToList();
        var checks = recordIds.SelectMany(id => new[]
            {
                new SpiceDbCheck(ResourceTypeNames.FormRecord, id.ToString("D"), Discover, ResourceTypeNames.User, subject),
                new SpiceDbCheck(ResourceTypeNames.FormRecord, id.ToString("D"), "read", ResourceTypeNames.User, subject),
            })
            .Concat(formIds.Select(f => new SpiceDbCheck(ResourceTypeNames.FormDefinition, f.ToString("D"), ExportRecordsPermission, ResourceTypeNames.User, subject)))
            .ToList();
        // Phase C17: a governance export's basis is its executed grant (complete projections of the resolved set), never the
        // requester's own access; the grant must still be executed by this authorization and unrevoked.
        var outcomes = governance
            ? Enumerable.Repeat(SpiceDbCheckOutcome.Allowed, checks.Count).ToList()
            : (await verifier.CheckBulkAsync(pin, checks, cancellationToken).ConfigureAwait(false)).ToList();
        string? failure = null;
        if (outcomes.Skip(recordIds.Count * 2).Any(o => o != SpiceDbCheckOutcome.Allowed) || Enumerable.Range(0, recordIds.Count).Any(i => outcomes[i * 2] != SpiceDbCheckOutcome.Allowed))
        {
            failure = "AUTHORIZATION_CHANGED";
        }

        if (governance && failure is null)
        {
            failure = await ValidateGovernanceManifestAsync(scope, state.OrganizationId, authorization, manifest, cancellationToken).ConfigureAwait(false);
        }

        // Phase C15: an export never carries a challenged record (it has no unlock session); a challenge enabled since resolution refuses.
        if (failure is null && await AnyChallengedAsync(scope, state.OrganizationId, recordIds, cancellationToken).ConfigureAwait(false))
        {
            failure = RecordChallenges.RecordChallengeGate.ChallengeRequired;
        }

        var fullRead = Enumerable.Range(0, recordIds.Count).ToDictionary(i => recordIds[i], i => outcomes[(i * 2) + 1] == SpiceDbCheckOutcome.Allowed);
        var heads = (await scope.GetContentHeadsAsync(state.OrganizationId, recordIds, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        var parentEdges = (await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false))
            .Where(e => e.ResourceTypeName == ResourceTypeNames.FormRecord && e.RelationshipName == "parent" && e.SubjectTypeName == ResourceTypeNames.FormRecord && e.RemovedBySecurityCommandId is null)
            .ToLookup(e => e.SubjectEntityId, e => e.ResourceEntityId);
        var completeForms = new HashSet<Guid>();
        var readableFields = new HashSet<Guid>();

        // Pass 1: every record's accepted head and the caller's exact readable projection of it now (findings 3, 7, 9).
        var expectations = new Dictionary<Guid, (RecordContentHead Head, RecordManifestCommit Commit, List<RecordManifestLeaf> Leaves, ExpectedProjection Projection)>();
        foreach (var record in failure is null ? manifest.Records : [])
        {
            var head = heads.GetValueOrDefault(record.FormRecordId);
            if (head is null || head.ContentHeadQuarantined)
            {
                failure = "RECORD_QUARANTINED";
                break;
            }

            if (head.CommittedOperationId != record.CommittedOperationId || head.CommittedContentRevision != record.ContentRevision || head.CurrentRecordManifestCommitId is null)
            {
                failure = "CONTENT_CHANGED";
                break;
            }

            var commit = await scope.FindManifestCommitByOperationAsync(state.OrganizationId, record.FormRecordId, record.CommittedOperationId, cancellationToken).ConfigureAwait(false);
            if (commit is null)
            {
                failure = "CONTENT_CHANGED";
                break;
            }

            var leaves = await scope.GetManifestLeavesAsync(head.CurrentRecordManifestCommitId.Value, cancellationToken).ConfigureAwait(false);
            var (projection, unconfirmed) = await ExpectedProjectionAsync(scope, verifier, pin, state.OrganizationId, bound.AuthorityUserId, record.FormRecordId, fullRead[record.FormRecordId], leaves,
                selection, authorization.DocumentsIncluded, cancellationToken).ConfigureAwait(false);
            if (projection is null)
            {
                failure = unconfirmed;
                break;
            }

            expectations[record.FormRecordId] = (head, commit, leaves, projection);
        }

        // Finding 9: any difference from the projection bound at submission or resume is a scope change (checked before the claims).
        if (failure is null && !ReadableProjectionDigest(expectations.Values.Select(e => e.Projection)).AsSpan().SequenceEqual(authorization.ReadableProjectionDigest))
        {
            failure = ScopeChangedFailure;
        }

        // BL-DOCSEC-01 DS-2a: every included and withheld document's level through the one resolver, so a withheld claim is re-verified (a
        // hostile business database cannot withhold a releasable document) and an included document is still releasable (Secured).
        var withheldByRecord = (manifest.WithheldDocuments ?? []).ToLookup(w => w.FormRecordId);
        var levelIds = manifest.Documents.Select(d => d.FileAttachmentId).Concat((manifest.WithheldDocuments ?? []).Select(w => w.FileAttachmentId)).Distinct().ToList();
        var levels = failure is null && levelIds.Count > 0 ? await ContentService.AttachmentLevelsAsync(scope, state.OrganizationId, levelIds, cancellationToken).ConfigureAwait(false) : [];
        var listedDocuments = failure is null ? manifest.Documents.ToDictionary(d => (d.FormRecordId, d.FileAttachmentId, d.VersionNumber)) : [];

        // Pass 2: the manifest's claims against those facts.
        foreach (var record in failure is null ? manifest.Records : [])
        {
            var (head, commit, leaves, projection) = expectations[record.FormRecordId];

            // (3) Merkle root and leaf count only, and exactly, for complete projections.
            var complete = projection.Complete;
            if (complete ? record.MerkleRoot != Hex(head.CommittedManifestRoot) || record.LeafCount != commit.ManifestLeafCount : record.MerkleRoot is not null || record.LeafCount is not null)
            {
                failure = "MERKLE_MISMATCH";
                break;
            }

            if (complete)
            {
                completeForms.Add(record.FormDefinitionId);
            }

            // (4) Child links: exactly the Authority parent edges from this record to the children the Authority resolved for it (C12 WP2
            // fix: a record also named explicitly in the scope is not a resolved child, and without related records there are none, as
            // check (7) requires); every such edge must still be active.
            var expectedChildren = resolved.Values.Where(r => r.ParentFormRecordId == record.FormRecordId).Select(r => r.FormRecordId).ToHashSet();
            if (record.ChildFormRecordIds.Distinct().Count() != record.ChildFormRecordIds.Count || !expectedChildren.SetEquals(record.ChildFormRecordIds)
                || !expectedChildren.All(child => parentEdges[record.FormRecordId].Contains(child)))
            {
                failure = "CHILD_LINKS_MISMATCH";
                break;
            }

            // (5) Items and documents: exactly the caller's readable projection (nothing hidden listed, nothing readable omitted).
            failure = await CheckItemsAsync(scope, state.OrganizationId, record, projection, leaves, identities, fieldsById, [.. withheldByRecord[record.FormRecordId]], levels, listedDocuments, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                break;
            }

            readableFields.UnionWith(record.Items.Select(i => i.FieldDefinitionId));
            readableFields.UnionWith(projection.DocumentFields.Values);
        }

        if (!await verifier.CompleteAsync(pin, "export-publication", cancellationToken).ConfigureAwait(false))
        {
            throw AuthorityException.NotReady("authorization state moved while the export manifest was verified");
        }

        if (failure is null && manifest.Fields.Any(f => !readableFields.Contains(f.FieldDefinitionId) && !completeForms.Contains(f.FormDefinitionId)))
        {
            // A field with no listed item is acceptable only in a form of which a complete projection is exported (no hidden labels).
            failure = "FIELD_NOT_AUTHORIZED";
        }

        return (failure, manifest);
    }

    /// <summary>
    /// Check (5): the listed items equal the expected projection (an extra item is <c>ITEM_NOT_AUTHORIZED</c>, a readable item left out is
    /// <c>ITEMS_INCOMPLETE</c>, finding 3), each with its permanent binding; the listed documents are exactly the expected downloadable
    /// attachments of the selected file fields (finding 7), at their current version or, for full readers, a retained version confirmed by
    /// an earlier accepted commit of the record; and each document's file field is a listed field. BL-DOCSEC-01 DS-2a: the expected
    /// attachments are the included documents and the withheld ones together (disjoint; a withheld attachment is never also included);
    /// each withheld document is confirmed Protected at the registration revision it claims (<c>WITHHELD_DOCUMENT_UNCONFIRMED</c>
    /// otherwise), and each included document is still Secured and, when its manifest entry records a level, at that level and
    /// registration revision (<c>DOCUMENT_SECURITY_CHANGED</c> otherwise).
    /// </summary>
    private static async Task<string?> CheckItemsAsync(IAuthorityScope scope, Guid organizationId, ExportManifestRecordV1 record, ExpectedProjection projection,
        List<RecordManifestLeaf> leaves, Dictionary<Guid, ContentItemIdentity> identities, Dictionary<Guid, ExportManifestFieldV1> fieldsById,
        List<ExportManifestWithheldDocumentV1> withheld, Dictionary<Guid, AttachmentDocumentSecurity> levels, Dictionary<(Guid FormRecordId, Guid FileAttachmentId, int VersionNumber), ExportManifestDocumentV1> listedDocuments,
        CancellationToken cancellationToken)
    {
        var listed = new HashSet<(byte Kind, Guid ItemId)>();
        foreach (var item in record.Items)
        {
            var kind = item.ItemKind == nameof(ManifestItemKind.FieldValue) ? (byte)ManifestItemKind.FieldValue : (byte)ManifestItemKind.FieldSelection;
            if (!projection.Items.Contains((kind, item.ItemId)))
            {
                return "ITEM_NOT_AUTHORIZED";
            }

            if (!identities.TryGetValue(item.ItemId, out var identity) || identity.OrganizationId != organizationId || identity.FormRecordId != record.FormRecordId
                || ContentItemIdentityRules.IdentityClass(identity.ManifestItemKindCode) != ContentItemIdentityRules.IdentityClass(kind) || identity.BoundFieldDefinitionId != item.FieldDefinitionId || identity.BoundFormRecordGroupId != item.FormRecordGroupId)
            {
                return "ITEM_IDENTITY_UNCONFIRMED";
            }

            listed.Add((kind, item.ItemId));
        }

        if (!listed.SetEquals(projection.Items))
        {
            // A field item the caller can read (in the selection) is missing: a "Complete" or partial claim would silently omit it.
            return "ITEMS_INCOMPLETE";
        }

        var attachments = leaves.Where(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment).ToDictionary(l => l.ManifestItemId);
        List<RecordManifestCommit>? history = null;
        var historicLeaves = new Dictionary<Guid, List<RecordManifestLeaf>>();

        // One document version (included or withheld): an expected attachment of a listed file field, at its current version or a
        // confirmed retained version (full readers only).
        async Task<string?> CheckDocumentAsync(Guid fileAttachmentId, int versionNumber)
        {
            if (!attachments.TryGetValue(fileAttachmentId, out var current) || !projection.DocumentFields.TryGetValue(fileAttachmentId, out var fileField))
            {
                return "DOCUMENT_NOT_AUTHORIZED";
            }

            if (!fieldsById.TryGetValue(fileField, out var listedField) || listedField.FormDefinitionId != record.FormDefinitionId)
            {
                // Finding 7: a document's file field appears in the manifest's fields with its classification.
                return "DOCUMENT_FIELD_NOT_LISTED";
            }

            if (current.AttachmentVersionNumber is not { } currentVersion)
            {
                // A leaf accepted before C10 WP8 has no version evidence: the version cannot be confirmed (fail closed).
                return "DOCUMENT_VERSION_UNCONFIRMED";
            }

            if (versionNumber == currentVersion)
            {
                return null;
            }

            if (!projection.Complete || versionNumber > currentVersion)
            {
                // Partial readers get the released version only (D-3); no version newer than the head exists.
                return "DOCUMENT_NOT_AUTHORIZED";
            }

            // A retained version (full readers): confirmed only by an earlier accepted commit of the same record carrying that version.
            history ??= await scope.GetManifestCommitsAsync(organizationId, record.FormRecordId, 0, 10_000, cancellationToken).ConfigureAwait(false);
            foreach (var commit in history.Where(c => c.CommittedContentRevision < record.ContentRevision))
            {
                if (!historicLeaves.TryGetValue(commit.RecordManifestCommitId, out var older))
                {
                    older = await scope.GetManifestLeavesAsync(commit.RecordManifestCommitId, cancellationToken).ConfigureAwait(false);
                    historicLeaves[commit.RecordManifestCommitId] = older;
                }

                if (older.Any(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == fileAttachmentId && l.AttachmentVersionNumber == versionNumber))
                {
                    return null;
                }
            }

            return "DOCUMENT_VERSION_UNCONFIRMED";
        }

        foreach (var document in record.Documents)
        {
            if (await CheckDocumentAsync(document.FileAttachmentId, document.VersionNumber).ConfigureAwait(false) is { } documentFailure)
            {
                return documentFailure;
            }

            // DS-2a: an included document is releasable now (Secured, registered or legacy) and, when its entry records the level the
            // release decision reported, still at that level and registration revision.
            if (!levels.TryGetValue(document.FileAttachmentId, out var level) || level.RegistrationMissing || level.DocumentSecurityLevel != DocumentSecurityLevels.Secured
                || !listedDocuments.TryGetValue((record.FormRecordId, document.FileAttachmentId, document.VersionNumber), out var entry)
                || (entry.DocumentSecurityLevel is not null && (entry.DocumentSecurityLevel != level.DocumentSecurityLevel || entry.RegistrationRevision != level.RegistrationRevision)))
            {
                return "DOCUMENT_SECURITY_CHANGED";
            }
        }

        var withheldAttachments = new HashSet<Guid>();
        foreach (var item in withheld)
        {
            if (await CheckDocumentAsync(item.FileAttachmentId, item.VersionNumber).ConfigureAwait(false) is { } documentFailure)
            {
                return documentFailure;
            }

            // DS-2a: re-verified as withheld by the release decision's level rule: registered Protected at exactly the claimed revision.
            if (!levels.TryGetValue(item.FileAttachmentId, out var level) || level.RegistrationMissing || level.DocumentSecurityLevel != DocumentSecurityLevels.Protected
                || item.DocumentSecurityLevel != DocumentSecurityLevels.Protected || item.RegistrationRevision != level.RegistrationRevision
                || item.WithheldReasonCode != ExportManifestJsonV1.WithheldReasonPinRequired)
            {
                return "WITHHELD_DOCUMENT_UNCONFIRMED";
            }

            withheldAttachments.Add(item.FileAttachmentId);
        }

        // Every expected document is listed at its current version, included or withheld, never both (a retained version never stands
        // in for the current one; an omission that is not listed as withheld is incomplete).
        var currentListed = record.Documents.Where(d => attachments.TryGetValue(d.FileAttachmentId, out var leaf) && leaf.AttachmentVersionNumber == d.VersionNumber).Select(d => d.FileAttachmentId).ToHashSet();
        var currentWithheld = withheld.Where(w => attachments.TryGetValue(w.FileAttachmentId, out var leaf) && leaf.AttachmentVersionNumber == w.VersionNumber).Select(w => w.FileAttachmentId).ToHashSet();
        if (record.Documents.Any(d => withheldAttachments.Contains(d.FileAttachmentId)) || currentListed.Overlaps(currentWithheld))
        {
            return "DOCUMENTS_INCONSISTENT";
        }

        return currentListed.Union(currentWithheld).ToHashSet().SetEquals(projection.DocumentFields.Keys) ? null : "DOCUMENTS_INCOMPLETE";
    }

    // C12 review findings 3, 7, 9: the readable projection (pinned decisions of the caller's pin; see ExportAuthorizationService.Projection.cs).

    internal sealed record ExpectedProjection(Guid FormRecordId, bool Complete, HashSet<(byte Kind, Guid ItemId)> Items, Dictionary<Guid, Guid> DocumentFields);

    internal static async Task<(ExpectedProjection? Projection, string? Failure)> ExpectedProjectionAsync(IAuthorityScope scope, ProjectionIntegrityVerifier verifier, VerifiedProjectionSnapshot pin,
        Guid organizationId, Guid userId, Guid formRecordId, bool complete, IReadOnlyList<RecordManifestLeaf> leaves, IReadOnlySet<Guid>? selection, bool documentsIncluded, CancellationToken cancellationToken)
    {
        var subject = userId.ToString("D");
        var fieldLeaves = leaves.Where(l => l.ManifestItemKindCode is (byte)ManifestItemKind.FieldValue or (byte)ManifestItemKind.FieldSelection).ToList();
        var attachmentLeaves = documentsIncluded ? leaves.Where(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment).ToList() : [];
        var lookup = fieldLeaves.Concat(attachmentLeaves).Select(l => l.ManifestItemId).Distinct().ToList();
        var identities = lookup.Count == 0 ? [] : (await scope.FindItemIdentitiesAsync(lookup, cancellationToken).ConfigureAwait(false))
            .Where(i => i.OrganizationId == organizationId && i.FormRecordId == formRecordId).ToDictionary(i => i.ManifestItemId);

        List<RecordManifestLeaf> readable;
        if (complete)
        {
            readable = fieldLeaves;
        }
        else
        {
            var outcomes = fieldLeaves.Count == 0 ? [] : await verifier.CheckBulkAsync(pin, fieldLeaves.Select(l => new SpiceDbCheck(ResourceTypeNames.FieldItem, l.ManifestItemId.ToString("D"), "read", ResourceTypeNames.User, subject)).ToList(), cancellationToken).ConfigureAwait(false);
            readable = fieldLeaves.Where((_, i) => outcomes[i] == SpiceDbCheckOutcome.Allowed).ToList();
        }

        var items = new HashSet<(byte Kind, Guid ItemId)>();
        foreach (var leaf in readable)
        {
            var needsIdentity = selection is not null || !complete;
            if (!identities.TryGetValue(leaf.ManifestItemId, out var identity) || ContentItemIdentityRules.IdentityClass(identity.ManifestItemKindCode) != ContentItemIdentityRules.IdentityClass(leaf.ManifestItemKindCode))
            {
                if (needsIdentity)
                {
                    return (null, "ITEM_IDENTITY_UNCONFIRMED");
                }

                items.Add((leaf.ManifestItemKindCode, leaf.ManifestItemId));
                continue;
            }

            if ((!complete && identity.BoundFormRecordGroupId is not null) || (selection is not null && (identity.BoundFieldDefinitionId is not { } field || !selection.Contains(field))))
            {
                continue;
            }

            items.Add((leaf.ManifestItemKindCode, leaf.ManifestItemId));
        }

        var documents = new Dictionary<Guid, Guid>();
        if (attachmentLeaves.Count > 0)
        {
            HashSet<Guid> downloadable;
            if (complete)
            {
                downloadable = [.. attachmentLeaves.Select(l => l.ManifestItemId)];
            }
            else
            {
                var (_, released) = await ShareDocumentReadability.EvaluateAsync(checks => verifier.CheckBulkAsync(pin, checks, cancellationToken), pin.DecisionInstant, scope, organizationId, formRecordId, userId, leaves, cancellationToken).ConfigureAwait(false);
                downloadable = [.. released.Select(d => d.ItemId)];
            }

            foreach (var leaf in attachmentLeaves.Where(l => downloadable.Contains(l.ManifestItemId)))
            {
                // The file field of a document is needed for the selection rule and for the manifest's field list (C12 review finding 7).
                if (!identities.TryGetValue(leaf.ManifestItemId, out var identity) || identity.ManifestItemKindCode != leaf.ManifestItemKindCode || identity.BoundFieldDefinitionId is not { } field)
                {
                    return (null, "DOCUMENT_IDENTITY_UNCONFIRMED");
                }

                if (selection is null || selection.Contains(field))
                {
                    documents[leaf.ManifestItemId] = field;
                }
            }
        }

        return (new ExpectedProjection(formRecordId, complete, items, documents), null);
    }

    /// <summary>
    /// The readable projection of every resolved record at the resolution's pinned decision (Submit, Resume): full read per record, the
    /// head's leaves, then <see cref="ExpectedProjectionAsync"/>. Null when a projection cannot be confirmed: the caller refuses the
    /// resolution with the single scope answer (nothing is authorized on an unconfirmable set).
    /// </summary>
    private async Task<byte[]?> ResolveReadableDigestAsync(IAuthorityScope scope, VerifiedProjectionSnapshot pin, Guid organizationId, Guid userId, List<ExportResolvedRecord> records,
        IReadOnlySet<Guid>? selection, bool documentsIncluded, CancellationToken cancellationToken)
    {
        var subject = userId.ToString("D");
        var ids = records.Select(r => r.FormRecordId).ToList();
        var reads = await verifier.CheckBulkAsync(pin, ids.Select(id => new SpiceDbCheck(ResourceTypeNames.FormRecord, id.ToString("D"), "read", ResourceTypeNames.User, subject)).ToList(), cancellationToken).ConfigureAwait(false);
        var heads = (await scope.GetContentHeadsAsync(organizationId, ids, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        var projections = new List<ExpectedProjection>();
        for (var i = 0; i < ids.Count; i++)
        {
            if (heads.GetValueOrDefault(ids[i]) is not { CurrentRecordManifestCommitId: { } commit } head || head.CommittedOperationId != records[i].CommittedOperationId)
            {
                throw AuthorityException.NotReady("a record changed while the export scope was resolved");
            }

            var leaves = await scope.GetManifestLeavesAsync(commit, cancellationToken).ConfigureAwait(false);
            var (projection, failure) = await ExpectedProjectionAsync(scope, verifier, pin, organizationId, userId, ids[i], reads[i] == SpiceDbCheckOutcome.Allowed, leaves, selection, documentsIncluded, cancellationToken).ConfigureAwait(false);
            if (projection is null)
            {
                _ = failure;
                return null;
            }

            projections.Add(projection);
        }

        return ReadableProjectionDigest(projections);
    }

    private static bool EntriesValid(IReadOnlyList<ExportManifestEntryV1> entries)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var name = entry.EntryName;
            if (string.IsNullOrEmpty(name) || name.Length > 300 || !names.Add(name) || entry.ByteLength < 0 || !ExportManifestSealV1.IsDigestHex(entry.Sha256)
                || name.StartsWith('/') || name.Contains('\\', StringComparison.Ordinal) || name.Any(char.IsControl) || name.Split('/').Any(segment => segment is "" or "." or ".."))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record BindDigestBody(string ManifestSha256, string ArtifactPartsDigest, string? ContentSha256);

    private sealed record PublishedBody(Guid ExportAuthorizationId, Guid ExportJobId, Guid AuthorityUserId, string ExportFormat, string ManifestSha256, string RecordSetDigest, string ArtifactPartsDigest,
        string? ContentSha256, int PartCount, int RecordCount, int DocumentCount, string SigningKeyName, int SigningKeyVersion, DateTimeOffset PublishedOn, DateTimeOffset ArtifactExpiresOn,
        long AuthorizationRevision, Guid CorrelationId, int WithheldDocumentCount);
}
