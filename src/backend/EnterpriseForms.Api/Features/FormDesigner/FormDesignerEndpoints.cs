using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Features.FormDefinitions.FormAccess;
using EnterpriseForms.Application.Features.FormDesigner;
using EnterpriseForms.Application.Features.FormDesigner.OptionLists;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.FormDesigner;

/// <summary>Designer and catalog routes (PG-012/013/027–033/038/039). Every write requires the authority design permission.</summary>
public static class FormDesignerEndpoints
{
    public const string OwnerName = "FormDesigner";

    public static IEndpointRouteBuilder MapFormDesignerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiVersions.V1Prefix + "/form-definitions").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        group.MapGet("/", static async Task<Ok<IReadOnlyList<FormDefinitionSummaryResponse>>> (bool? includeArchived, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ListAsync(BusinessAuthentication.RequireContext(http), cancellationToken, includeArchived ?? false).ConfigureAwait(false)))
            .WithName("ListFormDefinitions")
            .WithSummary("Forms the caller may design or use (authority-filtered; no other forms are disclosed). Phase C16: archived forms are omitted unless includeArchived=true, and then listed only to callers with the design permission (lifecycleStatus Archived).");

        group.MapPost("/{formDefinitionId:guid}/archive", static async Task<Ok<FormDefinitionDetailResponse>> (Guid formDefinitionId, ChangeFormArchiveStateRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ArchiveAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false)))
            .WithName("ArchiveFormDefinition")
            .WithSummary("Phase C16: archives a form through the Authority's ArchiveFormDefinition command (step-up): no new records (create, child create, import answer 409 FORM_ARCHIVED); existing records stay readable, editable and shareable; versions and permissions are unchanged. Requires the Authority design permission on the form (404 otherwise) and the organization owner (403 FORBIDDEN otherwise); 409 FORM_DEFINITION_MODIFIED_CONCURRENTLY when expectedFormDefinitionRevision is stale; 422 for a change reason outside 3-500 characters; audited (FORM_ARCHIVED). Re-sending when already archived changes nothing.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{formDefinitionId:guid}/unarchive", static async Task<Ok<FormDefinitionDetailResponse>> (Guid formDefinitionId, ChangeFormArchiveStateRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.UnarchiveAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false)))
            .WithName("UnarchiveFormDefinition")
            .WithSummary("Phase C16: returns an archived form to use through the Authority's UnarchiveFormDefinition command (step-up). Same permissions, concurrency and reason rules as archive; audited (FORM_UNARCHIVED).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{formDefinitionId:guid}", static async Task<Ok<FormDefinitionDetailResponse>> (Guid formDefinitionId, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.GetAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, cancellationToken).ConfigureAwait(false)))
            .WithName("GetFormDefinition");

        group.MapPatch("/{formDefinitionId:guid}", static async Task<Ok<FormDefinitionDetailResponse>> (Guid formDefinitionId, RenameFormDefinitionRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.RenameAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("RenameFormDefinition")
            .WithSummary("Renames a form (display name only; no new version). Requires the Authority design permission on the form (404 otherwise); 409 FORM_DEFINITION_MODIFIED_CONCURRENTLY when expectedFormDefinitionRevision is stale; 422 for an empty, over-long or control-character name; audited (FORM_RENAMED).");

        group.MapGet("/{formDefinitionId:guid}/name-translations", static async Task<Ok<FormNameTranslationsResponse>> (Guid formDefinitionId, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.GetNameTranslationsAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.ETag = FormDesignerHandlers.NameTranslationsETag(response.NameTranslationsRevision);
                return TypedResults.Ok(response);
            })
            .WithName("GetFormNameTranslations")
            .WithSummary("Phase C14: the form-name translation map (name source language, source name and description, active per-language translations with source-changed flags). ETag \"{nameTranslationsRevision}\". Requires the Authority design permission on the form (404 otherwise).")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{formDefinitionId:guid}/name-translations", static async Task<Ok<FormNameTranslationsResponse>> (Guid formDefinitionId, ReplaceFormNameTranslationsRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.ReplaceNameTranslationsAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, http.Request.Headers.IfMatch.ToString(), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.ETag = FormDesignerHandlers.NameTranslationsETag(response.NameTranslationsRevision);
                return TypedResults.Ok(response);
            })
            .WithName("ReplaceFormNameTranslations")
            .WithSummary("Phase C14: replaces the whole active form-name translation map in one transaction (inserts, updates, soft removal of unlisted languages) and may change the name source language (rows are kept). If-Match with the map ETag is required: 428 PRECONDITION_REQUIRED when missing, 412 PRECONDITION_FAILED when stale or when a concurrent write won. Requires the Authority design permission on the form (404 otherwise); 422 for an unsupported, repeated or source-language entry or an invalid text; audited (FORM_DEFINITION_TRANSLATIONS_UPDATED, language codes only).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPut("/{formDefinitionId:guid}/version-behavior", static async Task<Ok<FormDefinitionDetailResponse>> (Guid formDefinitionId, ChangeVersionBehaviorRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ChangeVersionBehaviorAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("ChangeFormVersionBehavior")
            .WithSummary("Phase C9: sets which published layout the form's records are viewed and edited with (Historical, Latest or Hybrid). Business metadata only: no record, value, version or permission changes. Requires the Authority design permission on the form (404 otherwise); 409 FORM_DEFINITION_MODIFIED_CONCURRENTLY when expectedFormDefinitionRevision is stale; 422 for an unknown behaviour or a change reason outside 3-500 characters; audited (FORM_VERSION_BEHAVIOR_CHANGED) in the same transaction. Re-sending the current behaviour changes nothing.");

        group.MapGet("/{formDefinitionId:guid}/version-behavior-impact", static async Task<Ok<VersionBehaviorImpactResponse>> (Guid formDefinitionId, string? target, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.PreviewVersionBehaviorImpactAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, target, cancellationToken).ConfigureAwait(false)))
            .WithName("PreviewFormVersionBehaviorImpact")
            .WithSummary("Phase C9: approximate record-level impact of switching to target (Historical, Latest or Hybrid), counted only over records the caller can discover (Authority lookup); no field values are inspected or counted. Requires the Authority design permission on the form (404 otherwise); 422 for an unknown target.");

        group.MapGet("/{formDefinitionId:guid}/publish-impact", static async Task<Ok<PublishImpactResponse>> (Guid formDefinitionId, long expectedDraftRevision, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.PreviewPublishImpactAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, expectedDraftRevision, cancellationToken).ConfigureAwait(false)))
            .WithName("PreviewPublishImpact")
            .WithSummary("Phase C9 M2: what publishing the draft at expectedDraftRevision would change, before confirming: the semantic comparison of the current version with the draft as it would be published, potential-impact notices, and approximate record-level counts over records the caller can discover (no field values). Read-only (nothing written or audited). Requires the Authority design permission on the form (404 otherwise); 409 NO_DRAFT or DRAFT_REVISION_CONFLICT.");

        group.MapGet("/{formDefinitionId:guid}/versions/compare", static async Task<Ok<VersionComparisonResponse>> (Guid formDefinitionId, string? from, string? to, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.CompareVersionsAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, from, to, cancellationToken).ConfigureAwait(false)))
            .WithName("CompareFormVersions")
            .WithSummary("Phase C9 M2: semantic comparison of two published versions of the form, or of a version and the draft (from/to = a version id or 'draft'). Elements are matched by stable id; presentation-only changes are reported separately from behaviour changes. Requires the Authority design permission on the form (404 otherwise); 404 VERSION_NOT_FOUND for a version of another form, 404 NO_DRAFT; 422 for a malformed reference.");

        group.MapPost("/designer", static async Task<Created<FormDefinitionDetailResponse>> (CreateFormDefinitionV2Request request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.CreateAsync(BusinessAuthentication.RequireContext(http), request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                return TypedResults.Created($"{ApiVersions.V1Prefix}/form-definitions/{response.Summary.FormDefinitionId:D}", response);
            })
            .WithName("CreateFormDefinitionDraft")
            .WithSummary("Registers a new form with the authority and opens an empty draft (no published version yet). Requires Idempotency-Key.");

        group.MapPost("/{formDefinitionId:guid}/fields", static async Task<Created<FieldDefinitionResponse>> (Guid formDefinitionId, AddFieldDefinitionRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.AddFieldAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false);
                return TypedResults.Created($"{ApiVersions.V1Prefix}/form-definitions/{formDefinitionId:D}", response);
            })
            .WithName("AddFieldDefinition")
            .WithSummary("Adds a stable field identity (storage type immutable after creation).");

        group.MapPost("/{formDefinitionId:guid}/groups", static async Task<Created<GroupDefinitionResponse>> (Guid formDefinitionId, CreateGroupDefinitionRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.CreateGroupAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false);
                return TypedResults.Created($"{ApiVersions.V1Prefix}/form-definitions/{formDefinitionId:D}", response);
            })
            .WithName("CreateGroupDefinition")
            .WithSummary("Creates the stable repeating group behind a section that allows multiple entries (key permanent).");

        group.MapPatch("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}", static async Task<Ok<FieldDefinitionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, UpdateFieldDefinitionRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.UpdateFieldAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("UpdateFieldDefinition")
            .WithSummary("Edits a field's catalog label and description (expected revision required); key and storage type are permanent and a differing value is refused.");

        group.MapPut("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/lifecycle", static async Task<Ok<FieldDefinitionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, ChangeFieldLifecycleRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ChangeFieldLifecycleAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("ChangeFieldLifecycle")
            .WithSummary("Phase C16: sets a field's lifecycle to Available, Deprecated (still placeable, designers are warned) or Retired (publish refuses a layout that places it: 422 FIELD_RETIRED). Stored values, attachments and history are never touched and the key is never reused. Requires the Authority design permission on the form (404 otherwise); 409 FIELD_REVISION_CONFLICT when expectedFieldRevision is stale; 422 for an unknown status; audited (FIELD_DEPRECATED, FIELD_RETIRED, FIELD_REINSTATED).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/group", static async Task<Ok<FieldDefinitionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, ChangeFieldGroupRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ChangeFieldGroupAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("ChangeFieldGroup")
            .WithSummary("Moves a field into or out of a repeating section (Phase C16); refused while the field holds any value or is in a published version.");

        group.MapGet("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/protection", static async Task<Ok<FieldProtectionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.GetProtectionAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, cancellationToken).ConfigureAwait(false)))
            .WithName("GetFieldProtection")
            .WithSummary("Classification, storage protection, search impact and migration state of a field.");

        group.MapPost("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/protection", static async Task<Ok<FieldProtectionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, StrengthenFieldProtectionRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.StrengthenProtectionAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("StrengthenFieldProtection")
            .WithSummary("Audited migration: raise classification and/or switch a field to application encryption (starts the authority-governed background re-encryption of existing plaintext values). Downgrades are refused.");

        group.MapPost("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/protection/retry", static async Task<Ok<FieldProtectionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, RetryFieldProtectionMigrationRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.RetryProtectionMigrationAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("RetryFieldProtectionMigration")
            .WithSummary("Re-queues the failed records of a field's encryption migration (design permission; audited).");

        group.MapPost("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/protection/reconciliations", static async Task<Ok<FieldProtectionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, RequestFieldProtectionReconciliationRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.RequestProtectionReconciliationAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("RequestFieldProtectionReconciliation")
            .WithSummary("Phase C7 M4 (G19): queues a verify-only reconciliation of the field's current protection decision against the Authorization Authority's complete record population (Worker verifier; never converts anything; same permission as retrying the migration; audited). 409 while the migration or another reconciliation is still running.");

        group.MapPost("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/protection/reclassify", static async Task<Ok<FieldProtectionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, ReclassifyFieldRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ReclassifyFieldAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("ReclassifyField")
            .WithSummary("Amendment A1: declassifies an encrypted field to Public/Internal through the authority's ReclassifyField command (organization owner or system administrator; governance approval reference).");

        group.MapPost("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/protection/downgrade", static async Task<Ok<FieldProtectionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, DowngradeFieldProtectionRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.DowngradeProtectionAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("DowngradeFieldProtection")
            .WithSummary("Amendment A1: releases a Public/Internal field from application encryption (organization owner or system administrator; distinct principal for declassified fields) and starts the audited background decryption migration.");

        group.MapPost("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/protection/cancel-downgrade", static async Task<Ok<FieldProtectionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, CancelFieldProtectionDowngradeRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.CancelDowngradeAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("CancelFieldProtectionDowngrade")
            .WithSummary("Amendment A1 rollback: re-requires encryption and re-encrypts already converted active values (organization owner or system administrator).");

        group.MapGet("/{formDefinitionId:guid}/access", static async Task<Ok<FormAccessResponse>> (Guid formDefinitionId, HttpContext http, FormAccessHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.GetAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, cancellationToken).ConfigureAwait(false)))
            .WithName("GetFormAccess")
            .WithSummary("Who may design and who may create records, read from the independent Authorization Authority (design permission or organization administration required).");

        group.MapPost("/{formDefinitionId:guid}/access", static async Task<Ok<FormAccessResponse>> (Guid formDefinitionId, UpdateFormAccessRequest request, HttpContext http, FormAccessHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.UpdateAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false)))
            .WithName("UpdateFormAccess")
            .WithSummary("Grants/revokes create-record permission as an authority command; no form version is created and no existing record access changes.");

        group.MapPut("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/options", static async Task<Ok<FieldDefinitionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, UpdateFieldOptionsRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.UpdateOptionsAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("UpdateFieldOptions")
            .WithSummary("Adds, relabels, reorders or deactivates options; keys and ids are stable, nothing is deleted.");

        group.MapPut("/{formDefinitionId:guid}/draft", static async Task<Ok<FormDraftResponse>> (Guid formDefinitionId, SaveDraftRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.SaveDraftAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("SaveFormDraft")
            .WithSummary("Saves the draft layout (schema v2, validated) with draft-revision CAS.");

        group.MapPost("/{formDefinitionId:guid}/publish", static async Task<Created<FormVersionResponse>> (Guid formDefinitionId, PublishFormRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.PublishAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false);
                return TypedResults.Created($"{ApiVersions.V1Prefix}/form-definitions/{formDefinitionId:D}/versions", response);
            })
            .WithName("PublishFormVersion")
            .WithSummary("Atomically publishes the draft as an immutable version and advances the current pointer (expected draft revision + current version number). C-188 BF-1: the Authority stages the version first (503 AUTHORITY_UNAVAILABLE or the Authority's refusal code when it cannot or will not; nothing is then published); authorityRegistrationPending true means the version is published but not yet registered, so field search on the form is unavailable until registration is recovered.");

        group.MapGet("/{formDefinitionId:guid}/authority-registration", static async Task<Ok<FormAuthorityRegistrationResponse>> (Guid formDefinitionId, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.GetAuthorityRegistrationAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, cancellationToken).ConfigureAwait(false)))
            .WithName("GetFormAuthorityRegistration")
            .WithSummary("C-188 BF-1: whether the form's current published version is registered with the Authorization Authority (Registered, Pending, NotRegistered, NotPublished). Requires the Authority design permission on the form (404 otherwise); 503 AUTHORITY_UNAVAILABLE.");

        group.MapPost("/{formDefinitionId:guid}/authority-registration/recover", static async Task<Ok<FormAuthorityRegistrationResponse>> (Guid formDefinitionId, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.RecoverAuthorityRegistrationAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, cancellationToken).ConfigureAwait(false)))
            .WithName("RecoverFormAuthorityRegistration")
            .WithSummary("C-188 BF-1: completes a pending registration without publishing again - registers the version the Authority staged when this store committed it (its layout must still have the staged digest), or withdraws a staged version that was never committed. Idempotent; audited; requires the Authority design permission on the form (404 otherwise). Outcome AlreadyRegistered, Registered, Abandoned, NotRecoverable (publish again) or Refused (failureReason).");

        group.MapPost("/{formDefinitionId:guid}/restore-draft", static async Task<Ok<FormDraftResponse>> (Guid formDefinitionId, RestoreVersionRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.RestoreToDraftAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("RestoreVersionToDraft")
            .WithSummary("Copies a published version into the draft; publishing creates a NEW version (history is never rewritten).");

        group.MapPost("/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}/options/sync", static async Task<Ok<FieldDefinitionResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.SyncOptionsFromListAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, cancellationToken).ConfigureAwait(false)))
            .WithName("SyncFieldOptionsFromList")
            .WithSummary("Pulls the shared option list into the field: adds new items, follows labels, deactivates items the list deactivated. Keys and ids never change; nothing is deleted.");

        group.MapGet("/{formDefinitionId:guid}/versions", static async Task<Ok<IReadOnlyList<FormVersionResponse>>> (Guid formDefinitionId, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ListVersionsAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, cancellationToken).ConfigureAwait(false)))
            .WithName("ListFormVersions");

        group.MapPost("/{formDefinitionId:guid}/relationships", static async Task<Created<RelationshipDefinitionResponse>> (Guid formDefinitionId, CreateRelationshipDefinitionRequest request, HttpContext http, FormDesignerHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.CreateRelationshipAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false);
                return TypedResults.Created($"{ApiVersions.V1Prefix}/form-definitions/{formDefinitionId:D}", response);
            })
            .WithName("CreateRelationshipDefinition")
            .WithSummary("Defines a reusable related-form list (e.g. AccusedAddressList): parent → child form, bounds, cycle-checked.");

        var lists = endpoints.MapGroup(ApiVersions.V1Prefix + "/option-lists").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        lists.MapGet("/", static async Task<Ok<IReadOnlyList<OptionListResponse>>> (HttpContext http, OptionListHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ListAsync(BusinessAuthentication.RequireContext(http), cancellationToken).ConfigureAwait(false)))
            .WithName("ListOptionLists")
            .WithSummary("Shared dropdown option lists of the organization (designers only).");

        lists.MapPost("/", static async Task<Created<OptionListResponse>> (CreateOptionListRequest request, HttpContext http, OptionListHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.CreateAsync(BusinessAuthentication.RequireContext(http), request, cancellationToken).ConfigureAwait(false);
                return TypedResults.Created($"{ApiVersions.V1Prefix}/option-lists/{response.OptionListId:D}", response);
            })
            .WithName("CreateOptionList")
            .WithSummary("Creates a reusable option list; binding it to a field copies its items into the field.");

        lists.MapPut("/{optionListId:guid}", static async Task<Ok<OptionListResponse>> (Guid optionListId, UpdateOptionListRequest request, HttpContext http, OptionListHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.UpdateAsync(BusinessAuthentication.RequireContext(http), optionListId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("UpdateOptionList")
            .WithSummary("Renames a list and adds, relabels, reorders or deactivates its items (expected revision required; keys permanent, nothing deleted). Fields and published versions are unaffected until a field syncs.");

        endpoints.MapFieldConceptEndpoints(); // Phase C16
        return endpoints;
    }
}
