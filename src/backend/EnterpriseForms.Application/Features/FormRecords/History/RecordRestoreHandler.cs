using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormRecords;

namespace EnterpriseForms.Application.Features.FormRecords.History;

/// <summary>
/// Phase C6 M3 — restore an earlier version as a NEW revision (architecture §4.2; OD-11, OD-12, OD-13; I-R). Steps:
/// <list type="number">
/// <item>Verified complete read of the current head with the Edit action: anyone who is not an effective owner now
/// (including a field-share contributor) gets the same 404 as for a missing record.</item>
/// <item>The current status must be Draft (Submitted and Archived are reopened or unarchived first, M1).</item>
/// <item>The head must still be the one reviewed (expected revision; the Authority's compare-and-swap decides at commit).</item>
/// <item>The source version and its operation come from the Authority's history (AC-1), never from business rows; its
/// exact rows are verified against the manifest accepted for it (AC-4: tampering quarantines the record).</item>
/// <item>The plan (<see cref="RestorePlanner"/>) becomes one complete owner write: current form validation (all-or-nothing),
/// current protection policy (fresh envelopes; OD-13 acknowledgement for released fields), fresh identities for anything
/// that exists only in the source; documents and the header are carried from the current head.</item>
/// <item>Prepare → stage → read back → commit as an ordinary owner operation, then audit <c>RECORD_VERSION_RESTORED</c> with the
/// reason (never values). An idempotent retry returns the committed revision without a second commit.</item>
/// </list>
/// Phase C16: AC-3 — the restore is prepared with the intent Restore and the source operation, which the Authority validates and
/// records in its journal (the history shows "Restored version N" from it). FR-C6-02 — a <see cref="RestoreSelectionRequest"/>
/// restores only selected fields, sections and entries (exclusions allowed; validated against the edit layout, all-or-nothing for
/// the selection). FR-C6-05 — selected documents of the version are restored as new current versions (<see cref="RestoreDocumentPlanner"/>,
/// <see cref="RestoredDocumentWriter"/>), in the same new revision.
/// </summary>
public sealed class RecordRestoreHandler(VerifiedRecordReader reader, IBusinessStore store, IAuthorizationAuthorityClient authority, RecordCandidateStager stager, RestoredDocumentWriter documentWriter, TimeProvider clock, IDocumentSecurityAuthority documentSecurity)
{
    public const int MaximumReasonLength = 500;

    private sealed record Loaded(VerifiedRecord Current, VerifiedRecord Source, ContentHistoryEntry Entry, RestorePlanner.RestorePlan Plan, RestoreDocumentPlanner.DocumentPlan Documents, RestorePlanner.Selection Selection)
    {
        public bool HasChanges => Plan.HasChanges || Documents.Restores.Count > 0;
    }

