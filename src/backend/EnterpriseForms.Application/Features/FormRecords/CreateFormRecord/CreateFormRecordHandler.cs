using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.RelatedForms;

namespace EnterpriseForms.Application.Features.FormRecords.CreateFormRecord;

/// <summary>
/// Create: authority RegisterRecord (owner = creator or an eligible team; or a child of a parent the actor owns) →
/// Effective → typed, validated candidate v1 → staged → committed head. Local projections (record, link, audit) are
/// written only after the authority command is Effective.
/// <para>
/// F-C7-01 (C-65): the idempotency key identifies one creation. The record id is derived from it, the request's
/// fingerprint is recorded before anything else, and a retry with the same request completes whatever the earlier
/// attempt left: an accepted head is answered from a verified read; a staged candidate is committed as staged (the
/// Authority checks it against what it signed); a candidate that was prepared but never staged is superseded by a fresh
/// operation (the abandoned one expires at the Authority). A different request with the same key is a conflict. Nothing
/// is deleted or repaired from business-database data, and only one content revision can be accepted for the creation.
/// </para>
/// </summary>
public sealed class CreateFormRecordHandler(IBusinessStore store, IAuthorizationAuthorityClient authority, AuthorityCommandAwaiter awaiter, RecordCandidateStager stager, TimeProvider clock, Encryption.IFieldEncryptionService encryption, Projection.VerifiedRecordReader reader, IWriteFaultInjector faults, IOperationTimingSink timing)
{
    public Task<FormRecordResponse> HandleAsync(RequestContext context, Guid formDefinitionId, CreateFormRecordRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        HandleAsync(context, formDefinitionId, request, idempotencyKey, null, cancellationToken);

    /// <summary>
    /// C17 re-review 2 N-6: a migration import's record names its job and source package record in the registration command, so the
    /// Authority can later tie an owner transfer of the migration to exactly this imported counterpart. Never set from a request body.
    /// </summary>
    public Task<FormRecordResponse> HandleAsync(RequestContext context, Guid formDefinitionId, CreateFormRecordRequest request, string idempotencyKey, MigrationRecordProvenance? migration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CreateAsync(context, formDefinitionId, request.Values, request.Groups, request.OwnerTeamId, null, idempotencyKey, null, cancellationToken, migration);
    }

    /// <summary>Child record creation (B-04): the parent must be owned by the actor; the relationship definition binds the child form.</summary>
    public async Task<FormRecordResponse> CreateChildAsync(RequestContext context, Guid parentFormRecordId, CreateChildRecordRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var (relationship, sortOrder) = await RequireChildPlacementAsync(context, parentFormRecordId, request.FormRelationshipDefinitionId, cancellationToken).ConfigureAwait(false);
        return await CreateAsync(context, relationship.ChildFormDefinitionId, request.Values, request.Groups, null, (parentFormRecordId, relationship, sortOrder), idempotencyKey, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Phase C13 WP3 (WP-0 §3.6, OD-C13-3 A, OD-C13-4 B): the content commit of one import item, through this create path. The item was
    /// registered by the import's <c>RegisterImportedRecords</c> batch (the Authority applied the unchanged RegisterRecord rules and bound the
    /// approved derived record id), so no RegisterRecord command is submitted here; everything else is the interactive creation: the
    /// expected form version must still be the current one (<c>IMPORT_FORM_VERSION_CHANGED</c>), the values are validated and sealed under the
    /// field's current policy, the request fingerprint is bound to the idempotency key, a child needs a verified Edit read of its committed,
    /// editable parent, and the first content revision is committed once (the Authority guard refuses it unless the import is live and the
    /// actor is the importer). Audit events carry the allowlisted <c>importJobId</c>.
    /// </summary>
    public async Task<FormRecordResponse> CreateImportedAsync(RequestContext context, ImportedRecordCreation creation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(creation);
        ArgumentException.ThrowIfNullOrWhiteSpace(creation.IdempotencyKey);
        (Guid ParentId, FormRelationshipDefinition Relationship, int SortOrder)? child = null;
        if (creation.ParentFormRecordId is { } parentId)
        {
            var (relationship, sortOrder) = await RequireChildPlacementAsync(context, parentId, creation.FormRelationshipDefinitionId ?? Guid.Empty, cancellationToken).ConfigureAwait(false);
            if (relationship.ChildFormDefinitionId != creation.FormDefinitionId)
            {
                throw new BusinessException("INVALID_REQUEST", 422, "relationship does not apply to this child form") { Reason = ErrorReason.Of("RELATIONSHIP_NOT_FOR_CHILD_FORM") };
            }

            child = (parentId, relationship, sortOrder);
        }

        return await CreateAsync(context, creation.FormDefinitionId, creation.Values, creation.Groups, child is null ? creation.OwnerTeamId : null, child, creation.IdempotencyKey, creation, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(FormRelationshipDefinition Relationship, int SortOrder)> RequireChildPlacementAsync(RequestContext context, Guid parentFormRecordId, Guid formRelationshipDefinitionId, CancellationToken cancellationToken)
    {
        FormRelationshipDefinition relationship;
        Domain.Features.FormRecords.FormRecord parent;
        int existingCount;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            relationship = await scope.FindRelationshipDefinitionAsync(context.OrganizationId, formRelationshipDefinitionId, cancellationToken).ConfigureAwait(false)
                           ?? throw new BusinessException("NOT_FOUND", 404, "relationship definition not found");
            parent = await scope.FindFormRecordAsync(context.OrganizationId, parentFormRecordId, cancellationToken).ConfigureAwait(false)
                     ?? throw new BusinessException("NOT_FOUND", 404, "parent record not found");
            existingCount = (await scope.GetActiveChildLinksAsync(parentFormRecordId, relationship.FormRelationshipDefinitionId, cancellationToken).ConfigureAwait(false)).Count;
        }

        if (relationship.LifecycleStatus != "Active" || relationship.ParentFormDefinitionId != parent.FormDefinitionId)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "relationship does not apply to this parent record") { Reason = ErrorReason.Of("RELATIONSHIP_NOT_FOR_PARENT_RECORD") };
        }

        if (existingCount >= relationship.MaximumChildCount)
        {
            throw new BusinessException("RELATIONSHIP_CAPACITY_EXCEEDED", 409, $"this list allows at most {relationship.MaximumChildCount} items");
        }

        // The authority is the only judge of parent ownership; the local parent row is used for form/relationship binding only.
        var parentEdit = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, parentFormRecordId), ProtectedAction.Edit), cancellationToken).ConfigureAwait(false);
        if (!parentEdit.Allowed)
        {
            RecordChallengeDenial.ThrowIfChallengeRequired(parentEdit); // Phase C15: the parent is locked for this session
            throw new BusinessException("NOT_FOUND", 404, "parent record not found");
        }

