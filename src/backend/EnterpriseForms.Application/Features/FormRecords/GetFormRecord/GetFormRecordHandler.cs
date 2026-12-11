using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormRecords.GetFormRecord;

/// <summary>Verified read returning the Stage A wire shape (used by the SEC tests) — see <see cref="VerifiedRecordReader"/>.</summary>
public sealed class GetFormRecordHandler(VerifiedRecordReader reader, IBusinessStore store, TimeProvider clock)
{
    public async Task<FormRecordResponse> HandleAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var verified = await reader.ReadAsync(context, formRecordId, ProtectedAction.Read, cancellationToken).ConfigureAwait(false);
        await AuditRecorder.RecordAsync(store, context, clock, AuditCategories.Record, AuditActions.RecordViewed, "verified record read", formRecordId, "Success", new { complete = verified.IsComplete, contentRevision = verified.Head.CommittedContentRevision }, cancellationToken).ConfigureAwait(false);
        // Phase C14b (§3.6, m3): stored values unchanged; statuses only for values in the caller's projection, none for an unverified type.
        var availability = await reader.AvailabilityForReadAsync(context, verified.Fields, cancellationToken).ConfigureAwait(false);
        return await verified.ToRecordResponseAsync(context.OrganizationId, "Verified", availability, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Verified read with layout, field metadata, authorized documents and permitted actions for the UI (PG-016).</summary>
public sealed class GetRecordProjectionHandler(VerifiedRecordReader reader, IBusinessStore store, IAuthorizationAuthorityClient authority, TimeProvider clock)
{
    public Task<RecordProjectionResponse> HandleAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken) =>
        HandleAsync(context, formRecordId, RecordLayoutPurpose.View, cancellationToken);

    /// <summary>
    /// Phase C9: <paramref name="purpose"/> selects the layout returned — the view layout for the record page, the edit layout
    /// for the editor (CLAUDE.md §3; Hybrid differs). Access is the same Read decision either way; an unavailable edit layout
    /// fails closed (409 EDIT_LAYOUT_UNAVAILABLE). The response always reports the current edit layout id for the D9-5 guard.
    /// </summary>
    public async Task<RecordProjectionResponse> HandleAsync(RequestContext context, Guid formRecordId, RecordLayoutPurpose purpose, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var verified = await reader.ReadAsync(context, formRecordId, ProtectedAction.Read, purpose, cancellationToken).ConfigureAwait(false);
        var user = context.ToDelegatedUser();
        var decisions = await authority.CheckPermissionsBatchAsync(user,
        [
            new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), ProtectedAction.Edit),
            new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), ProtectedAction.ManageAccess),
            new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), ProtectedAction.TransferOwnership),
        ], cancellationToken).ConfigureAwait(false);

        List<Domain.Features.RelatedForms.FormRelationshipDefinition> relationships;
        Dictionary<Guid, string> formNames;
        IReadOnlyDictionary<Guid, LocalizedFormName> localized;
        List<FileAttachment> attachments;
        RecordProjectionSummaryResponse summary;
        var linkedToParent = false;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            relationships = await scope.GetRelationshipDefinitionsAsync(context.OrganizationId, verified.Definition.FormDefinitionId, cancellationToken).ConfigureAwait(false);
            var definitions = await scope.GetFormDefinitionsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
            formNames = definitions.ToDictionary(d => d.FormDefinitionId, d => d.FormDefinitionName);
            // C14: the record's form and the child forms of its related lists (only the lists returned below are serialized).
            localized = await FormNameLocalization.LoadAsync(scope, context.OrganizationId, definitions, relationships.Select(r => r.ChildFormDefinitionId).Append(verified.Definition.FormDefinitionId), cancellationToken).ConfigureAwait(false);
            attachments = await scope.GetAttachmentsAsync(formRecordId, cancellationToken).ConfigureAwait(false);
            var row = await scope.FindFormRecordAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
            // The current link (cleared by an unlink); the signed header keeps the parent the record was created under.
            linkedToParent = row?.ParentFormRecordId is not null;
            var creator = (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(u => u.UserId == verified.Header.CreatedByUserId);
            summary = new RecordProjectionSummaryResponse(ListRecords.RecordListQuery.ReferenceFor(formRecordId), row?.CreatedOn, row?.ModifiedOn, creator?.DisplayName, verified.Header.CreatedByUserId == context.LocalUserId);
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.RecordViewed, "verified record projection read", formRecordId, metadata: new { complete = verified.IsComplete, contentRevision = verified.Head.CommittedContentRevision });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        // Documents are released only when their version leaf is in the accepted manifest and authorized (never from local rows alone).
        var attachmentNames = attachments.ToDictionary(a => a.FileAttachmentId, a => a.AttachmentLifecycleState);
        var documents = verified.AuthorizedAttachments
            .OrderBy(a => a.UploadedOn)
            .Select(a => new DocumentSummaryResponse(a.FileAttachmentId, a.FieldDefinitionId, a.OriginalFileName, a.VersionNumber, a.DetectedContentType, a.PlaintextSizeBytes, a.ScanVerdict, attachmentNames.GetValueOrDefault(a.FileAttachmentId, "Ready"), a.UploadedOn, a.UploadedByUserId, true)
            {
                DocumentSecurityLevel = verified.DocumentSecurityLevelOf(a.FileAttachmentId),
            })
            .ToList();

        // Authorized projection (CLAUDE.md §4H): a partial (share-scoped) read serializes only the field definitions,
        // layout elements, sections and relationship metadata the caller may see. Labels of unshared fields, document
        // collections and child lists are removed server-side, never merely hidden by the renderer.
        var authorizedFieldIds = verified.IsComplete ? null : verified.AuthorizedValues.Select(v => v.FieldDefinitionId).ToHashSet();
        var authorizedDocumentFieldIds = verified.IsComplete ? null : verified.AuthorizedAttachments.Select(a => a.FieldDefinitionId).ToHashSet();
        var layout = verified.IsComplete ? verified.Layout : AuthorizedLayout(verified.Layout, authorizedFieldIds!, authorizedDocumentFieldIds!);
        var visibleRelationshipIds = layout.Elements.Where(e => e.Kind == LayoutElementKinds.RelatedFormList && e.FormRelationshipDefinitionId is { } id).Select(e => e.FormRelationshipDefinitionId!.Value).ToHashSet();
        // Phase C14b (§3.2, §3.6): each option of a field in the projection carries its current availability (fields outside it are not serialized).
        var availability = await reader.AvailabilityForReadAsync(context, verified.Fields, cancellationToken).ConfigureAwait(false);
        var options = verified.Options.GroupBy(o => o.FieldDefinitionId).ToDictionary(g => g.Key, g => g.Select(o => RecordAvailabilityProjection.Option(o, availability)).ToList());
        var fields = verified.Fields
            .Where(f => authorizedFieldIds is null || authorizedFieldIds.Contains(f.FieldDefinitionId) || authorizedDocumentFieldIds!.Contains(f.FieldDefinitionId))
            .Select(f => new FieldDefinitionResponse(f.FieldDefinitionId, f.FieldKey, f.FieldDisplayName, f.FieldDescription, f.FieldDataType, f.FieldClassification, f.LifecycleStatus, options.GetValueOrDefault(f.FieldDefinitionId, []), f.FieldDefinitionRevision, f.FieldProtectionMode, f.ProtectionPolicyRevision, f.OptionSelectionMode, GroupDefinitionId: f.GroupDefinitionId))
            .ToList();
        // Phase C5: per-field edit eligibility for a share editor (never for owners; reasons never describe unreadable fields).
        List<SharedFieldAccessResponse>? sharedAccess = null;
        if (!verified.IsComplete)
        {
            var editableItems = (verified.Verification.EditableItems ?? []).Select(i => i.ItemId).ToHashSet();
            sharedAccess = SharedEdits.SharedFieldEligibility.Compute(verified.Layout, verified.FieldsById, SharedEdits.SharedFieldWriteBuilder.ReadableRows(verified), editableItems).Values
                .OrderBy(a => a.Field.FieldKey, StringComparer.Ordinal)
                .Select(a => new SharedFieldAccessResponse(a.Field.FieldKey, a.Editable && verified.Verification.ContributorWritesEnabled, a.Editable && !verified.Verification.ContributorWritesEnabled ? "ContributorWritesDisabled" : a.NotEditableReason))
                .ToList();
        }

        var version = verified.LayoutVersion;
        return new RecordProjectionResponse(
            await verified.ToRecordResponseAsync(context.OrganizationId, "Verified", availability, cancellationToken).ConfigureAwait(false),
            verified.Definition.FormDefinitionName,
            new FormVersionResponse(version.FormVersionId, version.VersionNumber, version.LayoutSchemaVersion, FormLayoutCodec.SerializePresentation(layout), version.ChangeReason, version.RestoredFromFormVersionId, version.PublishedOn, version.PublishedByUserId),
            fields,
            documents,
            relationships.Where(r => verified.IsComplete || visibleRelationshipIds.Contains(r.FormRelationshipDefinitionId)).Select(r => new RelationshipDefinitionResponse(r.FormRelationshipDefinitionId, r.ParentFormDefinitionId, r.ChildFormDefinitionId, formNames.GetValueOrDefault(r.ChildFormDefinitionId, string.Empty), r.RelationshipDefinitionKey, r.RelationshipDisplayName, r.MinimumChildCount, r.MaximumChildCount, r.LifecycleStatus,
                localized.GetValueOrDefault(r.ChildFormDefinitionId)?.SourceLanguage, localized.GetValueOrDefault(r.ChildFormDefinitionId)?.Translations)).ToList(),
            // C10: a child record is owned through its parent and cannot be transferred on its own (the Authority refuses it).
            new RecordPermissionsResponse(true, decisions[0].Allowed, decisions[1].Allowed, decisions[2].Allowed && !linkedToParent, verified.IsComplete, sharedAccess?.Any(a => a.Editable) == true && Lifecycle.RecordLifecycle.IsContentEditable(verified.Header.RecordStatus), verified.Verification.ContributorWritesEnabled),
            verified.Header.ParentFormRecordId,
            verified.Header.FormRelationshipDefinitionId,
            verified.ETag,
            summary,
            sharedAccess,
            // Phase C6 M1: status from the Authority-verified signed header (also for a partial projection); transitions only for the owner.
            new RecordLifecycleStateResponse(verified.Header.RecordStatus, verified.Header.SubmittedOn, verified.IsComplete ? Lifecycle.RecordLifecycle.AllowedFor(verified.Header.RecordStatus) : [], Lifecycle.RecordLifecycle.IsContentEditable(verified.Header.RecordStatus)),
            verified.Definition.VersionBehavior,
            verified.LayoutPurpose.ToString(),
            verified.CreatedFormVersionNumber,
            verified.EditLayoutVersion?.FormVersionId,
            verified.EditLayoutVersion?.VersionNumber,
            // C10 WP8-B (advisory for the UI): documents the share recipient may replace; the Authority decides at Prepare and Commit.
            verified.IsComplete || !Lifecycle.RecordLifecycle.IsContentEditable(verified.Header.RecordStatus) ? null : verified.Verification.ReplaceableItems?.Select(i => i.ItemId).ToList(),
            localized.GetValueOrDefault(verified.Definition.FormDefinitionId)?.SourceLanguage,
            localized.GetValueOrDefault(verified.Definition.FormDefinitionId)?.Translations);
    }

    /// <summary>
    /// Keeps field elements the caller may read, document collections with at least one authorized version, no child lists
    /// (a parent share never covers children, §4S.4), and drops sections left empty. Conditional rules are removed from every
    /// remaining element: a rule names fields (and comparison values) the viewer may not be allowed to see, and a partial
    /// projection never evaluates rules, so shipping them would only disclose layout structure. Dropdown dependencies are
    /// removed for the same reason (they name the parent field), and repeating sections are dropped entirely: their entries
    /// are not part of any share (C-17). FD-01: explicit column positions are removed as well, so the remaining elements
    /// reflow in source order and no empty cell can mark where an unauthorized field would have been.
    /// </summary>
    /// <summary>Phase C12: delegates to the FormRecords public port <see cref="Ports.AuthorizedRecordLayout"/> (the single implementation).</summary>
    public static FormLayout AuthorizedLayout(FormLayout layout, IReadOnlySet<Guid> authorizedFieldIds, IReadOnlySet<Guid> authorizedDocumentFieldIds) =>
        Ports.AuthorizedRecordLayout.Project(layout, authorizedFieldIds, authorizedDocumentFieldIds);
}