    public async Task<RestorePreviewResponse> PreviewAsync(RequestContext context, Guid formRecordId, long contentRevision, CancellationToken cancellationToken, RestoreSelectionRequest? selection = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var current = await ReadCurrentAsync(context, formRecordId, cancellationToken).ConfigureAwait(false);
        var loaded = await LoadSourceAsync(context, formRecordId, contentRevision, null, current, selection, cancellationToken).ConfigureAwait(false);
        var plan = loaded.Plan;
        string? blockedCode = null;
        string? blocked = null; // deprecated English fallback (C14); the client renders blockedCode and blockedReason
        ErrorReason? blockedReason = null;
        RestoreValidationResponse? validation = null;
        if (!Lifecycle.RecordLifecycle.IsContentEditable(current.Header.RecordStatus))
        {
            blockedCode = "RECORD_NOT_EDITABLE";
            blocked = $"This record is {current.Header.RecordStatus.ToLowerInvariant()}. Reopen or unarchive it as a draft before restoring a version.";
            blockedReason = ErrorReason.Of("RECORD_STATUS_LOCKED").Code("recordStatus", current.Header.RecordStatus);
        }
        else if (plan.Unsupported is not null)
        {
            blockedCode = "RESTORE_UNSUPPORTED";
            blocked = "This version can't be restored exactly: " + plan.Unsupported + ".";
            blockedReason = plan.UnsupportedNestedSection
                ? ErrorReason.Of("NESTED_SECTION_RESTORE_UNSUPPORTED").Key("groupKey", plan.UnsupportedGroupKey)
                : ErrorReason.Of("SECTION_REMOVED_AND_CHANGED").Key("groupKey", plan.UnsupportedGroupKey);
        }
        else if (loaded.Documents.BlockedSelections.Count > 0)
        {
            blockedCode = "RESTORE_DOCUMENT_NOT_RESTORABLE";
            blocked = "A selected document of this version cannot be restored.";
        }
        else if (!loaded.HasChanges)
        {
            blockedCode = "RESTORE_NO_CHANGES";
            blocked = "This version has the same values as the current record; restoring it would change nothing.";
        }
        else if (plan.HasChanges) // documents only: nothing to validate (each document was checked by the document plan)
        {
            // Dry run of the exact write the restore would make (nothing is staged): current form rules, all-or-nothing.
            try
            {
                await ApplyAsync(context, formRecordId, current, plan, await reader.AvailabilityAsync(context, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessException ex) when (ex.HttpStatusCode is 403 or 422)
            {
                validation = new RestoreValidationResponse(ex.ErrorCode, ex.Message, ex.FieldKeys, ex.Reason?.ToResponse());
                blockedCode = "RESTORE_VALIDATION_FAILED";
                blocked = "The restored values would not pass the current form's rules. Nothing can be restored until this is resolved.";
            }
        }

        var names = await NamesAsync(context, cancellationToken).ConfigureAwait(false);
        return new RestorePreviewResponse(formRecordId, RecordHistoryHandler.ToItem(loaded.Entry, names, new Dictionary<long, (string, Guid?, string)>()), loaded.Entry.CommittedOperationId,
            current.Head.CommittedContentRevision, current.ETag, current.Header.RecordStatus, blockedCode is null, blockedCode, blocked, plan.HasChanges,
            plan.Fields, plan.Sections, current.AuthorizedAttachments.Count(), current.Layout.Elements.Any(e => e.Kind == LayoutElementKinds.RelatedFormList), validation, plan.PlaintextAcknowledgementFieldKeys,
            current.LayoutVersion.FormVersionId, current.LayoutVersion.VersionNumber, blockedReason?.ToResponse(), loaded.Documents.Documents);
    }

    public async Task<RecordRestoreResponse> RestoreAsync(RequestContext context, Guid formRecordId, long contentRevision, RecordRestoreRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        // Authorization first: a caller who may not restore learns nothing about what a valid request looks like.
        var current = await ReadCurrentAsync(context, formRecordId, cancellationToken).ConfigureAwait(false);

        // Idempotent replay (a retry after a lost response): this request's operation is already the accepted head.
        var stagerKey = "restore:" + idempotencyKey;
        if (current.Head.CommittedOperationId is { } headOperation && headOperation == RecordCandidateStager.DeriveOperationId(context.OrganizationId, formRecordId, stagerKey))
        {
            return new RecordRestoreResponse(formRecordId, contentRevision, current.Head.CommittedContentRevision, headOperation, current.ETag, [], []);
        }

        var reason = request.RestoreReason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > MaximumReasonLength)
        {
            throw new BusinessException("REASON_REQUIRED", 422, $"a reason (1–{MaximumReasonLength} characters) is required to restore a version") { Reason = ErrorReason.Of("REASON_LENGTH_INVALID").Number("minLength", 1).Number("maxLength", MaximumReasonLength), FieldKeys = ["restoreReason"] };
        }

        Lifecycle.RecordLifecycle.RequireContentEditable(current);
        if (request.ExpectedCurrentContentRevision != current.Head.CommittedContentRevision)
        {
            throw new BusinessException("CONTENT_REVISION_CONFLICT", 409, "the record changed since you reviewed the restore; review it again");
        }

        // Phase C9 (D9-5, D9-6): restore validates against the record's edit layout; the one the preview showed must still be it.
        EditLayoutGuard.Require(current, request.ExpectedLayoutVersionId);

        var loaded = await LoadSourceAsync(context, formRecordId, contentRevision, request.SourceOperationId, current, request.Selection, cancellationToken).ConfigureAwait(false);
        var plan = loaded.Plan;
        if (plan.Unsupported is not null)
        {
            throw new BusinessException("RESTORE_UNSUPPORTED", 422, plan.Unsupported) { Reason = plan.UnsupportedNestedSection ? ErrorReason.Of("NESTED_SECTION_RESTORE_UNSUPPORTED").Key("groupKey", plan.UnsupportedGroupKey) : null };
        }

        loaded.Documents.RequireRestorable();
        if (!loaded.HasChanges)
        {
            throw new BusinessException("RESTORE_NO_CHANGES", 422, "this version has the same values as the current record");
        }

        if (plan.PlaintextAcknowledgementFieldKeys.Count > 0 && !request.AcknowledgePlaintext)
        {
            throw new BusinessException("PLAINTEXT_ACKNOWLEDGEMENT_REQUIRED", 422, "some restored values were encrypted in that version and would now be stored without application encryption under the field's current policy; confirm this explicitly") { FieldKeys = plan.PlaintextAcknowledgementFieldKeys };
        }

        CandidateBuilder.ApplyResult applied;
        // Phase C14b (WP-0 §3.6): restoring a value that is now unavailable (designer or organization) is a change and is refused.
        var availability = await reader.AvailabilityAsync(context, cancellationToken).ConfigureAwait(false);
        try
        {
            applied = await ApplyAsync(context, formRecordId, current, plan, availability, cancellationToken).ConfigureAwait(false);
        }
        catch (BusinessException ex) when (ex.HttpStatusCode is 403 or 422)
        {
            throw new BusinessException("RESTORE_VALIDATION_FAILED", 422, "the restored values do not pass the current form's rules (" + ex.ErrorCode + "): " + ex.Message) { FieldKeys = ex.FieldKeys, Reason = ex.Reason }; // C14: the rule's reason still applies
        }

        // Phase C16 FR-C6-05: each selected document version is re-encrypted as its target version (after every refusal above).
        var restoredDocuments = new List<Domain.Features.Documents.FileAttachmentVersion>();
        var restoreAttempt = Guid.CreateVersion7();
        var intents = new List<Guid>();
        try
        {
            foreach (var planned in loaded.Documents.Restores)
            {
                // BL-DOCSEC-01 DS-1 (§10.4, §11.1): each restored document version has an Authority Restore intent naming the verified source
                // version; the Authority reads the source row back, binds its digest and, for a re-added document, allocates the new id.
                var document = await RegisterRestoreIntentAsync(context, formRecordId, current, loaded.Source, planned, intents, cancellationToken).ConfigureAwait(false);
                restoredDocuments.Add(await documentWriter.WriteAsync(document, context.LocalUserId, restoreAttempt, cancellationToken).ConfigureAwait(false));
            }
        }
        catch
        {
            await AbandonIntentsAsync(context, intents).ConfigureAwait(false);
            throw;
        }

        var replaced = restoredDocuments.Select(d => d.FileAttachmentId).ToHashSet();
        var header = CandidateBuilder.CloneHeader(current.Header); // status, creator and links stay as they are now
        var rows = new List<ISignedContentRow>(applied.Rows);
        rows.AddRange(applied.Occurrences);
        rows.AddRange(current.AllRows.OfType<Domain.Features.Documents.FileAttachmentVersion>().Where(a => !replaced.Contains(a.FileAttachmentId)).Select(a => CandidateBuilder.CloneAttachment(a))); // other documents stay
        rows.AddRange(restoredDocuments.Select(d => CandidateBuilder.CloneAttachment(d)));
        CandidateBuilder.EnsureWithinCeiling(rows.Count + 1);

        AcceptedContentRevision accepted;
        try
        {
            // Phase C16 AC-3: the Authority validates the source (an accepted earlier version of this record) and records the intent.
            accepted = await stager.StageAndCommitAsync(context, current.Head, new RecordCandidateStager.CandidateInput(header, rows), stagerKey, cancellationToken, catalogFence: availability.RecordFence(current.Layout, current.Fields),
                intent: ContentOperationIntent.Restore(loaded.Entry.CommittedOperationId)).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == "FIELD_PROTECTION_CHANGED")
        {
            await AbandonIntentsAsync(context, intents).ConfigureAwait(false);
            throw new BusinessException("FIELD_PROTECTION_MIGRATION_PENDING", 409, "a protection change is still being applied to this record; try again shortly");
        }
        catch
        {
            await AbandonIntentsAsync(context, intents).ConfigureAwait(false);
            throw;
        }

        var now = clock.GetUtcNow();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var record = await scope.FindFormRecordAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
            if (record is not null && accepted.CommittedOperationId is not null && await scope.ProjectAcceptedHeadAsync(context.OrganizationId, formRecordId, accepted.CommittedContentRevision, accepted.CommittedOperationId, cancellationToken).ConfigureAwait(false))
            {
                record.ModifiedOn = now;
                record.ModifiedByUserId = context.LocalUserId;
                record.LastEditedFormVersionId = current.LayoutVersion.FormVersionId;
            }

            // The local document projection follows the accepted versions (as a committed upload does).
            foreach (var document in restoredDocuments)
            {
                if (await scope.FindAttachmentAsync(context.OrganizationId, document.FileAttachmentId, cancellationToken).ConfigureAwait(false) is { } attachment)
                {
                    attachment.CurrentVersionNumber = Math.Max(attachment.CurrentVersionNumber, document.VersionNumber);
                    attachment.AttachmentLifecycleState = Domain.Features.Documents.AttachmentLifecycleStates.Ready;
                    attachment.AttachmentModifiedOn = now;
                    attachment.AttachmentModifiedByUserId = context.LocalUserId;
                }
                else
                {
                    scope.AddAttachment(new Domain.Features.Documents.FileAttachment
                    {
                        FileAttachmentId = document.FileAttachmentId,
                        TenantId = document.TenantId,
                        FormRecordId = document.FormRecordId,
                        FieldDefinitionId = document.FieldDefinitionId,
                        OriginalFileName = document.OriginalFileName,
                        CurrentVersionNumber = document.VersionNumber,
                        AttachmentLifecycleState = Domain.Features.Documents.AttachmentLifecycleStates.Ready,
                        AttachmentCreatedOn = now,
                        AttachmentCreatedByUserId = context.LocalUserId,
                        AttachmentModifiedOn = now,
                        AttachmentModifiedByUserId = context.LocalUserId,
                    });
                }
            }

            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.RecordVersionRestored, $"earlier version {loaded.Entry.ContentRevision} restored as a new revision", formRecordId, current.Definition.FormDefinitionId,
                metadata: new
                {
                    contentRevision = accepted.CommittedContentRevision,
                    operationId = accepted.CommittedOperationId,
                    sourceContentRevision = loaded.Entry.ContentRevision,
                    sourceOperationId = loaded.Entry.CommittedOperationId,
                    changedFieldKeys = plan.ChangedFieldKeys,
                    clearedFieldKeys = plan.ClearedFieldKeys,
                    plaintextAcknowledged = plan.PlaintextAcknowledgementFieldKeys.Count > 0,
                    partialRestore = !loaded.Selection.IsAll,
                    excludedFieldKeys = loaded.Selection.ExcludedFieldKeys.Order(StringComparer.Ordinal).ToList(),
                    restoredDocumentCount = restoredDocuments.Count,
                    groupChanges = RecordGroupWrites.AuditOf(applied.GroupChanges),
                    reason,
                });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var etag = "\"" + accepted.CommittedContentRevision.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + (accepted.CommittedOperationId?.ToString("N") ?? string.Empty) + "\"";
        return new RecordRestoreResponse(formRecordId, loaded.Entry.ContentRevision, accepted.CommittedContentRevision, accepted.CommittedOperationId, etag, plan.ChangedFieldKeys, plan.ClearedFieldKeys,
            restoredDocuments.Select(d => d.FileAttachmentId).ToList());
    }

