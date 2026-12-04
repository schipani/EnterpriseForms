using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.SharedEdits;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormRecords;

namespace EnterpriseForms.Application.Features.FormRecords.UpdateFormRecord;

/// <summary>
/// Update: verified read of the accepted revision (Edit action) → candidate → prepare → stage → commit, with optimistic
/// concurrency by expected content revision (ETag). Owners build the full typed candidate (unchanged items keep identity
/// and are re-signed per the v1 policy). Share editors (Phase C5) build a verbatim copy of the verified snapshot with only
/// their edited items replaced and send that snapshot as proof; the Authority decides the share scope at prepare and again
/// at commit. A partial projection never runs the owner candidate builder (C5-F2: nothing outside the scope is decrypted).
/// </summary>
public sealed class UpdateFormRecordHandler(VerifiedRecordReader reader, IBusinessStore store, RecordCandidateStager stager, TimeProvider clock, Lifecycle.LifecycleTestingHooks testingHooks)
{
    /// <summary>Audit description of a share editor's committed change (Phase C5 collaboration history).</summary>
    /// <summary>
    /// The stored description of a shared edit. C14: new events also carry the <c>sharedEdit</c> metadata flag, which history reads
    /// first; this constant only classifies events recorded before the flag existed.
    /// </summary>
    public const string SharedEditAuditDescription = "shared fields changed by a person with shared edit access";

