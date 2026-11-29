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

    private const int MaximumEntries = 5_000;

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
        AuditJournal.Append(scope, state, ExportJournalKinds.Published, new PublishedBody(authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, authorization.ExportFormatName,
            Hex(manifestSha256), Hex(authorization.RecordSetDigest), partsDigest, request.ContentSha256Hex, request.Parts.Count, manifest.Records.Count, manifest.Documents.Count, seal.KeyName, seal.KeyVersion,
            publishedOn, authorization.ArtifactExpiresOn.Value, state.AuthorizationRevision, correlationId), clock);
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
        if (manifest.SchemaVersion != ExportManifestJsonV1.SchemaVersion || manifest.ExportJobId != authorization.ExportJobId || manifest.OrganizationId != state.OrganizationId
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

        if (manifest.Records.Count > options.MaximumRecords || manifest.Documents.Count > options.MaximumDocuments || manifest.Entries.Count is 0 or > MaximumEntries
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
            || (!authorization.DocumentsIncluded && references.Count > 0)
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
        var classifications = new Dictionary<(Guid Form, Guid Field), PublishedFieldEntry>();
        foreach (var form in forms)
        {
            if (await scope.FindLatestPublishedFormVersionAsync(state.OrganizationId, form, cancellationToken).ConfigureAwait(false) is { } version)
            {
                foreach (var entry in SecurityCommands.FieldSearchRules.ReadManifest(version))
                {
                    classifications[(form, entry.FieldDefinitionId)] = entry;
                }
            }
        }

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
        var outcomes = await verifier.CheckBulkAsync(pin, checks, cancellationToken).ConfigureAwait(false);
        string? failure = null;
        if (outcomes.Skip(recordIds.Count * 2).Any(o => o != SpiceDbCheckOutcome.Allowed) || Enumerable.Range(0, recordIds.Count).Any(i => outcomes[i * 2] != SpiceDbCheckOutcome.Allowed))
        {
            failure = "AUTHORIZATION_CHANGED";
        }

        var fullRead = Enumerable.Range(0, recordIds.Count).ToDictionary(i => recordIds[i], i => outcomes[(i * 2) + 1] == SpiceDbCheckOutcome.Allowed);
        var heads = (await scope.GetContentHeadsAsync(state.OrganizationId, recordIds, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        var parentEdges = (await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false))
            .Where(e => e.ResourceTypeName == ResourceTypeNames.FormRecord && e.RelationshipName == "parent" && e.SubjectTypeName == ResourceTypeNames.FormRecord && e.RemovedBySecurityCommandId is null)
            .ToLookup(e => e.SubjectEntityId, e => e.ResourceEntityId);
        var completeForms = new HashSet<Guid>();
        var readableFields = new HashSet<Guid>();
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

            // (3) Merkle root and leaf count only, and exactly, for complete projections.
            var complete = fullRead[record.FormRecordId];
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

            // (5) Items and documents against the authority-complete leaf index of the head.
            var leaves = await scope.GetManifestLeavesAsync(head.CurrentRecordManifestCommitId.Value, cancellationToken).ConfigureAwait(false);
            failure = await CheckItemsAsync(scope, pin, state.OrganizationId, bound.AuthorityUserId, subject, record, complete, leaves, identities, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                break;
            }

            readableFields.UnionWith(record.Items.Select(i => i.FieldDefinitionId));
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

    private async Task<string?> CheckItemsAsync(IAuthorityScope scope, VerifiedProjectionSnapshot pin, Guid organizationId, Guid userId, string subject, ExportManifestRecordV1 record, bool complete,
        List<RecordManifestLeaf> leaves, Dictionary<Guid, ContentItemIdentity> identities, CancellationToken cancellationToken)
    {
        var fieldLeaves = leaves.Where(l => l.ManifestItemKindCode is (byte)ManifestItemKind.FieldValue or (byte)ManifestItemKind.FieldSelection).ToList();
        HashSet<(byte Kind, Guid Id)> readable;
        if (complete)
        {
            readable = fieldLeaves.Select(l => (l.ManifestItemKindCode, l.ManifestItemId)).ToHashSet();
        }
        else
        {
            var outcomes = fieldLeaves.Count == 0 ? [] : await verifier.CheckBulkAsync(pin, fieldLeaves.Select(l => new SpiceDbCheck(ResourceTypeNames.FieldItem, l.ManifestItemId.ToString("D"), "read", ResourceTypeNames.User, subject)).ToList(), cancellationToken).ConfigureAwait(false);
            readable = fieldLeaves.Where((_, i) => outcomes[i] == SpiceDbCheckOutcome.Allowed).Select(l => (l.ManifestItemKindCode, l.ManifestItemId)).ToHashSet();
        }

        foreach (var item in record.Items)
        {
            var kind = item.ItemKind == nameof(ManifestItemKind.FieldValue) ? (byte)ManifestItemKind.FieldValue : (byte)ManifestItemKind.FieldSelection;
            if (!readable.Contains((kind, item.ItemId)))
            {
                return "ITEM_NOT_AUTHORIZED";
            }

            if (!identities.TryGetValue(item.ItemId, out var identity) || identity.OrganizationId != organizationId || identity.FormRecordId != record.FormRecordId
                || identity.ManifestItemKindCode != kind || identity.BoundFieldDefinitionId != item.FieldDefinitionId || identity.BoundFormRecordGroupId != item.FormRecordGroupId)
            {
                return "ITEM_IDENTITY_UNCONFIRMED";
            }
        }

        if (record.Documents.Count == 0)
        {
            return null;
        }

        var attachments = leaves.Where(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment).ToDictionary(l => l.ManifestItemId);
        HashSet<Guid> downloadable;
        if (complete)
        {
            downloadable = [.. attachments.Keys];
        }
        else
        {
            var (_, documents) = await ShareDocumentReadability.EvaluateAsync(checks => verifier.CheckBulkAsync(pin, checks, cancellationToken), pin.DecisionInstant, scope, organizationId, record.FormRecordId, userId, leaves, cancellationToken).ConfigureAwait(false);
            downloadable = [.. documents.Select(d => d.ItemId)];
        }

        List<RecordManifestCommit>? history = null;
        var historicLeaves = new Dictionary<Guid, List<RecordManifestLeaf>>();
        foreach (var document in record.Documents)
        {
            if (!attachments.TryGetValue(document.FileAttachmentId, out var current) || !downloadable.Contains(document.FileAttachmentId))
            {
                return "DOCUMENT_NOT_AUTHORIZED";
            }

            if (current.AttachmentVersionNumber is not { } currentVersion)
            {
                // A leaf accepted before C10 WP8 has no version evidence: the version cannot be confirmed (fail closed).
                return "DOCUMENT_VERSION_UNCONFIRMED";
            }

            if (document.VersionNumber == currentVersion)
            {
                continue;
            }

            if (!complete || document.VersionNumber > currentVersion)
            {
                // Partial readers get the released version only (D-3); no version newer than the head exists.
                return "DOCUMENT_NOT_AUTHORIZED";
            }

            // A retained version (full readers): confirmed only by an earlier accepted commit of the same record carrying that version.
            history ??= await scope.GetManifestCommitsAsync(organizationId, record.FormRecordId, 0, 10_000, cancellationToken).ConfigureAwait(false);
            var confirmed = false;
            foreach (var commit in history.Where(c => c.CommittedContentRevision < record.ContentRevision))
            {
                if (!historicLeaves.TryGetValue(commit.RecordManifestCommitId, out var older))
                {
                    older = await scope.GetManifestLeavesAsync(commit.RecordManifestCommitId, cancellationToken).ConfigureAwait(false);
                    historicLeaves[commit.RecordManifestCommitId] = older;
                }

                if (older.Any(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == document.FileAttachmentId && l.AttachmentVersionNumber == document.VersionNumber))
                {
                    confirmed = true;
                    break;
                }
            }

            if (!confirmed)
            {
                return "DOCUMENT_VERSION_UNCONFIRMED";
            }
        }

        return null;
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
        long AuthorizationRevision, Guid CorrelationId);
}