    private async Task<VerifiedRecord> ReadCurrentAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken)
    {
        var current = await reader.ReadAsync(context, formRecordId, ProtectedAction.Edit, cancellationToken).ConfigureAwait(false);
        if (!current.IsComplete)
        {
            // A field-share reader or contributor can never restore; same answer as for a record that does not exist.
            throw new BusinessException("NOT_FOUND", 404, "record not found");
        }

        return current;
    }

    private async Task<Loaded> LoadSourceAsync(RequestContext context, Guid formRecordId, long contentRevision, Guid? expectedSourceOperation, VerifiedRecord current, RestoreSelectionRequest? selectionRequest, CancellationToken cancellationToken)
    {
        if (contentRevision < 1 || contentRevision > current.Head.CommittedContentRevision)
        {
            throw new BusinessException("VERSION_NOT_FOUND", 404, "this version does not exist");
        }

        if (contentRevision == current.Head.CommittedContentRevision)
        {
            throw new BusinessException("VERSION_IS_CURRENT", 409, "this is the current version; there is nothing to restore");
        }

        // The version and its operation come from the Authority's accepted history (it also re-checks full read).
        var page = await authority.GetContentHistoryAsync(context.ToDelegatedUser(), context.OrganizationId, formRecordId, contentRevision - 1, 1, cancellationToken).ConfigureAwait(false);
        var entry = page.Entries.FirstOrDefault(e => e.ContentRevision == contentRevision)
                    ?? throw new BusinessException("VERSION_NOT_FOUND", 404, "this version does not exist");
        if (expectedSourceOperation is { } expected && expected != entry.CommittedOperationId)
        {
            throw new BusinessException("VERSION_CHANGED", 409, "the version you reviewed is not the version the Authority lists; review the restore again");
        }

        if (!entry.VerifiableNow)
        {
            throw new BusinessException("HISTORIC_VERSION_UNVERIFIABLE", 503, "this version can't be verified with the keys that are accepted now; nothing was restored");
        }

        var source = await reader.ReadHistoricAsync(context, formRecordId, entry.CommittedOperationId, cancellationToken).ConfigureAwait(false);
        if (!source.IsComplete || source.Verification.CommittedContentRevision != entry.ContentRevision || source.Verification.CommittedOperationId != entry.CommittedOperationId)
        {
            throw new BusinessException("INTEGRITY_VERIFICATION_FAILED", 423, "the verified version does not match the requested version; nothing was restored");
        }

        var selection = RestorePlanner.Selection.From(selectionRequest);
        var plan = await RestorePlanner.BuildAsync(
            new RestorePlanner.Snapshot(current.AllRows.OfType<FieldValueRowBase>().ToList(), current.Occurrences),
            new RestorePlanner.Snapshot(source.AllRows.OfType<FieldValueRowBase>().ToList(), source.Occurrences),
            current.Layout, current.Fields, current.Groups, current.OptionsById, current.Encryption, cancellationToken, selection,
            source.Verification.RetentionDisposedFieldDefinitionIds?.ToHashSet()).ConfigureAwait(false); // C16-AIR-04
        // Phase C16 FR-C6-05: documents of the two complete verified snapshots; only selected ones are restored.
        var documents = RestoreDocumentPlanner.Plan(current.AllRows.OfType<Domain.Features.Documents.FileAttachmentVersion>().ToList(), source.AllRows.OfType<Domain.Features.Documents.FileAttachmentVersion>().ToList(),
            current.Layout, current.Fields, selectionRequest?.DocumentIds,
            retentionDisposedVersions: (current.Verification.RetentionDisposedAttachmentVersions ?? []).Select(d => (d.FileAttachmentId, d.AttachmentVersionNumber)).ToHashSet()); // C16-AIR-14
        return new Loaded(current, source, entry, plan, documents, selection);
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-1: registers the Restore intent of one planned document. The source is the verified historic attachment row (its
    /// canonical bytes and signature as the historic manifest accepted them). A re-added document takes the attachment id the Authority
    /// allocated; a replaced one must be exactly the next version of the current attachment. A head accepted before C10 records no accepted
    /// version number on its leaf; an in-place restore then presents the attachment's current row from the verified current snapshot, which
    /// the Authority accepts only when it is byte-for-byte the accepted leaf (the version is read from that verified row).
    /// </summary>
    private async Task<RestoreDocumentPlanner.DocumentRestore> RegisterRestoreIntentAsync(RequestContext context, Guid formRecordId, VerifiedRecord current, VerifiedRecord source, RestoreDocumentPlanner.DocumentRestore planned, List<Guid> intents, CancellationToken cancellationToken)
    {
        var version = planned.Source;
        var observed = source.ObservedItems.FirstOrDefault(i => i.ItemKind == ManifestItemKind.Attachment && i.ItemId == version.FileAttachmentId)
                       ?? throw new BusinessException("INTEGRITY_VERIFICATION_FAILED", 423, "the verified version does not list this document; nothing was restored");
        DocumentAttachmentIntentResult intent;
        try
        {
            intent = await documentSecurity.RegisterDocumentIntentAsync(context.ToDelegatedUser(), new RegisterDocumentIntentRequest(context.OrganizationId, formRecordId, version.FieldDefinitionId, DocumentIntentKinds.Restore,
                version.PlaintextSizeBytes, "record-restore:" + formRecordId.ToString("N"), RestoreSource: new DocumentRestoreSource(version.FileAttachmentId, version.VersionNumber, observed.CanonicalBytesBase64, observed.RowSignatureBase64),
                RestoreIntoNewAttachment: planned.Readded, CurrentAttachmentRow: planned.Readded ? null : DocumentCurrentAttachmentRow.From(current.ObservedItems, planned.TargetFileAttachmentId)), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }

        intents.Add(intent.DocumentAttachmentIntentId);
        if (planned.Readded)
        {
            return planned with { TargetFileAttachmentId = intent.FileAttachmentId };
        }

        if (intent.FileAttachmentId != planned.TargetFileAttachmentId || intent.ReplacedAttachmentVersionNumber + 1 != planned.TargetVersionNumber)
        {
            throw new BusinessException("DOCUMENT_VERSION_SUPERSEDED", 409, "another version of this document was accepted since the restore was reviewed; review it again");
        }

        return planned;
    }

    private async Task AbandonIntentsAsync(RequestContext context, IReadOnlyList<Guid> intents)
    {
        foreach (var intentId in intents)
        {
            try
            {
                await documentSecurity.AbandonDocumentIntentAsync(context.ToDelegatedUser(), new AbandonDocumentIntentRequest(context.OrganizationId, intentId, DocumentIntentAbandonReasons.RestoreNotCommitted), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
            {
                // Consumed or unreachable: the Authority's backstop abandons an Open intent.
            }
        }
    }

    /// <summary>The complete owner write of the restore (validates; protects every value under the current policy; never stages).</summary>
    private Task<CandidateBuilder.ApplyResult> ApplyAsync(RequestContext context, Guid formRecordId, VerifiedRecord current, RestorePlanner.RestorePlan plan, Values.OptionAvailability availability, CancellationToken cancellationToken) =>
        CandidateBuilder.ApplyValuesDetailedAsync(current.AllRows.OfType<FieldValueRowBase>().ToList(), plan.Values, current.Layout, current.Fields, current.Options, null, context.OrganizationId, formRecordId, clock.GetUtcNow(), context.LocalUserId, current.OptionsById, current.Encryption, cancellationToken,
            groups: new CandidateBuilder.GroupInput(current.Groups, current.Occurrences, plan.GroupWrites.Count == 0 ? null : plan.GroupWrites), availability: availability);

    private async Task<Dictionary<Guid, string>> NamesAsync(RequestContext context, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId, u => u.DisplayName);
    }
}
