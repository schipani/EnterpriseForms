using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDesigner;
using EnterpriseForms.Application.Features.FormRecords.CreateFormRecord;
using EnterpriseForms.Application.Features.FormRecords.Lifecycle;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.TransferOwnership;
using EnterpriseForms.Application.Features.FormRecords.UpdateFormRecord;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Imports.Ports;

/// <summary>
/// Phase C17 (OD-AI-16): the FormDesigner public port a migration import uses to re-create form definitions in the importing organization —
/// the normal designer use cases under the importer's own context (design permission, organization protection floor, catalogue and option
/// availability, layout validation, Authority registration and the normal publish path). Nothing else creates forms or versions.
/// </summary>
public interface IMigrationFormWriter
{
    Task<FormDefinitionDetailResponse> CreateFormAsync(RequestContext context, CreateFormDefinitionV2Request request, string idempotencyKey, CancellationToken cancellationToken);

    Task<FormDefinitionDetailResponse> GetFormAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken);

    Task<GroupDefinitionResponse> CreateGroupAsync(RequestContext context, Guid formDefinitionId, CreateGroupDefinitionRequest request, CancellationToken cancellationToken);

    Task<FieldDefinitionResponse> AddFieldAsync(RequestContext context, Guid formDefinitionId, AddFieldDefinitionRequest request, CancellationToken cancellationToken);

    Task<FieldDefinitionResponse> UpdateOptionsAsync(RequestContext context, Guid formDefinitionId, Guid fieldDefinitionId, UpdateFieldOptionsRequest request, CancellationToken cancellationToken);

    Task<RelationshipDefinitionResponse> CreateRelationshipAsync(RequestContext context, Guid parentFormDefinitionId, CreateRelationshipDefinitionRequest request, CancellationToken cancellationToken);

    Task<FormDraftResponse> SaveDraftAsync(RequestContext context, Guid formDefinitionId, SaveDraftRequest request, CancellationToken cancellationToken);

    Task<FormVersionResponse> PublishAsync(RequestContext context, Guid formDefinitionId, PublishFormRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Phase C17 (OD-AI-16): the FormRecords public port a migration import uses — the normal create, create-child and update paths (Prepare/Commit
/// through the Authority, current-version validation) and the ordinary <c>TransferOwnership</c> security command, all under the importer's
/// own context. No raw grant, no forged actor or timestamp.
/// </summary>
public interface IMigrationRecordWriter
{
    Task<FormRecordResponse> CreateAsync(RequestContext context, Guid formDefinitionId, CreateFormRecordRequest request, string idempotencyKey, CancellationToken cancellationToken,
        FormRecords.CreateFormRecord.MigrationRecordProvenance? migration = null);

    Task<FormRecordResponse> CreateChildAsync(RequestContext context, Guid parentFormRecordId, CreateChildRecordRequest request, string idempotencyKey, CancellationToken cancellationToken);

    Task<FormRecordResponse> UpdateAsync(RequestContext context, Guid formRecordId, UpdateFormRecordRequest request, string idempotencyKey, CancellationToken cancellationToken);

    Task<CommandStatusResponse> TransferOwnershipAsync(RequestContext context, Guid formRecordId, TransferOwnershipRequest request, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>Review C17-M7: the ownership transfer of an approved owner mapping (the Authority checks it against the job's persisted approval).</summary>
    Task<CommandStatusResponse> TransferMigratedOwnershipAsync(RequestContext context, Guid formRecordId, MigratedOwnershipTransfer transfer, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>The record's current accepted content revision from a verified Edit read (after a document commit, before the next change).</summary>
    Task<long> ContentRevisionAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>A normal lifecycle transition (<c>Submit</c>, <c>Archive</c>, ...).</summary>
    Task<RecordLifecycleResponse> TransitionAsync(RequestContext context, Guid formRecordId, string transition, RecordLifecycleRequest request, string idempotencyKey, CancellationToken cancellationToken);
}

public sealed class MigrationFormWriter(FormDesignerHandlers designer) : IMigrationFormWriter
{
    public Task<FormDefinitionDetailResponse> CreateFormAsync(RequestContext context, CreateFormDefinitionV2Request request, string idempotencyKey, CancellationToken cancellationToken) =>
        designer.CreateAsync(context, request, idempotencyKey, cancellationToken);

    public Task<FormDefinitionDetailResponse> GetFormAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken) =>
        designer.GetAsync(context, formDefinitionId, cancellationToken);

    public Task<GroupDefinitionResponse> CreateGroupAsync(RequestContext context, Guid formDefinitionId, CreateGroupDefinitionRequest request, CancellationToken cancellationToken) =>
        designer.CreateGroupAsync(context, formDefinitionId, request, cancellationToken);

    public Task<FieldDefinitionResponse> AddFieldAsync(RequestContext context, Guid formDefinitionId, AddFieldDefinitionRequest request, CancellationToken cancellationToken) =>
        designer.AddFieldAsync(context, formDefinitionId, request, cancellationToken);

    public Task<FieldDefinitionResponse> UpdateOptionsAsync(RequestContext context, Guid formDefinitionId, Guid fieldDefinitionId, UpdateFieldOptionsRequest request, CancellationToken cancellationToken) =>
        designer.UpdateOptionsAsync(context, formDefinitionId, fieldDefinitionId, request, cancellationToken);

    public Task<RelationshipDefinitionResponse> CreateRelationshipAsync(RequestContext context, Guid parentFormDefinitionId, CreateRelationshipDefinitionRequest request, CancellationToken cancellationToken) =>
        designer.CreateRelationshipAsync(context, parentFormDefinitionId, request, cancellationToken);

    public Task<FormDraftResponse> SaveDraftAsync(RequestContext context, Guid formDefinitionId, SaveDraftRequest request, CancellationToken cancellationToken) =>
        designer.SaveDraftAsync(context, formDefinitionId, request, cancellationToken);

    public Task<FormVersionResponse> PublishAsync(RequestContext context, Guid formDefinitionId, PublishFormRequest request, CancellationToken cancellationToken) =>
        designer.PublishAsync(context, formDefinitionId, request, cancellationToken);
}

public sealed class MigrationRecordWriter(CreateFormRecordHandler create, UpdateFormRecordHandler update, TransferOwnershipHandler transferHandler, VerifiedRecordReader reader, RecordLifecycleHandler lifecycle) : IMigrationRecordWriter
{
    public async Task<long> ContentRevisionAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken) =>
        (await reader.ReadAsync(context, formRecordId, Common.Authority.ProtectedAction.Edit, cancellationToken).ConfigureAwait(false)).Head.CommittedContentRevision;

    public Task<RecordLifecycleResponse> TransitionAsync(RequestContext context, Guid formRecordId, string transition, RecordLifecycleRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        lifecycle.HandleAsync(context, formRecordId, transition, request, idempotencyKey, cancellationToken);

    public Task<FormRecordResponse> CreateAsync(RequestContext context, Guid formDefinitionId, CreateFormRecordRequest request, string idempotencyKey, CancellationToken cancellationToken,
        FormRecords.CreateFormRecord.MigrationRecordProvenance? migration = null) =>
        create.HandleAsync(context, formDefinitionId, request, idempotencyKey, migration, cancellationToken);

    public Task<FormRecordResponse> CreateChildAsync(RequestContext context, Guid parentFormRecordId, CreateChildRecordRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        create.CreateChildAsync(context, parentFormRecordId, request, idempotencyKey, cancellationToken);

    public Task<FormRecordResponse> UpdateAsync(RequestContext context, Guid formRecordId, UpdateFormRecordRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        update.HandleAsync(context, formRecordId, request, idempotencyKey, cancellationToken);

    public Task<CommandStatusResponse> TransferOwnershipAsync(RequestContext context, Guid formRecordId, TransferOwnershipRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        transferHandler.HandleAsync(context, formRecordId, request, idempotencyKey, cancellationToken);

    public Task<CommandStatusResponse> TransferMigratedOwnershipAsync(RequestContext context, Guid formRecordId, MigratedOwnershipTransfer transfer, string idempotencyKey, CancellationToken cancellationToken) =>
        transferHandler.HandleMigratedAsync(context, formRecordId, transfer, idempotencyKey, cancellationToken);
}

/// <summary>Review C17-M7: an ownership transfer of a migration import, naming the job and the mapped source claim.</summary>
/// <remarks>C17 re-review R-7: <c>SourceFormRecordId</c> is the package record the imported record came from (the Authority checks its owner claim).</remarks>
public sealed record MigratedOwnershipTransfer(Guid MigrationImportJobId, string SourcePrincipalKind, Guid SourcePrincipalId, Guid? NewOwnerUserId, Guid? NewOwnerTeamId, Guid? SourceFormRecordId = null);