        // Phase C6 M1: child items are part of the parent's content, so a Submitted or Archived parent is locked (OD-02).
        Lifecycle.RecordLifecycle.RequireContentEditable(await reader.ReadAsync(context, parentFormRecordId, ProtectedAction.Edit, cancellationToken).ConfigureAwait(false));
        return (relationship, existingCount + 1);
    }

    private async Task<FormRecordResponse> CreateAsync(RequestContext context, Guid formDefinitionId, IReadOnlyDictionary<string, string> values, IReadOnlyList<RecordGroupValuesRequest>? groupValues, Guid? ownerTeamId, (Guid ParentId, FormRelationshipDefinition Relationship, int SortOrder)? child, string idempotencyKey, ImportedRecordCreation? import, CancellationToken cancellationToken, MigrationRecordProvenance? migration = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(values);

        // C-137 (R-37): phase durations for the optional diagnostics sink (the no-op sink measures nothing).
        var timer = new OperationPhaseTimer(timing);
        var outcome = "Created";
        try
        {
            return await CreateCoreAsync(context, formDefinitionId, values, groupValues, ownerTeamId, child, idempotencyKey, import, timer, cancellationToken, migration).ConfigureAwait(false);
        }
        catch (BusinessException ex)
        {
            outcome = ex.ErrorCode;
            throw;
        }
        catch (AuthorityClientException ex)
        {
            outcome = ex.ErrorCode;
            throw;
        }
        catch (PendingCommandException)
        {
            outcome = "COMMAND_PENDING";
            throw;
        }
        catch (Exception ex)
        {
            outcome = ex.GetType().Name;
            throw;
        }
        finally
        {
            timer.Complete(import is not null ? "CreateImportedRecord" : child is null ? "CreateRecord" : "CreateChildRecord", context.OrganizationId, outcome);
        }
    }

    private async Task<FormRecordResponse> CreateCoreAsync(RequestContext context, Guid formDefinitionId, IReadOnlyDictionary<string, string> values, IReadOnlyList<RecordGroupValuesRequest>? groupValues, Guid? ownerTeamId, (Guid ParentId, FormRelationshipDefinition Relationship, int SortOrder)? child, string idempotencyKey, ImportedRecordCreation? import, OperationPhaseTimer timer, CancellationToken cancellationToken, MigrationRecordProvenance? migration = null)
    {

        Domain.Features.FormDefinitions.FormDefinition definition;
        Domain.Features.FormDefinitions.FormVersion version;
        List<Domain.Features.FormDefinitions.FieldDefinition> fields;
        List<Domain.Features.FormDefinitions.FieldOption> options;
        List<Domain.Features.FormDefinitions.GroupDefinition> groups;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            definition = await scope.FindFormDefinitionAsync(context.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false)
                         ?? throw new BusinessException("NOT_FOUND", 404, "form definition not found");
            FormArchival.ThrowIfArchived(definition);
            if (definition.CurrentFormVersionId is null || definition.LifecycleStatus != "Active")
            {
                throw new BusinessException("FORM_NOT_PUBLISHED", 422, "the form has no published version");
            }

            version = await scope.FindFormVersionAsync(definition.CurrentFormVersionId.Value, cancellationToken).ConfigureAwait(false)
                      ?? throw new BusinessException("FORM_NOT_PUBLISHED", 422, "published version missing");
            if (import is not null && version.FormVersionId != import.ExpectedFormVersionId)
            {
                // Phase C13 (WP-0 §3.6 "Expected form version"): the import approved another version; nothing is written.
                throw new BusinessException("IMPORT_FORM_VERSION_CHANGED", 409, "the form was published again since the import was approved");
            }
            fields = await scope.GetFieldDefinitionsAsync(formDefinitionId, cancellationToken).ConfigureAwait(false);
            options = await scope.GetFieldOptionsAsync(formDefinitionId, cancellationToken).ConfigureAwait(false);
            groups = await scope.GetGroupDefinitionsAsync(formDefinitionId, cancellationToken).ConfigureAwait(false);
        }

        timer.Mark("load_form");
        var layout = FormLayoutCodec.Parse(version.LayoutJson);
        var now = clock.GetUtcNow();
        var formRecordId = CreateFormDefinitionHandler.DeterministicId(idempotencyKey, "record");
        // Validate before any authority command so a bad request never registers a phantom resource. Phase C14b (WP-0 §3.6): against the
        // organization's effective option availability (also for a related child record and an import); the content commit is fenced on it.
        var availability = await reader.AvailabilityAsync(context, cancellationToken).ConfigureAwait(false);
        var catalogFence = availability.RecordFence(layout, fields);
        if (import?.InterpretationTimeZoneId is { } interpretationZone)
        {
            // Stage B fix (WP-0 §3.7.3 fence set: TIME_ZONE for import execution): an imported record's values were interpreted in the
            // import's zone, so its content commit is also fenced on TIME_ZONE, and the zone is re-checked against that same verified state
            // (a zone disabled after the step's registration never commits; the step pauses or the item becomes a data error).
            availability.RequireCurrent(Domain.Features.Organizations.CatalogTypeKeys.TimeZone);
            if (!availability.IsTimeZoneEnabled(interpretationZone))
            {
                throw new BusinessException(OptionUnavailableException.Code, 422, "the import time zone is disabled by your organization; choose an enabled time zone")
                {
                    Reason = ErrorReason.Of("DISABLED_BY_ORGANIZATION"),
                    FieldKeys = ["presets.timeZone"],
                };
            }

            catalogFence = availability.Fence([.. OptionAvailability.RecordFenceHeads(layout, fields), Domain.Features.Organizations.CatalogTypeKeys.TimeZone]);
        }
        var applied = await CandidateBuilder.ApplyValuesDetailedAsync([], values, layout, fields, options, null, context.OrganizationId, formRecordId, now, context.LocalUserId, options.ToDictionary(o => o.FieldOptionId), encryption, cancellationToken, creating: true,
            groups: new CandidateBuilder.GroupInput(groups, [], RecordGroupWrites.From(groupValues)), availability: availability).ConfigureAwait(false);
        var candidateValues = applied.Rows;
        CandidateBuilder.EnsureWithinCeiling(candidateValues.Count + applied.Occurrences.Count + 1);
        timer.Mark("validate");

        if (child is null)
        {
            var createDecision = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormDefinition, formDefinitionId), ProtectedAction.CreateRecord), cancellationToken).ConfigureAwait(false);
            if (!createDecision.Allowed)
            {
                FormArchival.ThrowIfArchived(createDecision); // C16: the Authority's registry says archived (a business row may lag)
                throw new BusinessException("FORBIDDEN", 403, "not permitted to create records for this form");
            }
        }

        timer.Mark("permission_create");
        var canonicalRequest = CreationRequestFingerprint.Canonicalize(new CreationRequestFingerprint.Request(context.IssuerUri, context.SubjectIdentifier, formDefinitionId, ownerTeamId, child?.ParentId, child?.Relationship.FormRelationshipDefinitionId, values, groupValues));
        await RequireSameRequestAsync(context, formRecordId, canonicalRequest, now, cancellationToken).ConfigureAwait(false);
        timer.Mark("request_fingerprint");

        Guid commandId;
        long commandRevision;
        if (import is not null)
        {
            // Registered by the import's RegisterImportedRecords batch (the Authority bound this derived id to the approved item).
            commandId = import.RegistrationCommandId;
            commandRevision = import.RegistrationAuthorizationRevision;
        }
        else
        {
            var revisionDecision = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.ManageOrganization), cancellationToken).ConfigureAwait(false);
            timer.Mark("permission_revision");
            var payload = JsonSerializer.SerializeToElement(new
            {
                form_record_id = formRecordId,
                form_definition_id = formDefinitionId,
                owner_team_id = ownerTeamId,
                parent_form_record_id = child?.ParentId,
                form_relationship_definition_id = child?.Relationship.FormRelationshipDefinitionId,
                migration_import_job_id = migration?.MigrationImportJobId,
                migration_source_form_record_id = migration?.SourceFormRecordId,
            });
            // Equivalent to AuthorityCommandAwaiter.SubmitAndAwaitAsync, split so the submit and the Effective wait are timed apart.
            var submitted = await awaiter.Authority.SubmitSecurityCommandAsync(context.ToDelegatedUser(), new SecurityCommandRequest(
                context.OrganizationId, SecurityCommandKind.RegisterRecord, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), revisionDecision.AuthorizationRevision, payload, child is null ? "create record" : "create child record"),
                "record:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
            timer.Mark("command_submit");
            var command = await awaiter.AwaitAsync(context.ToDelegatedUser(), submitted, cancellationToken, onPoll: timer.Poll).ConfigureAwait(false);
            timer.Mark("command_effective_wait");
            if (command.CommandStatus != SecurityCommandStatus.Effective)
            {
                throw new PendingCommandException(new CommandOutcome(command.CommandId, command.CommandStatus.ToString(), command.AuthorizationRevision, false));
            }

            commandId = command.CommandId;
            commandRevision = command.AuthorizationRevision;
        }

        faults.Checkpoint(WriteFaultCheckpoints.RecordRegistered);

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await scope.FindFormRecordAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false) is null)
            {
                scope.AddFormRecord(new FormRecord
                {
                    FormRecordId = formRecordId,
                    TenantId = context.OrganizationId,
                    FormDefinitionId = formDefinitionId,
                    CreatedFormVersionId = version.FormVersionId,
                    RecordStatus = "Draft",
                    CreatedByUserId = context.LocalUserId,
                    OwnerUserId = child is null && ownerTeamId is null ? context.LocalUserId : null,
                    OwnerTeamId = child is null ? ownerTeamId : null,
                    CreatedOn = now,
                    ModifiedOn = now,
                    ModifiedByUserId = context.LocalUserId,
                    RecordRevision = 1,
                    AuthorityCommandId = commandId,
                    ParentFormRecordId = child?.ParentId,
                    FormRelationshipDefinitionId = child?.Relationship.FormRelationshipDefinitionId,
                });
                if (child is { } c)
                {
                    scope.AddChildLink(new FormRecordRelationship
                    {
                        FormRecordRelationshipId = Guid.CreateVersion7(),
                        TenantId = context.OrganizationId,
                        FormRelationshipDefinitionId = c.Relationship.FormRelationshipDefinitionId,
                        ParentFormRecordId = c.ParentId,
                        ChildFormRecordId = formRecordId,
                        ListSortOrder = c.SortOrder,
                        LinkLifecycleState = "Active",
                        AuthorityCommandId = commandId,
                        LinkCreatedOn = now,
                        LinkCreatedByUserId = context.LocalUserId,
                    });
                    AuditRecorder.Record(scope, context, clock, AuditCategories.Relationship, AuditActions.ChildRecordLinked, "child record created and linked", formRecordId, formDefinitionId, targetEntityType: "form_record", targetEntityId: c.ParentId, metadata: new { relationship = c.Relationship.RelationshipDefinitionKey, commandId, importJobId = import?.ImportJobId });
                }

                AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.RecordCreated, "record registered with the authority", formRecordId, formDefinitionId, metadata: new { commandId, authorizationRevision = commandRevision, groupChanges = RecordGroupWrites.AuditOf(applied.GroupChanges), importJobId = import?.ImportJobId });
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        timer.Mark("business_row");
        faults.Checkpoint(WriteFaultCheckpoints.RecordProjected);
        var head = await authority.GetCommittedContentRevisionAsync(context.ToDelegatedUser(), context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        timer.Mark("content_head");
        if (head.CommittedContentRevision > 1)
        {
            // A retry of a creation that was accepted and edited since: the current verified record, never a new version.
            return await CompletedAsync(context, formRecordId, cancellationToken).ConfigureAwait(false);
        }

        var header = new FormRecordRevision
        {
            FormRecordRevisionId = Guid.CreateVersion7(),
            TenantId = context.OrganizationId,
            FormRecordId = formRecordId,
            FormDefinitionId = formDefinitionId,
            CreatedFormVersionId = version.FormVersionId,
            CreatedByUserId = context.LocalUserId,
            RecordStatus = "Draft",
            SubmittedOn = null,
            ParentFormRecordId = child?.ParentId,
            FormRelationshipDefinitionId = child?.Relationship.FormRelationshipDefinitionId,
            RelationshipSortOrder = child?.SortOrder,
        };

        AcceptedContentRevision accepted;
        if (head.CommittedContentRevision == 1)
        {
            // This creation was already accepted (only the creation writes revision 1, and the fingerprint proved this is
            // the same request): replay its outcome — the request's values with the Authority's head — like the first answer.
            accepted = head;
        }
        else
        {
            accepted = await CommitInitialContentAsync(context, head, new RecordCandidateStager.CandidateInput(header, candidateValues.Cast<ISignedContentRow>().Concat(applied.Occurrences).ToList()), idempotencyKey, catalogFence, cancellationToken).ConfigureAwait(false)
                       ?? await authority.GetCommittedContentRevisionAsync(context.ToDelegatedUser(), context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false); // another attempt of this request won
            if (accepted.CommittedContentRevision > 1)
            {
                return await CompletedAsync(context, formRecordId, cancellationToken).ConfigureAwait(false);
            }

            faults.Checkpoint(WriteFaultCheckpoints.ContentCommitted);
        }

        timer.Mark("content_commit");
        if (accepted.CommittedOperationId is { } acceptedOperation)
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            await scope.ProjectAcceptedHeadAsync(context.OrganizationId, formRecordId, accepted.CommittedContentRevision, acceptedOperation, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        timer.Mark("head_projection");

        var fieldsById = fields.ToDictionary(f => f.FieldDefinitionId);
        var optionsById = options.ToDictionary(o => o.FieldOptionId);
        // E3-M2c OD-M2c-02a path C: candidateValues are always this request's own fresh seals (ApplyValuesDetailedAsync with no current
        // rows, then ProtectAsync), on the first attempt and on every retry or replay; committed or staged rows of an earlier attempt are
        // never formatted here (a head past revision 1 returns the verified read above). Self-sealed mode enforces that at run time.
        var decrypted = await Values.DecryptedFieldValues.DecryptSelfSealedAsync(encryption, candidateValues, cancellationToken).ConfigureAwait(false);
        return new FormRecordResponse(formRecordId, context.OrganizationId, formDefinitionId, header.RecordStatus, accepted.CommittedContentRevision, accepted.CommittedOperationId, accepted.AuthorizationRevision, true,
            candidateValues.OrderBy(v => fieldsById[v.FieldDefinitionId].FieldKey, StringComparer.Ordinal).Select(v => new FieldValueResponse(v.FieldDefinitionId, fieldsById[v.FieldDefinitionId].FieldKey, v.FieldValueItemId, FieldValueCodec.Format(v, optionsById, decrypted), fieldsById[v.FieldDefinitionId].FieldDataType, ApplicationEncrypted: v is FieldEncryptedValue, FormRecordGroupId: v.FormRecordGroupId)).ToList(),
            "Committed(" + accepted.ArchiveState + ")",
            Projection.RecordGroupProjection.Build(groups, layout, applied.Occurrences));
    }

    /// <summary>Records the first attempt's fingerprint, or proves that this request is the same one (fixed-time MAC compare).</summary>
    private async Task RequireSameRequestAsync(RequestContext context, Guid formRecordId, byte[] canonicalRequest, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var existing = await scope.FindCreationAttemptAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            var attempt = await CreationRequestFingerprint.CreateAsync(encryption, context.OrganizationId, formRecordId, context.LocalUserId, now, canonicalRequest, cancellationToken).ConfigureAwait(false);
            if (await scope.TryAddCreationAttemptAsync(attempt, cancellationToken).ConfigureAwait(false))
            {
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            existing = await scope.FindCreationAttemptAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false); // an identical request raced this one
        }

        if (existing is null || !await CreationRequestFingerprint.MatchesAsync(encryption, existing, canonicalRequest, cancellationToken).ConfigureAwait(false))
        {
            throw new BusinessException("IDEMPOTENCY_CONFLICT", 409, "this idempotency key was already used for a different record-creation request");
        }
    }

    /// <summary>
    /// Commits the creation's first content revision exactly once. Returns null when another attempt of the same request
    /// was accepted first (the head moved past revision 0). Integrity failures propagate: staged rows that do not match
    /// what the Authority signed are never replaced silently.
    /// </summary>
    private async Task<AcceptedContentRevision?> CommitInitialContentAsync(RequestContext context, AcceptedContentRevision head, RecordCandidateStager.CandidateInput candidate, string idempotencyKey, IReadOnlyList<CatalogPolicyFenceEntry> catalogFence, CancellationToken cancellationToken)
    {
        var formRecordId = candidate.Header.FormRecordId;
        var operationId = RecordCandidateStager.DeriveOperationId(context.OrganizationId, formRecordId, idempotencyKey);

        // 1. An earlier attempt staged its signed candidate: commit exactly those rows (the Authority verifies them).
        var staged = await stager.ReadStagedAsync(formRecordId, operationId, cancellationToken).ConfigureAwait(false);
        if (staged.Header is not null)
        {
            try
            {
                return await RecordCandidateStager.CatalogFenced(() => authority.CommitContentChangeAsync(context.ToDelegatedUser(), operationId, new CommitContentChangeRequest(context.OrganizationId, formRecordId, staged.Items), cancellationToken), abandonOnPolicyChanged: true).ConfigureAwait(false);
            }
            catch (RecordCandidateStager.CatalogFenceAbandonedException)
            {
                // Phase C14b (OD-C14b-4 A): the earlier attempt was validated against a catalogue head that has since advanced; the Authority
                // refused (and aborted) it. This request validated again against the current state above, so its own operation follows.
            }
            catch (AuthorityClientException ex) when (IsAbandonedOperation(ex.ErrorCode))
            {
                // The earlier operation expired, was aborted, or was prepared under other content acceptance rules (E3-M2b-1
                // CARV: the Authority aborts it): it can never be accepted; a fresh one follows.
            }
            catch (AuthorityClientException ex) when (ex.ErrorCode == "CONTENT_REVISION_CONFLICT")
            {
                return null;
            }
        }

        // 2. The creation's own operation (prepare is idempotent per key) — the normal first-attempt path.
        try
        {
            return await stager.StageAndCommitAsync(context, head, candidate, idempotencyKey, cancellationToken, catalogFence: catalogFence).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (IsUnusableOperationKey(ex.ErrorCode))
        {
            // An earlier attempt prepared a different (never staged, or expired) candidate under this key, or (E3-M2b-1 CARV) the
            // operation under this key was prepared under other content acceptance rules and is never handed back for commit.
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == "CONTENT_REVISION_CONFLICT")
        {
            return null;
        }

        // 3. A fresh operation for this retry; the abandoned prepared one expires at the Authority and can never commit
        //    afterwards, because the head compare-and-swap admits only one first revision.
        var retryKey = "content-retry:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(idempotencyKey))).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ":" + Guid.CreateVersion7().ToString("N");
        try
        {
            return await stager.StageAndCommitAsync(context, head, candidate, retryKey, cancellationToken, catalogFence: catalogFence).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == "CONTENT_REVISION_CONFLICT")
        {
            return null;
        }
    }

    /// <summary>
    /// Step 1 of <see cref="CommitInitialContentAsync"/>: Authority refusals meaning the staged operation can never be accepted, so a
    /// fresh operation follows. E3-M2b-1 adds OPERATION_RULES_OUTDATED (the Authority aborted an operation that crosses content
    /// acceptance rule versions).
    /// </summary>
    public static bool IsAbandonedOperation(string errorCode) => errorCode is "OPERATION_EXPIRED" or "OPERATION_STATE_INVALID" or "OPERATION_RULES_OUTDATED";

    /// <summary>
    /// Step 2: refusals meaning the creation's own idempotency key cannot produce an acceptable operation, so step 3 uses a fresh
    /// retry key. E3-M2b-1 adds OPERATION_RULES_OUTDATED (a Prepare replay of an operation prepared under other rules).
    /// </summary>
    public static bool IsUnusableOperationKey(string errorCode) => errorCode is "IDEMPOTENCY_CONFLICT" or "OPERATION_RULES_OUTDATED";

    /// <summary>The accepted record, read back and verified (a completed earlier attempt of this request).</summary>
    private async Task<FormRecordResponse> CompletedAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken)
    {
        var verified = await reader.ReadAsync(context, formRecordId, ProtectedAction.Read, cancellationToken).ConfigureAwait(false);
        if (verified.Head.CommittedOperationId is { } operation)
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            await scope.ProjectAcceptedHeadAsync(context.OrganizationId, formRecordId, verified.Head.CommittedContentRevision, operation, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return new FormRecordResponse(formRecordId, context.OrganizationId, verified.Header.FormDefinitionId, verified.Header.RecordStatus, verified.Head.CommittedContentRevision, verified.Head.CommittedOperationId, verified.Head.AuthorizationRevision, verified.IsComplete,
            await verified.ToValueResponsesAsync(cancellationToken).ConfigureAwait(false), "Committed(" + verified.Head.ArchiveState + ")", Projection.RecordGroupProjection.Build(verified.Groups, verified.Layout, verified.Occurrences));
    }
}

/// <summary>
/// Phase C13 WP3: one import item's creation through <see cref="CreateFormRecordHandler.CreateImportedAsync"/>. The record id is
/// <c>DeterministicId(IdempotencyKey, "record")</c>, the approved derived id the Authority registered under <see cref="RegistrationCommandId"/>.
/// </summary>
public sealed record ImportedRecordCreation(
    Guid ImportJobId,
    Guid FormDefinitionId,
    Guid ExpectedFormVersionId,
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyList<RecordGroupValuesRequest>? Groups,
    Guid? OwnerTeamId,
    Guid? ParentFormRecordId,
    Guid? FormRelationshipDefinitionId,
    Guid RegistrationCommandId,
    long RegistrationAuthorizationRevision,
    string IdempotencyKey,
    string? InterpretationTimeZoneId = null);

/// <summary>C17 re-review 2 N-6: the migration import job and the package record a migrated record comes from (registration provenance).</summary>
public sealed record MigrationRecordProvenance(Guid MigrationImportJobId, Guid SourceFormRecordId);
