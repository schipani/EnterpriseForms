using System.Diagnostics;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.Notifications;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Domain.Features.SecurityOperations;
using EnterpriseForms.Integrity.Exports;

namespace EnterpriseForms.Application.Features.Exports.Generation;

/// <summary>
/// Phase C12 WP2 (WP-0 §3.5, §3.6, §3.8, §4; OD-C12-1 A): one bounded advance step of an export, inside the requesting user's own request.
/// <list type="number">
/// <item>Take the job's lease in a short transaction (no transaction spans Authority or storage I/O, DR-22); a concurrent step gets 409.</item>
/// <item>Authority Check (Generation or Publication purpose): same user, the current session binding (another session: 409
/// <c>EXPORT_RESUME_REQUIRED</c>, never an invalidation), not revoked, before the deadline and <c>scopeExpiresOn</c>, <c>export_records</c>.
/// The job's record rows (hints) must reproduce the Authority-held record-set digest, otherwise the job is invalidated.</item>
/// <item>Generating: at most 25 records, 64 MiB or 10 s; each record is a fresh verified read under the caller's context at its exported
/// committed operation; frames go into ciphertext-only parts (pending row before upload); a step index part records identities and digests;
/// parts, records and progress commit together. Publishing: re-verify at most 50 records per step at their exported operations, then the
/// final step writes layouts (JSON archive) and <c>manifest.json</c> as the last part and binds the publication at the Authority.</item>
/// </list>
/// Integrity failure → Failed (security incident recorded by the verified path); access, scope or content change → Invalidated (Authority
/// authorization revoked, parts purged by the sweeper); a transient outage fails the step retryably (Failed after 5 in a row).
/// </summary>
public sealed class ExportGenerationService(
    IBusinessStore store,
    IExportAuthorizationAuthority authority,
    IExportRecordSource source,
    IExportArtifactCipher cipher,
    IFileStorageProvider storage,
    ISecurityIncidentRecorder incidents,
    TimeProvider clock,
    ExportOptions options,
    IDataGovernanceAuthority? governanceAuthority = null)
{
    private readonly ExportArtifactReader reader = new(cipher, storage);

    public async Task<ExportJobResponse> AdvanceAsync(RequestContext context, Guid exportJobId, AdvanceExportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var session = ExportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, exportJobId, cancellationToken).ConfigureAwait(false);
        if (ExportJobStates.IsTerminal(job.ExportJobState) || job.ExportJobState == ExportJobStates.Ready)
        {
            return ExportJobLifecycle.ToResponse(job);
        }

        var authorizationId = job.AuthorityExportAuthorizationId!.Value;
        if (job.IsGovernance)
        {
            // Phase C17: content reads of a governance export name its Authority authorization (the Authority decides what that confers).
            context = context with { GovernanceExportAuthorizationId = authorizationId };
        }

        if (request.ResumeInThisSession)
        {
            await ResumeAsync(context, job, session, request.UseDevelopmentStepUp, cancellationToken).ConfigureAwait(false);
            job = await LoadAsync(context, exportJobId, cancellationToken).ConfigureAwait(false);
            if (ExportJobStates.IsTerminal(job.ExportJobState))
            {
                return ExportJobLifecycle.ToResponse(job);
            }
        }

        var owner = Guid.CreateVersion7().ToString("N");
        var now = clock.GetUtcNow();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await scope.TryAcquireExportJobLeaseAsync(job.ExportJobId, owner, now, now.AddSeconds(options.LeaseSeconds), cancellationToken).ConfigureAwait(false))
            {
                throw new BusinessException(ExportErrorCodes.StepInProgress, 409, "another step of this export is running; try again shortly");
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            // C12 review finding 6: the step works from the job as it is once the lease is held, and every commit is conditional on both.
            job = await LoadAsync(context, exportJobId, cancellationToken).ConfigureAwait(false);
            var lease = new ExportStepLease(store, clock, job.ExportJobId, owner, TimeSpan.FromSeconds(options.LeaseSeconds), job.JobRevisionNumber);
            if (ExportJobStates.IsTerminal(job.ExportJobState) || job.ExportJobState == ExportJobStates.Ready)
            {
                return ExportJobLifecycle.ToResponse(job);
            }

            var purpose = job.ExportJobState == ExportJobStates.Publishing ? AuthorityExportCheckPurposes.Publication : AuthorityExportCheckPurposes.Generation;
            AuthorityExportCheckResult check;
            try
            {
                check = await authority.CheckAsync(context.ToDelegatedUser(), authorizationId, new AuthorityExportCheckRequest(context.OrganizationId, session, purpose), cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
            }

            List<ExportJobRecord> records;
            await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                records = await scope.GetExportJobRecordsAsync(job.ExportJobId, cancellationToken).ConfigureAwait(false);
            }

            if (!RecordSetHolds(job, records, check))
            {
                await IncidentAsync(context, "EXPORT_RECORD_SET_MISMATCH", ExportIncidentSources.Generation, cancellationToken).ConfigureAwait(false);
                await InvalidateAsync(context, job.ExportJobId, ExportInvalidationReasons.RecordSetMismatch, cancellationToken).ConfigureAwait(false);
                throw Invalidated();
            }

            if (job.ExportJobState == ExportJobStates.Admitted)
            {
                job = await MutateAsync(context, job.ExportJobId, lease, j => ExportJobLifecycle.Move(j, ExportJobStates.Generating, clock.GetUtcNow()), cancellationToken).ConfigureAwait(false);
            }

            if (job.ExportJobState == ExportJobStates.Generating)
            {
                await GenerateStepAsync(context, job, records, lease, cancellationToken).ConfigureAwait(false);
            }
            else if (job.ExportJobState == ExportJobStates.Publishing)
            {
                await PublishStepAsync(context, job, records, check, session, lease, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (ExportRecordException ex) when (ex.Failure == ExportRecordFailures.Transient)
        {
            throw await TransientAsync(context, job.ExportJobId, ex.DetailCode == "AUTHORITY_NOT_READY" ? "AUTHORITY_NOT_READY" : ExportRecordFailures.Transient, cancellationToken).ConfigureAwait(false);
        }
        catch (ExportRecordException ex) when (ex.Failure == ExportRecordFailures.Integrity)
        {
            await FailAsync(context, job.ExportJobId, ExportRecordFailures.Integrity, cancellationToken).ConfigureAwait(false);
            throw new BusinessException("INTEGRITY_VERIFICATION_FAILED", 423, "a record of the export failed integrity verification; the export failed");
        }
        catch (ExportRecordException ex)
        {
            await InvalidateAsync(context, job.ExportJobId, ex.Failure, cancellationToken).ConfigureAwait(false);
            throw Invalidated();
        }
        catch (ExportRetainedVersionEvidenceException ex)
        {
            // BL-DOCSEC-01 DS-2a WP-D (C-255): a record whose retained versions cannot be proven complete (a legacy attachment leaf without
            // a version number, or a history beyond the configured bound) fails the governance export closed: nothing is inferred or repaired.
            await FailAsync(context, job.ExportJobId, ex.Code, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ex.Code, 422, ex.Code switch
            {
                AuthorityExportErrorCodes.RetainedVersionEvidenceMissing => "a record has a document accepted before document versions were recorded; the package cannot prove that it carries every retained version, so the export failed",
                AuthorityExportErrorCodes.RetainedVersionInventoryBudgetExceeded => "the export's earlier document versions exceed the configured inventory budget; the export failed",
                _ => "a record's accepted history is longer than the retained-version bound; the export failed",
            });
        }
        catch (ExportScopeTooLargeException)
        {
            await FailAsync(context, job.ExportJobId, ExportErrorCodes.ArtifactTooLarge, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ExportErrorCodes.ArtifactTooLarge, 422, "the export exceeds its document or size bounds; the export failed");
        }
        catch (ExportFieldNotExportableException)
        {
            await FailAsync(context, job.ExportJobId, ExportErrorCodes.FieldNotExportable, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ExportErrorCodes.FieldNotExportable, 422, "a released field has no Authority-held classification (not in the form's latest published version); select fields explicitly");
        }
        catch (Exception ex) when (ex is ExportPartAuthenticationException or ExportArtifactFormatException)
        {
            if (ex is ExportArtifactFormatException { ReasonCode: "PART_OBJECT_MISSING" } && await EndedByLifecycleAsync(context, job.ExportJobId, cancellationToken).ConfigureAwait(false))
            {
                // DOC-MO1 review finding 1: the sweeper ended the job (generation deadline) and purged its parts while this step read them back.
                throw new BusinessException(ExportErrorCodes.StepConflict, 409, "the export changed while it was published");
            }

            // The artifact read back does not authenticate or does not frame: tamper between generation and publication (PB13-16).
            await IncidentAsync(context, ex is ExportPartAuthenticationException auth ? "EXPORT_" + auth.ReasonCode : "EXPORT_" + ((ExportArtifactFormatException)ex).ReasonCode, ExportIncidentSources.Publication, cancellationToken).ConfigureAwait(false);
            await InvalidateAsync(context, job.ExportJobId, ExportInvalidationReasons.ArtifactTampered, cancellationToken).ConfigureAwait(false);
            throw Invalidated();
        }
        catch (IOException)
        {
            throw await TransientAsync(context, job.ExportJobId, "STORAGE_UNAVAILABLE", cancellationToken).ConfigureAwait(false);
        }
        catch (EncryptionUnavailableException)
        {
            throw await TransientAsync(context, job.ExportJobId, "ENCRYPTION_UNAVAILABLE", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
            await scope.ReleaseExportJobLeaseAsync(job.ExportJobId, owner, CancellationToken.None).ConfigureAwait(false);
            await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        return ExportJobLifecycle.ToResponse(await LoadAsync(context, exportJobId, cancellationToken).ConfigureAwait(false));
    }

    // ---- Generation ----

    private async Task GenerateStepAsync(RequestContext context, ExportJob job, List<ExportJobRecord> records, ExportStepLease lease, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        List<ExportJobPart> parts;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = await scope.GetExportJobPartsAsync(job.ExportJobId, cancellationToken).ConfigureAwait(false);
        }

        var committed = parts.Where(p => p.PartCommittedOn is not null).ToList();
        if (committed.Count != job.CommittedPartCount || committed.Where((p, i) => p.PartSequenceNumber != i + 1).Any())
        {
            throw new ExportArtifactFormatException("PARTS_NOT_CONTIGUOUS");
        }

        var selection = ExportJobLifecycle.Selection(job);
        var zone = ExportJson.Zone(job.PresentationIanaTimeZoneId);
        var pending = records.Where(r => r.RecordSequenceNumber > job.ProcessedRecordCount).Take(options.StepRecordLimit).ToList();
        if (pending.Count == 0)
        {
            // Every record is already committed (a retry after a failure in publication): continue with publication.
            await MutateAsync(context, job.ExportJobId, lease, j =>
            {
                ExportJobLifecycle.Move(j, ExportJobStates.Publishing, clock.GetUtcNow());
                j.PublicationCursorNumber = 0;
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        var indexRecords = new List<ExportIndexRecordV1>();
        var processed = new List<(ExportJobRecord Record, ExportIndexRecordV1 Index)>();
        var documents = job.ExportedDocumentCount;
        // Phase C17: governance exports carry owner claims from the business projection (claims only, format §5; they confer nothing).
        Dictionary<Guid, Domain.Features.FormRecords.FormRecord> owners = [];
        if (job.IsGovernance)
        {
            await using var claims = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            owners = (await claims.GetFormRecordsAsync(job.TenantId, pending.Select(r => r.FormRecordId).ToList(), cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.FormRecordId);
        }

        await using var writer = new ExportStepWriter(store, cipher, storage, clock, job, committed.Count + 1, options.PartPlaintextBytes, lease.HeartbeatAsync);
        foreach (var record in pending)
        {
            await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
            if (processed.Count > 0 && (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(options.StepTimeLimitSeconds) || writer.PlaintextBytes >= options.StepByteLimit))
            {
                break;
            }

            // BL-DOCSEC-01 DS-2a WP-D (C-255): a governance export carries exactly the Authority's retained-version inventory and history
            // revisions of each record (never a set derived from BusinessDb staged rows); publication re-computes and compares them.
            var retained = job.IsGovernance && (job.DocumentsIncluded || job.RecordHistoryIncluded)
                ? await RetainedInventoryAsync(context, job, record, cancellationToken).ConfigureAwait(false)
                : null;
            var content = await source.ReadAsync(context, new ExportRecordRequest(record.FormRecordId, record.ExportedCommittedOperationId, job.DocumentsIncluded, selection,
                retained?.RetainedVersions.Select(v => new ExportRequiredRetainedVersion(v.FileAttachmentId, v.VersionNumber, v.SourceCommittedOperationId, v.RemovedFromHead)).ToList()), cancellationToken).ConfigureAwait(false);
            if (content.FormRecordId != record.FormRecordId || content.FormDefinitionId != record.FormDefinitionId || content.CommittedOperationId != record.ExportedCommittedOperationId
                || content.ContentRevision != record.ExportedContentRevision)
            {
                throw new ExportRecordException(ExportRecordFailures.ContentChanged, "RECORD_IDENTITY_CHANGED", record.FormRecordId);
            }

            documents += content.Documents.Count;
            if (documents > (job.IsGovernance ? options.MaximumGovernanceDocuments : options.MaximumDocuments))
            {
                throw new ExportScopeTooLargeException();
            }

            var children = job.RelatedRecordsIncluded ? records.Where(r => r.ParentFormRecordId == record.FormRecordId).OrderBy(r => r.RecordSequenceNumber).Select(r => r.FormRecordId).ToList() : [];
            var entries = new List<ExportManifestEntryV1>();

            // BL-DOCSEC-01 (§5.5, §10.3; DS-1 C-253, DS-2a C-254): the Authority's release decision for every document with this export's
            // purpose before any byte is decrypted. A document the decision withholds (a Protected document: ordinary exports exclude every
            // one whatever its unlock state, OD-DS-11b; governance and migration packages withhold its content, OD-DS-11c) is listed with its
            // level and registration revision in the signed manifest and never opened; every other refusal fails the record closed as before.
            var releases = new Dictionary<(Guid FileAttachmentId, int VersionNumber), DocumentContentReleaseDecision>();
            var released = new List<ExportDocumentVersion>();
            var withheld = new List<ExportManifestWithheldDocumentV1>();
            foreach (var document in content.Documents)
            {
                var release = await source.AuthorizeDocumentReleaseAsync(context, new ExportDocumentReleaseRequest(record.FormRecordId, document.FileAttachmentId, document.VersionNumber,
                    document.RetainedVersion, job.IsGovernance ? DocumentContentReleasePurposes.GovernancePackage : DocumentContentReleasePurposes.ExportGeneration, job.AuthorityExportAuthorizationId!.Value), cancellationToken).ConfigureAwait(false);
                if (!release.Covers(record.FormRecordId, document.FileAttachmentId, document.VersionNumber, document.RetainedVersion)
                    && release.FormRecordId == record.FormRecordId && release.FileAttachmentId == document.FileAttachmentId)
                {
                    // C-253 N-5, DS-2a review m6: the decision (released or withheld) is about another version of this very document: it was
                    // replaced after the record was read. That is a content change (the same invalidation; nothing is decrypted), not an
                    // authorization change, and never a withholding of a version the decision did not cover. Checked before the withhold branch.
                    throw new ExportRecordException(ExportRecordFailures.ContentChanged, "EXPORT_DOCUMENT_REPLACED", record.FormRecordId);
                }

                if (!release.Released && ExportDocumentWithholding.Withholds(release, record.FormRecordId, document.FileAttachmentId, document.VersionNumber, document.RetainedVersion))
                {
                    // WP-D review M2: a withheld version's stored ciphertext must exist and match its Authority-verified row (checked without
                    // decryption); otherwise the record fails as an integrity failure with an incident, never listed as withheld.
                    await source.VerifyWithheldContentAsync(context, document.Handle, cancellationToken).ConfigureAwait(false);
                    withheld.Add(ExportDocumentWithholding.Entry(release, record.FormRecordId, document.FileAttachmentId, document.VersionNumber) with
                    {
                        HeadDisposition = document.RemovedFromHead ? ExportManifestJsonV1.HeadDispositionRemovedFromHead : null,
                    });
                    continue;
                }

                if (!release.Released)
                {
                    throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, release.RefusalReasonCode ?? DocumentSecurityErrorCodes.DecisionUnavailable, record.FormRecordId);
                }

                releases[(document.FileAttachmentId, document.VersionNumber)] = release;
                released.Add(document);
            }

            if (withheld.Count > 0 && released.Any(d => withheld.Any(w => w.FileAttachmentId == d.FileAttachmentId)))
            {
                // The level is per attachment: one version released and another withheld means the level changed during this read.
                throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, DocumentSecurityErrorCodes.ExportDocumentSecurityChanged, record.FormRecordId);
            }

            var entryDocuments = new List<ExportRecordDocumentV1>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var document in released)
            {
                var name = ExportEntryNames.Document(document.FileAttachmentId, document.VersionNumber, document.OriginalFileName);
                if (!names.Add(name))
                {
                    throw new ExportRecordException(ExportRecordFailures.Integrity, "DOCUMENT_DUPLICATED", record.FormRecordId);
                }

                entryDocuments.Add(new ExportRecordDocumentV1(document.FileAttachmentId, document.VersionNumber, document.FieldDefinitionId, name, document.ContentType, document.ByteLength, document.Sha256Hex, document.RetainedVersion,
                    document.RemovedFromHead ? true : null));
            }

            var principals = new List<ExportPrincipalClaimV1>();
            var entry = new ExportRecordEntryV1(1, content.FormRecordId, content.FormDefinitionId, content.FormVersionId, content.ContentRevision, content.CommittedOperationId,
                content.CompleteProjection ? "Complete" : "Partial", content.RecordStatus, content.SubmittedOn, job.PresentationIanaTimeZoneId,
                ExportValues(content.Values, zone), children, entryDocuments, WithheldDocumentCount: withheld.Count);
            if (job.IsGovernance)
            {
                // Phase C17 (format §5): schema 2 with claims; a governance export is always a complete projection.
                if (!content.CompleteProjection)
                {
                    throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, "GOVERNANCE_PROJECTION_PARTIAL", record.FormRecordId);
                }

                var owner = owners.GetValueOrDefault(record.FormRecordId) is { } projected
                    ? projected.OwnerTeamId is { } team ? new ExportPrincipalClaimV1("Team", team) : projected.OwnerUserId is { } user ? new ExportPrincipalClaimV1("User", user) : null
                    : null;
                var creator = content.CreatedByUserId is { } created && created != Guid.Empty ? new ExportPrincipalClaimV1("User", created) : null;
                var parentLink = record.ParentFormRecordId is { } parent && content.ParentFormRecordId == parent && content.FormRelationshipDefinitionId is { } relationship
                    ? new ExportParentLinkV1(parent, relationship, content.RelationshipSortOrder ?? 0)
                    : null;
                principals.AddRange(new[] { owner, creator }.OfType<ExportPrincipalClaimV1>());
                entry = entry with { SchemaVersion = 2, OwnerClaim = owner, CreatedByClaim = creator, ParentLink = parentLink };
            }

            var written = await writer.WriteWholeAsync(ExportEntryNames.Record(record.FormRecordId), ExportJson.Serialize(entry), ExportPartKinds.Entries, cancellationToken).ConfigureAwait(false);
            entries.Add(new ExportManifestEntryV1(written.EntryName, written.Sha256, written.ByteLength));
            List<ExportManifestHistoryRevisionV3>? histories = null;
            if (job.RecordHistoryIncluded)
            {
                // Phase C17 (format §8): each earlier revision verified through the Authority's historic path before it is written.
                histories = [];
                var revisions = await source.ReadHistoryAsync(context, record.FormRecordId, content.ContentRevision, retained?.HistoryRevisions.Count ?? options.MaximumHistoryRevisionsPerRecord, cancellationToken).ConfigureAwait(false);
                if (retained is not null && !revisions.Select(r => (r.ContentRevision, r.CommittedOperationId)).SequenceEqual(retained.HistoryRevisions.Select(r => (r.ContentRevision, r.CommittedOperationId))))
                {
                    // WP-D: the history is exactly the Authority's revisions (format §4); a subset or an extra one is never published.
                    await IncidentAsync(context, "EXPORT_HISTORY_INVENTORY_MISMATCH", ExportIncidentSources.Generation, cancellationToken).ConfigureAwait(false);
                    throw new ExportRecordException(ExportRecordFailures.Integrity, "HISTORY_INVENTORY_MISMATCH", record.FormRecordId);
                }

                foreach (var revision in revisions)
                {
                    var actor = revision.ActorUserId is { } actorId ? new ExportPrincipalClaimV1("User", actorId) : null;
                    if (actor is not null)
                    {
                        principals.Add(actor);
                    }

                    var historyEntry = new ExportHistoryEntryV1(1, content.FormRecordId, content.FormDefinitionId, revision.FormVersionId, revision.ContentRevision, revision.CommittedOperationId,
                        revision.RecordStatus, revision.SubmittedOn, job.PresentationIanaTimeZoneId, ExportValues(revision.Values, zone),
                        revision.Documents.Select(d => new ExportHistoryDocumentReferenceV1(d.FileAttachmentId, d.VersionNumber, d.FieldDefinitionId)).ToList(),
                        revision.AcceptedOn, revision.ActorKind, actor);
                    var historyWritten = await writer.WriteWholeAsync(ExportEntryNames.History(record.FormRecordId, revision.ContentRevision), ExportJson.Serialize(historyEntry), ExportPartKinds.Entries, cancellationToken).ConfigureAwait(false);
                    entries.Add(new ExportManifestEntryV1(historyWritten.EntryName, historyWritten.Sha256, historyWritten.ByteLength));
                    histories.Add(new ExportManifestHistoryRevisionV3(revision.ContentRevision, revision.CommittedOperationId, historyWritten.EntryName, revision.LeafCount,
                        revision.Values.Select(v => new ExportManifestItemV1(v.ItemKind, v.ItemId, v.FieldDefinitionId, v.FormRecordGroupId)).DistinctBy(i => i.ItemId).ToList()));
                }
            }

            foreach (var (document, item) in released.Zip(entryDocuments))
            {
                // Only a released decision about exactly this document version opens it (OpenDocumentAsync refuses anything else); its level
                // and registration revision are recorded in the manifest for the download re-evaluation.
                var release = releases[(document.FileAttachmentId, document.VersionNumber)];
                var streamed = await writer.WriteStreamAsync(item.EntryName, document.ByteLength, (sink, ct) => source.OpenDocumentAsync(context, document.Handle, release, sink, ct), cancellationToken).ConfigureAwait(false);
                if (streamed.Sha256 != document.Sha256Hex)
                {
                    // The verified decryption produced bytes that do not hash to the Authority-verified row digest.
                    throw new ExportRecordException(ExportRecordFailures.Integrity, "DOCUMENT_DIGEST_MISMATCH", record.FormRecordId);
                }

                entries.Add(new ExportManifestEntryV1(streamed.EntryName, streamed.Sha256, streamed.ByteLength));
            }

            if (job.ArtifactPlaintextBytes + writer.PlaintextBytes > options.MaximumArtifactBytes)
            {
                throw new ExportScopeTooLargeException();
            }

            var index = new ExportIndexRecordV1(content.FormRecordId, content.FormDefinitionId, content.FormVersionId, content.ContentRevision, content.CommittedOperationId,
                content.CompleteProjection, content.MerkleRootHex, content.LeafCount,
                content.Values.Select(v => new ExportManifestItemV1(v.ItemKind, v.ItemId, v.FieldDefinitionId, v.FormRecordGroupId)).DistinctBy(i => i.ItemId).ToList(),
                released.Select(d => new ExportManifestDocumentV1(d.FileAttachmentId, d.VersionNumber, content.FormRecordId, d.ContentType, d.ByteLength, d.Sha256Hex,
                    releases[(d.FileAttachmentId, d.VersionNumber)].DocumentSecurityLevel, releases[(d.FileAttachmentId, d.VersionNumber)].RegistrationRevision,
                    d.RemovedFromHead ? ExportManifestJsonV1.HeadDispositionRemovedFromHead : null)).ToList(),
                content.Documents.Select(d => d.FieldDefinitionId).Distinct().ToList(), children, entries,
                content.FieldLabels.Select(l => new ExportIndexFieldLabelV1(l.Key, l.Value)).OrderBy(l => l.FieldDefinitionId).ToList(),
                histories is { Count: > 0 } ? histories : null, principals.Count > 0 ? principals.Distinct().ToList() : null,
                withheld.Count > 0 ? withheld : null);
            indexRecords.Add(index);
            processed.Add((record, index));
        }

        if (processed.Count == 0)
        {
            return;
        }

        await writer.CloseAsync(cancellationToken).ConfigureAwait(false);
        await writer.WriteWholeAsync(ExportEntryNames.Index(writer.NextSequence), ExportJson.Serialize(new ExportStepIndexV1(1, indexRecords)), ExportPartKinds.Index, cancellationToken).ConfigureAwait(false);
        await writer.CloseAsync(cancellationToken).ConfigureAwait(false);

        // Commit the step: every part, the records' part ids and the progress together, only if no other change (cancel, invalidation,
        // another session's step) happened since the step began (job revision). Otherwise nothing is committed and the sweeper deletes
        // the uploaded attempts.
        var stepParts = writer.Parts;
        var now = clock.GetUtcNow();
        await using var commit = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var current = await commit.FindExportJobAsync(context.OrganizationId, context.LocalUserId, job.ExportJobId, cancellationToken).ConfigureAwait(false);
        lease.Require(current);
        if (current!.ExportJobState != ExportJobStates.Generating)
        {
            throw new BusinessException(ExportErrorCodes.StepConflict, 409, "the export changed while this step ran; nothing of the step was kept");
        }

        var tracked = await commit.GetExportJobPartsAsync(job.ExportJobId, cancellationToken).ConfigureAwait(false);
        foreach (var part in stepParts)
        {
            var row = tracked.Single(p => p.ExportJobPartId == part.ExportJobPartId);
            row.PartCommittedOn = now;
        }

        var dataPartOf = DataPartsOf(stepParts, processed.Select(p => p.Index).ToList());
        var trackedRecords = await commit.GetExportJobRecordsAsync(job.ExportJobId, cancellationToken).ConfigureAwait(false);
        foreach (var (record, index) in processed)
        {
            trackedRecords.Single(r => r.ExportJobRecordId == record.ExportJobRecordId).ExportJobPartId = dataPartOf.GetValueOrDefault(index.FormRecordId);
            AuditRecorder.Record(commit, context, clock, AuditCategories.Record, AuditActions.ExportRecordIncluded, "verified record written into an export", index.FormRecordId, index.FormDefinitionId,
                targetEntityType: "ExportJob", targetEntityId: job.ExportJobId,
                metadata: new { exportJobId = job.ExportJobId, attachmentVersionIds = index.Documents.Select(d => d.FileAttachmentId.ToString("D") + ":" + d.VersionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList(), contentRevision = index.ContentRevision, operationId = index.CommittedOperationId });
        }

        current.ProcessedRecordCount += processed.Count;
        current.CommittedPartCount += stepParts.Count;
        current.ArtifactPlaintextBytes += writer.PlaintextBytes;
        current.ExportedDocumentCount += processed.Sum(p => p.Index.Documents.Count);
        if (processed.SelectMany(p => p.Index.WithheldDocuments ?? []).ToList() is { Count: > 0 } stepWithheld)
        {
            // BL-DOCSEC-01 DS-2a: a display hint of the withheld documents (identifiers and reason); the signed manifest is the evidence.
            current.WithheldDocumentCount += stepWithheld.Count;
            current.WithheldDocumentsJson = ExportJobLifecycle.AppendWithheld(current.WithheldDocumentsJson, stepWithheld);
        }

        current.ConsecutiveFailureCount = 0;
        current.LastErrorCode = null;
        if (current.ProcessedRecordCount == current.TotalRecordCount)
        {
            ExportJobLifecycle.Move(current, ExportJobStates.Publishing, now);
            current.PublicationCursorNumber = 0;
        }
        else
        {
            ExportJobLifecycle.Touch(current, now);
        }

        await commit.CommitAsync(cancellationToken).ConfigureAwait(false);
        lease.Committed(current);
    }

    private static List<ExportRecordValueV1> ExportValues(IEnumerable<ExportValue> values, TimeZoneInfo zone) =>
        values.Select(v => new ExportRecordValueV1(v.FieldDefinitionId, v.FormRecordGroupId, v.ItemKind, v.ItemId, v.FieldDataType,
            v.FieldDataType == "Option" ? JsonSerializer.SerializeToElement(v.FieldOptionId?.ToString("D") ?? v.InvariantText) : ExportJson.TypedValue(v.FieldDataType, v.InvariantText, zone),
            v.FieldOptionId, v.OptionLabel)).ToList();

    /// <summary>The first committed data part of each processed record (the part that holds its record entry), by sequence order.</summary>
    private static Dictionary<Guid, Guid> DataPartsOf(IReadOnlyList<ExportJobPart> parts, IReadOnlyList<ExportIndexRecordV1> records)
    {
        // Records are written in order; the step's data parts precede its index part. Without reading the parts back, the part of each
        // record is not known exactly, so the first data part of the step is recorded for all of them (a hint only).
        var first = parts.FirstOrDefault(p => p.PartContentKindName == ExportPartKinds.Entries);
        return first is null ? [] : records.ToDictionary(r => r.FormRecordId, _ => first.ExportJobPartId);
    }

    // ---- Publication ----

    private async Task PublishStepAsync(RequestContext context, ExportJob job, List<ExportJobRecord> records, AuthorityExportCheckResult check, string session, ExportStepLease lease, CancellationToken cancellationToken)
    {
        List<ExportJobPart> parts;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = await scope.GetExportJobPartsAsync(job.ExportJobId, cancellationToken).ConfigureAwait(false);
        }

        var committed = parts.Where(p => p.PartCommittedOn is not null && p.PartPurgedOn is null).OrderBy(p => p.PartSequenceNumber).ToList();
        if (committed.Count != job.CommittedPartCount)
        {
            throw new ExportArtifactFormatException("PARTS_NOT_CONTIGUOUS");
        }

        var index = await ReadIndexAsync(job, committed, cancellationToken).ConfigureAwait(false);
        if (index.Count != records.Count || records.Any(r => !index.TryGetValue(r.FormRecordId, out var i) || i.CommittedOperationId != r.ExportedCommittedOperationId || i.FormDefinitionId != r.FormDefinitionId))
        {
            throw new ExportArtifactFormatException("INDEX_INCOMPLETE");
        }

        if (job.PublicationCursorNumber < job.TotalRecordCount)
        {
            // Stepwise re-verification at the exported committed operations (DR-1, DR-7): batch for records without documents,
            // per record with DocumentStreamAdmission otherwise. HEAD_CHANGED, a lost item or a replaced document invalidates the job.
            var batch = records.Where(r => r.RecordSequenceNumber > job.PublicationCursorNumber).OrderBy(r => r.RecordSequenceNumber).Take(options.PublicationStepRecordLimit).ToList();
            var failures = await source.VerifyAsync(context, batch.Select(r => Expectation(index[r.FormRecordId])).ToList(), cancellationToken).ConfigureAwait(false);
            if (failures.Count > 0)
            {
                var failure = failures.Values.Contains(ExportRecordFailures.Integrity) ? ExportRecordFailures.Integrity : failures.Values.First();
                throw new ExportRecordException(failure, "PUBLICATION_REVERIFICATION_FAILED");
            }

            await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
            await MutateAsync(context, job.ExportJobId, lease, j =>
            {
                j.PublicationCursorNumber += batch.Count;
                j.ConsecutiveFailureCount = 0;
                j.LastErrorCode = null;
                ExportJobLifecycle.Touch(j, clock.GetUtcNow());
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        await FinalizeAsync(context, job, records, index, committed, check, session, lease, cancellationToken).ConfigureAwait(false);
    }

    private async Task FinalizeAsync(RequestContext context, ExportJob job, List<ExportJobRecord> records, Dictionary<Guid, ExportIndexRecordV1> index, List<ExportJobPart> committed,
        AuthorityExportCheckResult check, string session, ExportStepLease lease, CancellationToken cancellationToken)
    {
        var csv = job.ExportFormatName == ExportFormats.Csv;
        (ExportManifestGovernanceV3 Block, List<ExportManifestDefinitionV3> Definitions)? governance = null;
        byte[] manifestBytes;
        string? contentSha256 = null;
        var manifestPart = committed.SingleOrDefault(p => p.PartContentKindName == ExportPartKinds.Manifest);
        if (manifestPart is null)
        {
            // The Authority-held classification of every field of the exported forms (re-resolved now; a moved record set is a scope change).
            AuthorityExportScopeResolution resolution;
            try
            {
                resolution = await authority.ResolveAsync(context.ToDelegatedUser(), ExportScope.From(job).ToAuthority(context.OrganizationId, session, AuthorityExportResolveModes.Preview, null, null), cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
            }

            if (!string.Equals(resolution.RecordSetDigestHex, job.RecordSetDigestHex, StringComparison.Ordinal))
            {
                throw new ExportRecordException(ExportInvalidationReasons.ScopeChanged, "RECORD_SET_MOVED");
            }

            var ordered = records.OrderBy(r => r.RecordSequenceNumber).Select(r => index[r.FormRecordId]).ToList();
            // C14 (OD-C14-8 A): labels stay in the source language of each exported version; the manifest records it (schema 2).
            var labelLanguages = await LabelLanguagesAsync(ordered, cancellationToken).ConfigureAwait(false);
            var fields = ManifestFields(ordered, resolution.Fields, ExportJobLifecycle.Selection(job), labelLanguages);
            var entries = ordered.SelectMany(r => r.Entries).ToList();
            if (!csv)
            {
                var layouts = committed.SingleOrDefault(p => p.PartContentKindName == ExportPartKinds.Layouts) is { } layoutPart
                    ? (await reader.ReadAsync(job.TenantId, job.ExportJobId, committed, null, null, null, cancellationToken, p => p.PartAttemptId == layoutPart.PartAttemptId).ConfigureAwait(false))
                        .Select(e => new ExportManifestEntryV1(e.Name, e.Sha256Hex, e.ByteLength)).ToList()
                    : await WriteLayoutsAsync(context, job, ordered, committed.Count + 1, lease, cancellationToken).ConfigureAwait(false);
                entries.AddRange(layouts);
                committed = await CommittedPartsAsync(job.ExportJobId, cancellationToken).ConfigureAwait(false);
                if (job.IsGovernance)
                {
                    governance = await GovernanceManifestAsync(context, job, ordered, committed, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                var renderer = new ExportCsvRenderer(fields, job.PresentationIanaTimeZoneId);
                var (sha, length) = await CsvDigestAsync(job, committed, renderer, ordered, cancellationToken).ConfigureAwait(false);
                contentSha256 = sha;
                entries = [new ExportManifestEntryV1(ExportEntryNames.CsvEntry, sha, length)];
            }

            var now = clock.GetUtcNow();
            var manifest = new ExportManifestV1(ExportManifestJsonV1.CurrentSchemaVersion, job.ExportJobId, job.TenantId, job.ExportIntentName, job.ExportFormatName,
                new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero), context.LocalUserId, job.AuthorityExportAuthorizationId!.Value,
                job.RecordSetDigestHex!, check.AuthorizationRevision,
                new ExportManifestValueConventionsV1(ExportManifestJsonV1.InvariantValueFormat, job.PresentationIanaTimeZoneId),
                new ExportManifestIdentityMappingV1(ExportManifestJsonV1.OrganizationLocalIdentifiers, true),
                fields,
                ordered.Select(r => new ExportManifestRecordV1(r.FormRecordId, r.FormDefinitionId, r.FormVersionId, r.ContentRevision, r.CommittedOperationId, r.MerkleRoot, r.LeafCount,
                    r.Items, r.Documents.Select(d => new ExportManifestDocumentReferenceV1(d.FileAttachmentId, d.VersionNumber)).ToList(), r.ChildFormRecordIds)).ToList(),
                ordered.SelectMany(r => r.Documents).ToList(),
                entries, csv, contentSha256,
                ordered.Select(r => (r.FormDefinitionId, r.FormVersionId)).Distinct().OrderBy(v => v.FormVersionId)
                    .Select(v => new ExportManifestFormVersionV1(v.FormDefinitionId, v.FormVersionId, labelLanguages[v.FormVersionId])).ToList());
            if (ordered.SelectMany(r => r.WithheldDocuments ?? []).ToList() is { Count: > 0 } withheldDocuments)
            {
                // BL-DOCSEC-01 DS-2a (§10.3): every withheld document is listed in the signed manifest and the package is labelled partial.
                manifest = manifest with { WithheldDocuments = withheldDocuments, Fidelity = ExportManifestJsonV1.PartialFidelity };
            }

            if (governance is { } governed)
            {
                // Phase C17 (format §4): schema 3 with the grant, definitions, histories and the identity claims entry.
                manifest = manifest with
                {
                    SchemaVersion = ExportManifestJsonV1.SchemaVersion3,
                    Governance = governed.Block,
                    Definitions = governed.Definitions,
                    Histories = ordered.Where(r => r.Histories is { Count: > 0 }).Select(r => new ExportManifestHistoryV3(r.FormRecordId, r.Histories!)).ToList(),
                    IdentitiesEntryName = ExportEntryNames.Principals,
                };
            }

            manifestBytes = ExportManifestJsonV1.Serialize(manifest);

            // The manifest is the last part (final-part flag in its AAD); committed with its digest before the Authority bind.
            var sequence = committed.Count + 1;
            await using (var writer = new ExportStepWriter(store, cipher, storage, clock, job, sequence, long.MaxValue, lease.HeartbeatAsync))
            {
                await writer.WriteWholeAsync(ExportEntryNames.Manifest, manifestBytes, ExportPartKinds.Manifest, cancellationToken).ConfigureAwait(false);
                await writer.CloseAsync(cancellationToken).ConfigureAwait(false);
                await CommitPartsAsync(context, job.ExportJobId, writer.Parts, lease, j => j.ManifestSha256Hex = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(manifestBytes)), cancellationToken).ConfigureAwait(false);
            }

            committed = await CommittedPartsAsync(job.ExportJobId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // A crash after the manifest part was committed: the identical bytes are read back, so the Authority's bind-once retry matches.
            var read = await reader.ReadEntriesAsync(job.TenantId, job.ExportJobId, committed, p => p.PartAttemptId == manifestPart.PartAttemptId, n => n == ExportEntryNames.Manifest, ExportManifestJsonV1.MaximumManifestBytes, cancellationToken).ConfigureAwait(false);
            manifestBytes = read.GetValueOrDefault(ExportEntryNames.Manifest) ?? throw new ExportArtifactFormatException("MANIFEST_MISSING");
            contentSha256 = csv ? ExportManifestJsonV1.Parse(manifestBytes).CsvContentSha256 : null;
        }

        var partList = ExportArtifactReader.PartList(committed);
        await lease.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
        AuthorityExportPublication publication;
        try
        {
            publication = await authority.BindPublicationAsync(context.ToDelegatedUser(), job.AuthorityExportAuthorizationId!.Value,
                new AuthorityBindExportPublicationRequest(context.OrganizationId, session, Convert.ToBase64String(manifestBytes), partList.Select(p => new AuthorityExportArtifactPart(p.PartSequence, p.PartAttemptId, p.CiphertextSha256)).ToList(), contentSha256), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityExportErrorCodes.RetainedVersionInventoryBudgetExceeded)
        {
            // Review M3: the publication's aggregate retained-version budget is exhausted (the Authority revoked the export): final failure
            // with the actionable code, never a partial package.
            throw new ExportRetainedVersionEvidenceException(ex.ErrorCode, Guid.Empty);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode is AuthorityExportErrorCodes.ManifestRejected or AuthorityExportErrorCodes.PublicationConflict)
        {
            throw new ExportRecordException(ex.ErrorCode == AuthorityExportErrorCodes.ManifestRejected ? ExportInvalidationReasons.ManifestRejected : ExportInvalidationReasons.PublicationConflict, ex.ErrorCode);
        }
        catch (AuthorityClientException ex)
        {
            throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
        }

        var manifestSha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(manifestBytes));
        if (publication.ManifestSha256Hex != manifestSha || publication.ArtifactPartsDigestHex != ExportManifestSealV1.PartsDigest(partList) || publication.RecordSetDigestHex != job.RecordSetDigestHex)
        {
            throw new ExportArtifactFormatException("PUBLICATION_BINDING_MISMATCH");
        }

        var readyOn = clock.GetUtcNow();
        var expiresOn = readyOn.AddHours(options.ReadyLifetimeHours) < publication.ArtifactExpiresOn ? readyOn.AddHours(options.ReadyLifetimeHours) : publication.ArtifactExpiresOn;
        await using var commit = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var current = await commit.FindExportJobAsync(context.OrganizationId, context.LocalUserId, job.ExportJobId, cancellationToken).ConfigureAwait(false);
        lease.Require(current);
        if (current!.ExportJobState != ExportJobStates.Publishing)
        {
            throw new BusinessException(ExportErrorCodes.StepConflict, 409, "the export changed while it was published");
        }

        if (publication.WithheldDocumentCount != current.WithheldDocumentCount)
        {
            // BL-DOCSEC-01 DS-2a review m1: the job's withheld hint must equal the count the Authority re-verified in the signed manifest.
            throw new ExportArtifactFormatException("PUBLICATION_WITHHELD_MISMATCH");
        }

        current.ManifestSha256Hex = manifestSha;
        current.ReadyOn = readyOn;
        current.ExpiresOn = expiresOn;
        current.ConsecutiveFailureCount = 0;
        current.LastErrorCode = null;
        ExportJobLifecycle.Move(current, ExportJobStates.Ready, readyOn);
        AuditRecorder.Record(commit, context, clock, AuditCategories.Record, AuditActions.ExportGenerated, "export published: manifest bound and signed by the Authority", targetEntityType: "ExportJob", targetEntityId: job.ExportJobId,
            metadata: new { exportJobId = job.ExportJobId, recordCount = records.Count, documentCount = current.ExportedDocumentCount, withheldDocumentCount = current.WithheldDocumentCount, partCount = partList.Count, manifestSha256 = manifestSha });
        await NotificationWriter.RecordForExportAsync(commit, job.TenantId, current.RequestedByUserId, NotificationKinds.ExportReady, job.ExportJobId, readyOn, cancellationToken).ConfigureAwait(false);
        await commit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Included fields (§3.8): every field with an exported item and the file field of every exported document (C12 review finding 7), inside the selection, with the
    /// Authority-held data type and classification and the layout label. A field the Authority holds no classification for cannot be
    /// exported: the job fails closed rather than drop its values silently.
    /// </summary>
    /// <param name="labelLanguages">C14: the source language of each exported form version (schema 2); null writes no field label language (schema 1).</param>
    internal static List<ExportManifestFieldV1> ManifestFields(IReadOnlyList<ExportIndexRecordV1> records, IReadOnlyList<AuthorityExportFieldClassification> authorityFields, IReadOnlySet<Guid>? selection,
        IReadOnlyDictionary<Guid, string>? labelLanguages = null)
    {
        var known = authorityFields.GroupBy(f => (f.FormDefinitionId, f.FieldDefinitionId)).ToDictionary(g => g.Key, g => g.First());
        var labelled = records.SelectMany(r => r.FieldLabels.Select(l => (r.FormDefinitionId, l.FieldDefinitionId, l.FieldLabel, r.FormVersionId))).GroupBy(x => (x.FormDefinitionId, x.FieldDefinitionId)).ToDictionary(g => g.Key, g => g.Last());
        var labels = labelled.ToDictionary(e => e.Key, e => e.Value.FieldLabel);
        // The language of a field's label is the source language of the version it was taken from; a field without a layout label (its id is the
        // label) gets the language of the form's first exported version.
        var firstVersion = records.GroupBy(r => r.FormDefinitionId).ToDictionary(g => g.Key, g => g.First().FormVersionId);
        var used = records.SelectMany(r => r.Items.Select(i => (r.FormDefinitionId, i.FieldDefinitionId)))
            .Concat(records.SelectMany(r => r.DocumentFieldIds.Select(f => (r.FormDefinitionId, f)))).Distinct().ToList();
        var result = new List<ExportManifestFieldV1>();
        foreach (var (form, field) in used)
        {
            if (selection is not null && !selection.Contains(field))
            {
                throw new ExportRecordException(ExportRecordFailures.Integrity, "UNSELECTED_FIELD_RELEASED");
            }

            if (!known.TryGetValue((form, field), out var classification))
            {
                throw new ExportFieldNotExportableException();
            }

            var labelLanguage = labelLanguages is null ? null
                : labelLanguages.GetValueOrDefault(labelled.TryGetValue((form, field), out var source) ? source.FormVersionId : firstVersion.GetValueOrDefault(form)) ?? Domain.Features.FormDefinitions.FormLanguages.English;
            result.Add(new ExportManifestFieldV1(field, form, labels.GetValueOrDefault((form, field)) is { Length: > 0 } label ? label[..Math.Min(label.Length, 500)] : field.ToString("D"), classification.FieldDataType, classification.FieldClassification,
                labelLanguage));
        }

        return result.OrderBy(f => f.FormDefinitionId).ThenBy(f => f.FieldDefinitionId).ToList();
    }

    /// <summary>C14 (OD-C14-8 A): the source language of each exported form version's layout (<c>en</c> for layouts before schema 3).</summary>
    private async Task<Dictionary<Guid, string>> LabelLanguagesAsync(IReadOnlyList<ExportIndexRecordV1> records, CancellationToken cancellationToken)
    {
        var languages = new Dictionary<Guid, string>();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        foreach (var versionId in records.Select(r => r.FormVersionId).Distinct())
        {
            var version = await scope.FindFormVersionAsync(versionId, cancellationToken).ConfigureAwait(false) ?? throw new ExportRecordException(ExportRecordFailures.Integrity, "LAYOUT_VERSION_MISSING");
            languages[versionId] = FormLayoutCodec.Parse(version.LayoutJson).EffectiveSourceLanguage;
        }

        return languages;
    }

    private async Task<List<ExportManifestEntryV1>> WriteLayoutsAsync(RequestContext context, ExportJob job, IReadOnlyList<ExportIndexRecordV1> records, int sequence, ExportStepLease lease, CancellationToken cancellationToken)
    {
        // layouts/{formVersionId}.json: the authorized projected layout, the union of fields readable in that version's exported records
        // (the full layout when every exported record of the version is a complete projection and every field is exported; with a field
        // selection, C12 review finding 7, complete projections are projected to the selected fields and, with documents, selected file fields).
        var selection = ExportJobLifecycle.Selection(job);
        var entries = new List<(string Name, byte[] Bytes)>();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var group in records.GroupBy(r => r.FormVersionId).OrderBy(g => g.Key))
            {
                var version = await scope.FindFormVersionAsync(group.Key, cancellationToken).ConfigureAwait(false) ?? throw new ExportRecordException(ExportRecordFailures.Integrity, "LAYOUT_VERSION_MISSING");
                if (group.Any(r => r.FormDefinitionId != version.FormDefinitionId))
                {
                    throw new ExportRecordException(ExportRecordFailures.Integrity, "LAYOUT_VERSION_FOREIGN");
                }

                var layout = FormLayoutCodec.Parse(version.LayoutJson);
                var projected = group.All(r => r.CompleteProjection)
                    ? selection is null ? layout : AuthorizedRecordLayout.ProjectToSelection(layout, selection, job.DocumentsIncluded ? selection : new HashSet<Guid>())
                    : AuthorizedRecordLayout.Project(layout, group.SelectMany(r => r.Items.Select(i => i.FieldDefinitionId)).ToHashSet(), group.SelectMany(r => r.DocumentFieldIds).ToHashSet());
                entries.Add((ExportEntryNames.Layout(group.Key), System.Text.Encoding.UTF8.GetBytes(FormLayoutCodec.SerializePresentation(projected))));
            }
        }

        if (job.IsGovernance)
        {
            entries.AddRange(await GovernanceEntriesAsync(context, job, records, cancellationToken).ConfigureAwait(false));
        }

        var result = new List<ExportManifestEntryV1>();
        await using var writer = new ExportStepWriter(store, cipher, storage, clock, job, sequence, long.MaxValue, lease.HeartbeatAsync);
        foreach (var (name, bytes) in entries)
        {
            var written = await writer.WriteWholeAsync(name, bytes, ExportPartKinds.Layouts, cancellationToken).ConfigureAwait(false);
            result.Add(new ExportManifestEntryV1(written.EntryName, written.Sha256, written.ByteLength));
        }

        if (entries.Count == 0)
        {
            return result;
        }

        await writer.CloseAsync(cancellationToken).ConfigureAwait(false);
        await CommitPartsAsync(context, job.ExportJobId, writer.Parts, lease, null, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Phase C17 (format §6, §7): the definition entries of every form of the Authority-resolved scope (all published versions, the
    /// immutable layout JSON) and the identity claims of the principals the records and their history reference. Designer metadata and
    /// claims only; written into the layouts part so a crash before the manifest reads back exactly the same bytes.
    /// </summary>
    private async Task<List<(string Name, byte[] Bytes)>> GovernanceEntriesAsync(RequestContext context, ExportJob job, IReadOnlyList<ExportIndexRecordV1> records, CancellationToken cancellationToken)
    {
        AuthorityExportScopeResolution resolution;
        try
        {
            resolution = await authority.ResolveAsync(context.ToDelegatedUser(), ExportScope.From(job).ToAuthority(context.OrganizationId, ExportJobLifecycle.RequireSession(context), AuthorityExportResolveModes.Preview, null, null), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
        }

        var result = new List<(string Name, byte[] Bytes)>();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        foreach (var formId in resolution.FormDefinitionIds.Order())
        {
            var definition = await scope.FindFormDefinitionAsync(job.TenantId, formId, cancellationToken).ConfigureAwait(false) ?? throw new ExportRecordException(ExportRecordFailures.Integrity, "FORM_DEFINITION_MISSING");
            var fields = await scope.GetFieldDefinitionsAsync(formId, cancellationToken).ConfigureAwait(false);
            var options = await scope.GetFieldOptionsAsync(formId, cancellationToken).ConfigureAwait(false);
            var groups = await scope.GetGroupDefinitionsAsync(formId, cancellationToken).ConfigureAwait(false);
            var relationships = await scope.GetRelationshipDefinitionsAsync(job.TenantId, formId, cancellationToken).ConfigureAwait(false);
            var versions = (await scope.GetFormVersionsAsync(formId, cancellationToken).ConfigureAwait(false)).Where(v => v.FormDefinitionId == formId).OrderBy(v => v.VersionNumber).ToList();
            var entry = new ExportFormDefinitionEntryV1(1, definition.FormDefinitionId, definition.FormDefinitionName, definition.FormDefinitionDescription, definition.NameSourceLanguageCode,
                definition.VersionBehavior, definition.LifecycleStatus, definition.CurrentFormVersionId,
                fields.OrderBy(f => f.FieldKey, StringComparer.Ordinal).Select(f => new ExportFieldDefinitionV1(f.FieldDefinitionId, f.FieldKey, f.FieldDisplayName, f.FieldDescription, f.FieldDataType,
                    f.FieldClassification, f.FieldProtectionMode, f.IsSearchable, f.LifecycleStatus, f.OptionSelectionMode, f.GroupDefinitionId,
                    options.Where(o => o.FieldDefinitionId == f.FieldDefinitionId).OrderBy(o => o.OptionSortOrder).ThenBy(o => o.OptionKey, StringComparer.Ordinal)
                        .Select(o => new ExportFieldOptionV1(o.FieldOptionId, o.OptionKey, o.OptionDisplayText, o.OptionSortOrder, o.IsActive)).ToList())).ToList(),
                groups.OrderBy(g => g.GroupKey, StringComparer.Ordinal).Select(g => new ExportGroupDefinitionV1(g.GroupDefinitionId, g.GroupKey, g.GroupDisplayName, g.LifecycleStatus)).ToList(),
                relationships.Where(r => r.ParentFormDefinitionId == formId).OrderBy(r => r.RelationshipDefinitionKey, StringComparer.Ordinal)
                    .Select(r => new ExportRelationshipDefinitionV1(r.FormRelationshipDefinitionId, r.RelationshipDefinitionKey, r.RelationshipDisplayName, r.ChildFormDefinitionId, r.MinimumChildCount, r.MaximumChildCount, r.LifecycleStatus)).ToList(),
                versions.Select(v => new ExportFormVersionSummaryV1(v.FormVersionId, v.VersionNumber, v.LayoutSchemaVersion, v.PublishedOn, v.ChangeReason, v.RestoredFromFormVersionId)).ToList());
            result.Add((ExportEntryNames.DefinitionForm(formId), ExportJson.Serialize(entry)));
            foreach (var version in versions)
            {
                using var layout = JsonDocument.Parse(version.LayoutJson);
                result.Add((ExportEntryNames.DefinitionVersion(version.FormVersionId),
                    ExportJson.Serialize(new ExportFormVersionEntryV1(1, version.FormVersionId, formId, version.VersionNumber, version.LayoutSchemaVersion, layout.RootElement.Clone()))));
            }
        }

        var principals = records.SelectMany(r => r.Principals ?? []).Distinct().ToList();
        var users = (await scope.GetUsersAsync(job.TenantId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId);
        var teams = (await scope.GetTeamsAsync(job.TenantId, cancellationToken).ConfigureAwait(false)).ToDictionary(t => t.TeamId);
        var claims = new ExportPrincipalsEntryV1(1,
            principals.Where(p => p.PrincipalKind == "User").Select(p => p.SourcePrincipalId).Distinct().Order()
                .Select(id => users.TryGetValue(id, out var user)
                    ? new ExportUserClaimV1(id, user.DisplayName, string.IsNullOrWhiteSpace(user.EmailAddress) ? null : user.EmailAddress, string.IsNullOrWhiteSpace(user.ExternalSubjectIdentifier) ? null : user.ExternalSubjectIdentifier)
                    : new ExportUserClaimV1(id, string.Empty, null, null)).ToList(),
            principals.Where(p => p.PrincipalKind == "Team").Select(p => p.SourcePrincipalId).Distinct().Order()
                .Select(id => new ExportTeamClaimV1(id, teams.TryGetValue(id, out var team) ? team.TeamName : string.Empty)).ToList());
        result.Add((ExportEntryNames.Principals, ExportJson.Serialize(claims)));
        return result;
    }

    /// <summary>
    /// Phase C17 (format §4): the manifest's governance block (from the Authority-held grant) and definitions list, built from the definition
    /// entries as written in the layouts part (read back, so a retry after a crash produces the identical manifest).
    /// </summary>
    private async Task<(ExportManifestGovernanceV3 Block, List<ExportManifestDefinitionV3> Definitions)> GovernanceManifestAsync(RequestContext context, ExportJob job, IReadOnlyList<ExportIndexRecordV1> records,
        IReadOnlyList<ExportJobPart> committed, CancellationToken cancellationToken)
    {
        if (governanceAuthority is null)
        {
            throw new BusinessException("AUTHORITY_UNAVAILABLE", 503, "data-governance grants are not available here");
        }

        AuthorityDataGovernanceGrant grant;
        try
        {
            grant = await governanceAuthority.GetDataGovernanceGrantAsync(context.ToDelegatedUser(), context.OrganizationId, job.DataGovernanceGrantId!.Value, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
        }

        if (grant.ApprovedByUserId is not { } approver || grant.ExecutedExportJobId != job.ExportJobId)
        {
            throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, "GOVERNANCE_GRANT_NOT_EXECUTED");
        }

        var layoutPart = committed.Single(p => p.PartContentKindName == ExportPartKinds.Layouts);
        var forms = await reader.ReadEntriesAsync(job.TenantId, job.ExportJobId, committed, p => p.PartAttemptId == layoutPart.PartAttemptId,
            n => n.StartsWith(ExportEntryNames.DefinitionFormPrefix, StringComparison.Ordinal), 256L * 1024 * 1024, cancellationToken).ConfigureAwait(false);
        // Review C17-m6: each version is bound to the digest of its canonical layout (the digest the Authority registered for that version).
        var versionEntries = await reader.ReadEntriesAsync(job.TenantId, job.ExportJobId, committed, p => p.PartAttemptId == layoutPart.PartAttemptId,
            n => n.StartsWith("definitions/versions/", StringComparison.Ordinal), 256L * 1024 * 1024, cancellationToken).ConfigureAwait(false);
        var layoutDigests = versionEntries.Values.Select(b => ExportJson.Parse<ExportFormVersionEntryV1>(b))
            .ToDictionary(v => v.FormVersionId, v => FormDefinitions.Layout.FormLayoutDigests.CanonicalDigestHex(v.Layout.GetRawText()));
        var definitions = forms.Values.Select(b => ExportJson.Parse<ExportFormDefinitionEntryV1>(b)).OrderBy(d => d.FormDefinitionId)
            .Select(d => new ExportManifestDefinitionV3(d.FormDefinitionId, ExportEntryNames.DefinitionForm(d.FormDefinitionId),
                d.Versions.OrderBy(v => v.VersionNumber).Select(v => new ExportManifestDefinitionVersionV3(v.FormVersionId, v.VersionNumber, ExportEntryNames.DefinitionVersion(v.FormVersionId),
                    layoutDigests.GetValueOrDefault(v.FormVersionId))).ToList())).ToList();
        _ = records;
        return (new ExportManifestGovernanceV3(grant.DataGovernanceGrantId, grant.GrantScopeKind, grant.FormDefinitionId, approver, grant.TargetOrganizationId, grant.TargetApprovedByUserId,
            job.RecordHistoryIncluded, job.ExcludedChallengedRecordCount, RetainedVersionsComplete: true), definitions);
    }

    private async Task<(string Sha256, long Length)> CsvDigestAsync(ExportJob job, IReadOnlyList<ExportJobPart> committed, ExportCsvRenderer renderer, IReadOnlyList<ExportIndexRecordV1> ordered, CancellationToken cancellationToken)
    {
        var rows = await reader.ReadEntriesAsync(job.TenantId, job.ExportJobId, committed, p => p.PartContentKindName == ExportPartKinds.Entries, n => n.StartsWith("records/", StringComparison.Ordinal), options.MaximumArtifactBytes, cancellationToken).ConfigureAwait(false);
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var header = renderer.Header();
        hash.AppendData(header);
        long length = header.Length;
        foreach (var record in ordered)
        {
            var row = renderer.Row(ExportJson.Parse<ExportRecordEntryV1>(rows.GetValueOrDefault(ExportEntryNames.Record(record.FormRecordId)) ?? throw new ExportArtifactFormatException("RECORD_ENTRY_MISSING")));
            hash.AppendData(row);
            length += row.Length;
        }

        return (Convert.ToHexStringLower(hash.GetHashAndReset()), length);
    }

    private async Task<List<ExportJobPart>> CommittedPartsAsync(Guid exportJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return (await scope.GetExportJobPartsAsync(exportJobId, cancellationToken).ConfigureAwait(false)).Where(p => p.PartCommittedOn is not null && p.PartPurgedOn is null).OrderBy(p => p.PartSequenceNumber).ToList();
    }

    private async Task<Dictionary<Guid, ExportIndexRecordV1>> ReadIndexAsync(ExportJob job, IReadOnlyList<ExportJobPart> committed, CancellationToken cancellationToken)
    {
        var entries = await reader.ReadEntriesAsync(job.TenantId, job.ExportJobId, committed, p => p.PartContentKindName == ExportPartKinds.Index, n => n.StartsWith(ExportEntryNames.IndexPrefix, StringComparison.Ordinal), 64L * 1024 * 1024, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<Guid, ExportIndexRecordV1>();
        foreach (var bytes in entries.Values)
        {
            foreach (var record in ExportJson.Parse<ExportStepIndexV1>(bytes).Records)
            {
                if (!result.TryAdd(record.FormRecordId, record))
                {
                    throw new ExportArtifactFormatException("INDEX_DUPLICATED");
                }
            }
        }

        return result;
    }

    /// <summary>C12 review finding 2: the same derivation as download (retained = below the highest exported version of the attachment).</summary>
    internal static ExportRecordExpectation Expectation(ExportIndexRecordV1 record) =>
        ExportRecordExpectations.For(record.FormRecordId, record.CommittedOperationId, record.CompleteProjection, record.Items.Select(i => (i.ItemKind, i.ItemId)).ToList(),
            record.Documents.Select(d => (d.FileAttachmentId, d.VersionNumber)));

    // ---- State changes ----

    private async Task ResumeAsync(RequestContext context, ExportJob job, string session, bool stepUp, CancellationToken cancellationToken)
    {
        try
        {
            await authority.ResolveAsync(context.ToDelegatedUser(), ExportScope.From(job).ToAuthority(context.OrganizationId, session, AuthorityExportResolveModes.Resume, job.ExportJobId, ExportJobLifecycle.StepUp(stepUp)), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode is AuthorityExportErrorCodes.ScopeChanged or AuthorityExportErrorCodes.AuthorizationRevoked or AuthorityExportErrorCodes.ScopeNotAvailable or AuthorityExportErrorCodes.PermissionRequired)
        {
            // Resuming needs an unchanged scope digest and record set (§3.5); otherwise the job is invalidated, never continued.
            await InvalidateAsync(context, job.ExportJobId, ex.ErrorCode == AuthorityExportErrorCodes.ScopeChanged ? ExportInvalidationReasons.ScopeChanged : ExportInvalidationReasons.AuthorizationChanged, cancellationToken).ConfigureAwait(false);
            throw Invalidated();
        }
        catch (AuthorityClientException ex)
        {
            throw ExportErrorCodes.Map(ex);
        }
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a WP-D (C-255): the Authority's retained-version inventory of one record of a governance export, at the record's
    /// exported operation and revision. Missing version evidence and the history bound fail the export (final); a content change invalidates
    /// it; an inconsistent or quarantined history is an integrity failure; every other refusal is handled as the generation check's.
    /// </summary>
    private async Task<AuthorityExportRetainedVersionInventory> RetainedInventoryAsync(RequestContext context, ExportJob job, ExportJobRecord record, CancellationToken cancellationToken)
    {
        AuthorityExportRetainedVersionInventory inventory;
        try
        {
            inventory = await authority.GetRetainedVersionInventoryAsync(context.ToDelegatedUser(), job.AuthorityExportAuthorizationId!.Value,
                new AuthorityExportRetainedVersionInventoryRequest(context.OrganizationId, ExportJobLifecycle.RequireSession(context), record.FormRecordId, record.ExportedCommittedOperationId), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode is AuthorityExportErrorCodes.RetainedVersionEvidenceMissing or AuthorityExportErrorCodes.RetainedVersionInventoryBoundExceeded
            or AuthorityExportErrorCodes.RetainedVersionInventoryBudgetExceeded)
        {
            throw new ExportRetainedVersionEvidenceException(ex.ErrorCode, record.FormRecordId);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == "CONTENT_REVISION_CONFLICT")
        {
            throw new ExportRecordException(ExportRecordFailures.ContentChanged, "HEAD_CHANGED", record.FormRecordId, ex);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode == 423 || ex.ErrorCode == "INTEGRITY_QUARANTINE")
        {
            throw new ExportRecordException(ExportRecordFailures.Integrity, ex.ErrorCode, record.FormRecordId, ex);
        }
        catch (AuthorityClientException ex)
        {
            throw await CheckRefusedAsync(context, job, ex, cancellationToken).ConfigureAwait(false);
        }

        if (inventory.FormRecordId != record.FormRecordId || inventory.CommittedOperationId != record.ExportedCommittedOperationId || inventory.ContentRevision != record.ExportedContentRevision)
        {
            throw new ExportRecordException(ExportRecordFailures.ContentChanged, "RECORD_IDENTITY_CHANGED", record.FormRecordId);
        }

        return inventory;
    }

    private async Task<Exception> CheckRefusedAsync(RequestContext context, ExportJob job, AuthorityClientException ex, CancellationToken cancellationToken)
    {
        switch (ex.ErrorCode)
        {
            case AuthorityExportErrorCodes.ResumeRequired or AuthorityExportErrorCodes.SessionInvalid or "STEP_UP_REQUIRED" or "PB08_STEP_UP_NOT_AVAILABLE":
                return ex; // another session, or no step-up: never an invalidation (C12-DR2-11).
            case AuthorityExportErrorCodes.Expired when clock.GetUtcNow() >= (job.GenerationDeadlineOn ?? DateTimeOffset.MaxValue):
                await ExpireAsync(context, job.ExportJobId, cancellationToken).ConfigureAwait(false);
                return new BusinessException(ExportErrorCodes.Expired, 410, "the export's generation deadline passed");
            case AuthorityExportErrorCodes.Expired or AuthorityExportErrorCodes.AuthorizationRevoked or AuthorityExportErrorCodes.PermissionRequired or AuthorityExportErrorCodes.ScopeChanged
                or AuthorityExportErrorCodes.AuthorizationNotAvailable or AuthorityExportErrorCodes.ScopeNotAvailable or AuthorityExportErrorCodes.NotReady:
                await InvalidateAsync(context, job.ExportJobId, ex.ErrorCode == AuthorityExportErrorCodes.ScopeChanged ? ExportInvalidationReasons.ScopeChanged : ExportInvalidationReasons.AuthorizationChanged, cancellationToken).ConfigureAwait(false);
                return Invalidated();
            case AuthorityExportErrorCodes.SealUnavailable:
                return await TransientAsync(context, job.ExportJobId, AuthorityExportErrorCodes.SealUnavailable, cancellationToken).ConfigureAwait(false);
            default:
                if (ex.Retryable || ex.HttpStatusCode >= 500)
                {
                    return await TransientAsync(context, job.ExportJobId, ex.ErrorCode == "AUTHORIZATION_STATE_CHANGED" ? "AUTHORIZATION_STATE_CHANGED" : ExportRecordFailures.Transient, cancellationToken).ConfigureAwait(false);
                }

                return ex;
        }
    }

    private async Task<Exception> TransientAsync(RequestContext context, Guid exportJobId, string code, CancellationToken cancellationToken)
    {
        var failed = false;
        try
        {
            await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
            var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, CancellationToken.None).ConfigureAwait(false);
            if (job is not null && ExportJobStates.IsOpen(job.ExportJobState))
            {
                job.ConsecutiveFailureCount++;
                job.LastErrorCode = code;
                var now = clock.GetUtcNow();
                if (job.ConsecutiveFailureCount >= options.MaximumConsecutiveFailures)
                {
                    ExportJobLifecycle.Move(job, ExportJobStates.Failed, now);
                    AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ExportFailed, "export failed after repeated transient failures", targetEntityType: "ExportJob", targetEntityId: exportJobId,
                        metadata: new { exportJobId, reasonCode = code }, outcome: "Failed");
                    failed = true;
                }
                else
                {
                    ExportJobLifecycle.Touch(job, now);
                }

                await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Recording the failure is best effort; the step still fails retryably.
        }

        return new BusinessException(failed ? ExportErrorCodes.NotRetryable : code, 503, failed ? "the export failed after repeated transient failures; retry it later" : "a dependency of the export is unavailable; the step will be retried");
    }

    private async Task FailAsync(RequestContext context, Guid exportJobId, string code, CancellationToken cancellationToken)
    {
        await TerminalAsync(context, exportJobId, ExportJobStates.Failed, job => job.LastErrorCode = code, AuditActions.ExportFailed, "export failed", new { exportJobId, reasonCode = code }, null, cancellationToken).ConfigureAwait(false);
        await RevokeAsync(context, exportJobId, "FAILED").ConfigureAwait(false);
    }

    private async Task InvalidateAsync(RequestContext context, Guid exportJobId, string reason, CancellationToken cancellationToken)
    {
        // The Authority authorization is revoked first, so nothing of the job can be published or released after this point.
        await RevokeAsync(context, exportJobId, "INVALIDATED").ConfigureAwait(false);
        await TerminalAsync(context, exportJobId, ExportJobStates.Invalidated, job => job.InvalidationReasonCode = reason, AuditActions.ExportInvalidated, "export invalidated", new { exportJobId, reasonCode = reason },
            NotificationKinds.ExportInvalidated, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExpireAsync(RequestContext context, Guid exportJobId, CancellationToken cancellationToken)
    {
        await RevokeAsync(context, exportJobId, "EXPIRED").ConfigureAwait(false);
        await TerminalAsync(context, exportJobId, ExportJobStates.Expired, _ => { }, AuditActions.ExportExpired, "export generation deadline passed", new { exportJobId, reasonCode = "GENERATION_DEADLINE_PASSED" }, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task TerminalAsync(RequestContext context, Guid exportJobId, string state, Action<ExportJob> change, string action, string description, object metadata, string? notificationKind, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
        var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, CancellationToken.None).ConfigureAwait(false);
        if (job is null || !ExportJobStates.CanTransition(job.ExportJobState, state) || job.ExportJobState == state)
        {
            return;
        }

        var now = clock.GetUtcNow();
        change(job);
        ExportJobLifecycle.Move(job, state, now);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, action, description, targetEntityType: "ExportJob", targetEntityId: exportJobId, metadata: metadata, outcome: state == ExportJobStates.Failed ? "Failed" : "Success");
        if (notificationKind is not null)
        {
            await NotificationWriter.RecordForExportAsync(scope, job.TenantId, job.RequestedByUserId, notificationKind, exportJobId, now, CancellationToken.None).ConfigureAwait(false);
        }

        await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task RevokeAsync(RequestContext context, Guid exportJobId, string reason)
    {
        try
        {
            await authority.RevokeAsWorkloadAsync(new AuthorityRevokeExportRequest(context.OrganizationId, null, exportJobId, reason), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or TaskCanceledException)
        {
            // Revoke-only and best effort: the business state is final either way, and the Authority's own checks (deadline, scope
            // expiry, session binding) still bound the authorization; the sweeper revokes again on expiry.
        }
    }

    /// <summary>Commits parts of the final step: only while this step holds the lease at the revision it last committed (finding 6).</summary>
    private async Task CommitPartsAsync(RequestContext context, Guid exportJobId, IReadOnlyList<ExportJobPart> written, ExportStepLease lease, Action<ExportJob>? change, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        lease.Require(job);
        if (job!.ExportJobState != ExportJobStates.Publishing)
        {
            throw new BusinessException(ExportErrorCodes.StepConflict, 409, "the export changed while it was published");
        }

        var tracked = await scope.GetExportJobPartsAsync(exportJobId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        foreach (var part in written)
        {
            tracked.Single(p => p.ExportJobPartId == part.ExportJobPartId).PartCommittedOn = now;
        }

        job.CommittedPartCount += written.Count;
        change?.Invoke(job);
        ExportJobLifecycle.Touch(job, now);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        lease.Committed(job);
    }

    private async Task<ExportJob> MutateAsync(RequestContext context, Guid exportJobId, ExportStepLease lease, Action<ExportJob> change, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        lease.Require(job);
        change(job!);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        lease.Committed(job!);
        return job!;
    }

    /// <summary>DOC-MO1 review finding 1: a part missing at publication read-back is explained by the sweeper when the job is no longer Publishing or its generation deadline passed.</summary>
    private async Task<bool> EndedByLifecycleAsync(RequestContext context, Guid exportJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var current = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        return current is null || current.ExportJobState != ExportJobStates.Publishing || clock.GetUtcNow() >= (current.GenerationDeadlineOn ?? DateTimeOffset.MaxValue);
    }

    private async Task<ExportJob> LoadAsync(RequestContext context, Guid exportJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        return job is null || job.AuthorityExportAuthorizationId is null ? throw ExportErrorCodes.JobNotFound() : job;
    }

    private Task IncidentAsync(RequestContext context, string code, string source, CancellationToken cancellationToken) =>
        incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, null, source, code), cancellationToken);

    /// <summary>The Authority-held record-set digest, the job's stored digest and the one recomputed from its record rows must all agree (AC-C12-15).</summary>
    internal static bool RecordSetHolds(ExportJob job, IReadOnlyList<ExportJobRecord> records, AuthorityExportCheckResult check)
    {
        if (records.Count != job.TotalRecordCount || records.Where((r, i) => r.RecordSequenceNumber != i + 1).Any() || records.Count == 0)
        {
            return false;
        }

        string local;
        try
        {
            local = ExportJobLifecycle.RecordSetDigest(records);
        }
        catch (EnterpriseForms.Integrity.IntegrityFormatException)
        {
            return false;
        }

        return local == check.RecordSetDigestHex && local == job.RecordSetDigestHex && check.ExportJobId == job.ExportJobId;
    }

    private static BusinessException Invalidated() => new(ExportErrorCodes.Invalidated, 409, "the export is no longer available: access, scope or content changed, or the artifact failed verification");
}

/// <summary>The artifact would exceed the document or plaintext bound (WP-0 §8): the job fails (not retryable).</summary>
public sealed class ExportScopeTooLargeException() : Exception("the export exceeds its size bounds");

/// <summary>A released field has no Authority-held classification (a field no longer in the form's latest published version).</summary>
public sealed class ExportFieldNotExportableException() : Exception("a released field cannot be exported");