    public async Task<FormRecordResponse> HandleAsync(RequestContext context, Guid formRecordId, UpdateFormRecordRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Values is null || (request.Values.Count == 0 && (request.Groups is null || request.Groups.Count == 0)))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "at least one value or repeating-section change is required") { Reason = ErrorReason.Of("NO_CHANGES_SUBMITTED") };
        }

        // The current accepted content must verify before it is used as the base of a new candidate (no building on tampered rows).
        var verified = await reader.ReadAsync(context, formRecordId, ProtectedAction.Edit, cancellationToken).ConfigureAwait(false);

        // Phase C6 M1: a Submitted or Archived record rejects ordinary content edits, for owners and shared contributors alike
        // (decided on the Authority-verified signed header, not on the unsigned status projection).
        // The Authority enforces the same lock for contributors (AC-2); only the Testing-only hook may skip the business check, and only on that path.
        if (verified.IsComplete || !testingHooks.BypassContributorLifecycleLock)
        {
            Lifecycle.RecordLifecycle.RequireContentEditable(verified);
        }
        if (request.ExpectedContentRevision != verified.Head.CommittedContentRevision)
        {
            throw new BusinessException("CONTENT_REVISION_CONFLICT", 409, "expected_content_revision is stale");
        }

        // Phase C9 (D9-5): the values were prepared against an edit layout that is no longer current: reload, never revalidate silently.
        EditLayoutGuard.Require(verified, request.ExpectedLayoutVersionId);

        return verified.IsComplete
            ? await OwnerUpdateAsync(context, formRecordId, request, idempotencyKey, verified, cancellationToken).ConfigureAwait(false)
            : await SharedUpdateAsync(context, formRecordId, request, idempotencyKey, verified, cancellationToken).ConfigureAwait(false);
    }

    private async Task<FormRecordResponse> OwnerUpdateAsync(RequestContext context, Guid formRecordId, UpdateFormRecordRequest request, string idempotencyKey, VerifiedRecord verified, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var header = CandidateBuilder.CloneHeader(verified.Header);
        var currentValues = verified.AllRows.OfType<FieldValueRowBase>().ToList();
        var groupInput = new CandidateBuilder.GroupInput(verified.Groups, verified.AllRows.OfType<FormRecordGroupRevision>().ToList(), RecordGroupWrites.From(request.Groups));
        // Phase C14b (WP-0 §3.6): validated against the organization's effective availability; the commit is fenced on its head revisions.
        var availability = await reader.AvailabilityAsync(context, cancellationToken).ConfigureAwait(false);
        var applied = await CandidateBuilder.ApplyValuesDetailedAsync(currentValues, request.Values, verified.Layout, verified.Fields, verified.Options, null, context.OrganizationId, formRecordId, now, context.LocalUserId, verified.OptionsById, verified.Encryption, cancellationToken, groups: groupInput, availability: availability).ConfigureAwait(false);
        var candidateValues = applied.Rows;
        var rows = new List<ISignedContentRow>(candidateValues);
        rows.AddRange(applied.Occurrences);
        rows.AddRange(verified.AllRows.OfType<Domain.Features.Documents.FileAttachmentVersion>().Select(a => CandidateBuilder.CloneAttachment(a)));
        CandidateBuilder.EnsureWithinCeiling(rows.Count + 1);

        var accepted = await stager.StageAndCommitAsync(context, verified.Head, new RecordCandidateStager.CandidateInput(header, rows), idempotencyKey, cancellationToken, catalogFence: availability.RecordFence(verified.Layout, verified.Fields), intent: ContentOperationIntent.Edit).ConfigureAwait(false);
        await RecordAcceptedAsync(context, formRecordId, verified, accepted, now, request.Values.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), "owner",
            new { clearedByRule = applied.ClearedByRuleFieldKeys, groupChanges = RecordGroupWrites.AuditOf(applied.GroupChanges) }, cancellationToken).ConfigureAwait(false);

        var fieldsById = verified.FieldsById;
        var optionsById = verified.OptionsById;
        // E3-M2c OD-M2c-02a path D: every encrypted candidate row is a fresh seal of this operation (CandidateBuilder re-creates each
        // carried or edited value as a typed row and ProtectAsync seals it), also on an idempotent replay; no stored ciphertext is in
        // candidateValues. Self-sealed mode enforces that at run time.
        var decrypted = await Values.DecryptedFieldValues.DecryptSelfSealedAsync(verified.Encryption, candidateValues, cancellationToken).ConfigureAwait(false);
        return new FormRecordResponse(formRecordId, context.OrganizationId, header.FormDefinitionId, header.RecordStatus, accepted.CommittedContentRevision, accepted.CommittedOperationId, accepted.AuthorizationRevision, true,
            candidateValues.OrderBy(v => fieldsById[v.FieldDefinitionId].FieldKey, StringComparer.Ordinal).Select(v => new FieldValueResponse(v.FieldDefinitionId, fieldsById[v.FieldDefinitionId].FieldKey, v.FieldValueItemId, Values.FieldValueCodec.Format(v, optionsById, decrypted), fieldsById[v.FieldDefinitionId].FieldDataType, ApplicationEncrypted: v is FieldEncryptedValue, FormRecordGroupId: v.FormRecordGroupId)).ToList(),
            "Committed(" + accepted.ArchiveState + ")",
            RecordGroupProjection.Build(verified.Groups, verified.Layout, applied.Occurrences));
    }

    private async Task<FormRecordResponse> SharedUpdateAsync(RequestContext context, Guid formRecordId, UpdateFormRecordRequest request, string idempotencyKey, VerifiedRecord verified, CancellationToken cancellationToken)
    {
        // D10: the Authority's switch, reported by the verification; checked before any candidate is built or anything decrypted.
        if (!verified.Verification.ContributorWritesEnabled)
        {
            throw new BusinessException("CONTRIBUTOR_WRITES_DISABLED", 403, "changing shared fields is not enabled");
        }

        var now = clock.GetUtcNow();
        var availability = await reader.AvailabilityAsync(context, cancellationToken).ConfigureAwait(false);
        var built = await SharedFieldWriteBuilder.BuildAsync(verified, request.Values, request.Groups, context.OrganizationId, formRecordId, now, context.LocalUserId, cancellationToken, availability).ConfigureAwait(false);
        AcceptedContentRevision accepted;
        try
        {
            accepted = await stager.StageAndCommitAsync(context, verified.Head, new RecordCandidateStager.CandidateInput(built.Header, built.Rows), idempotencyKey, cancellationToken,
                currentItems: verified.ObservedItems, preserveSchemaVersions: true, catalogFence: availability.RecordFence(verified.Layout, verified.Fields), intent: ContentOperationIntent.Edit).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == "CONTRIBUTOR_WRITES_DISABLED")
        {
            throw new BusinessException("CONTRIBUTOR_WRITES_DISABLED", 403, "changing shared fields is not enabled");
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == "RECORD_NOT_EDITABLE")
        {
            // AC-2: the Authority's own lifecycle lock (signed status of the accepted header).
            throw new BusinessException("RECORD_NOT_EDITABLE", 409, "the Authorization Authority refused the change: this record is submitted or archived and cannot be changed");
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode is 403 or 422 && ex.ErrorCode is "FORBIDDEN" or "INVALID_COMMAND")
        {
            // The Authority's scope decision is final; its reason codes stay in the Authority journal and logs, not in the response.
            throw new BusinessException("CHANGE_NOT_PERMITTED", 403, "this change is not permitted with your access");
        }

        await RecordAcceptedAsync(context, formRecordId, verified, accepted, now, built.EditedFieldKeys.OrderBy(k => k, StringComparer.Ordinal).ToList(), "share", null, cancellationToken).ConfigureAwait(false);

        // Release only what the editor may read: the readable items of the new revision (unchanged copies + edited rows).
        var fieldsById = verified.FieldsById;
        var readableItems = SharedFieldWriteBuilder.ReadableRows(verified).Select(r => r.FieldValueItemId).ToHashSet();
        var released = built.Rows.OfType<FieldValueRowBase>().Where(v => v.FormRecordGroupId is null && readableItems.Contains(v.FieldValueItemId) && fieldsById.ContainsKey(v.FieldDefinitionId)).ToList();
        var releasedDecrypted = await DecryptSharedResponseAsync(verified.Encryption, released, built.EditedRows, cancellationToken).ConfigureAwait(false);
        return new FormRecordResponse(formRecordId, context.OrganizationId, built.Header.FormDefinitionId, "(partial)", accepted.CommittedContentRevision, accepted.CommittedOperationId, accepted.AuthorizationRevision, false,
            released.OrderBy(v => fieldsById[v.FieldDefinitionId].FieldKey, StringComparer.Ordinal).Select(v => new FieldValueResponse(v.FieldDefinitionId, fieldsById[v.FieldDefinitionId].FieldKey, v.FieldValueItemId, Values.FieldValueCodec.Format(v, verified.OptionsById, releasedDecrypted), fieldsById[v.FieldDefinitionId].FieldDataType, ApplicationEncrypted: v is FieldEncryptedValue)).ToList(),
            "Committed(" + accepted.ArchiveState + ")",
            []);
    }

    /// <summary>
    /// E3-M2c OD-M2c-02a path E: the released rows of a shared-edit response (first answer and idempotent replay alike) mix two
    /// provenances. The builder's <paramref name="editedRows"/> are this request's fresh seals (self-sealed mode); every other
    /// released row is a byte-identical copy of a row of the Authority-verified snapshot, i.e. stored ciphertext (verified mode).
    /// The split is by reference to the builder's own list, never by inspecting a row, and the self-sealed step itself refuses any
    /// row this process did not freshly seal.
    /// </summary>
    public static async Task<Values.DecryptedFieldValues> DecryptSharedResponseAsync(Encryption.IFieldEncryptionService encryption, IReadOnlyList<FieldValueRowBase> released, IReadOnlyList<FieldValueRowBase> editedRows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(released);
        ArgumentNullException.ThrowIfNull(editedRows);
        var freshlySealed = new HashSet<FieldValueRowBase>(editedRows, ReferenceEqualityComparer.Instance);
        return Values.DecryptedFieldValues.Combine(
            await Values.DecryptedFieldValues.DecryptAsync(encryption, released.Where(v => !freshlySealed.Contains(v)), cancellationToken).ConfigureAwait(false),
            await Values.DecryptedFieldValues.DecryptSelfSealedAsync(encryption, released.Where(freshlySealed.Contains), cancellationToken).ConfigureAwait(false));
    }

    private async Task RecordAcceptedAsync(RequestContext context, Guid formRecordId, VerifiedRecord verified, AcceptedContentRevision accepted, DateTimeOffset now, IReadOnlyList<string> changedFieldKeys, string editBasis, object? extra, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var record = await scope.FindFormRecordAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        if (record is not null && accepted.CommittedOperationId is not null && await scope.ProjectAcceptedHeadAsync(context.OrganizationId, formRecordId, accepted.CommittedContentRevision, accepted.CommittedOperationId, cancellationToken).ConfigureAwait(false))
        {
            record.ModifiedOn = now;
            record.ModifiedByUserId = context.LocalUserId;
            record.LastEditedFormVersionId = verified.LayoutVersion.FormVersionId;
        }

        // Shared edits are described distinctly so owners can see collaboration history (values and unshared fields are never logged).
        var description = editBasis == "share" ? SharedEditAuditDescription : "record content revision committed";
        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.RecordUpdated, description, formRecordId, verified.Definition.FormDefinitionId,
            metadata: new { contentRevision = accepted.CommittedContentRevision, changedFieldKeys, complete = verified.IsComplete, editBasis, sharedEdit = editBasis == "share", detail = extra });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
