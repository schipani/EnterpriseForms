using System.Text.RegularExpressions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Search.CrossFormSearch;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormDesigner.FieldConcepts;

/// <summary>
/// Phase C16 (CLAUDE.md §2.2 FieldConcepts, §6 semantic search; OD-AI-11): the organization's field concepts and the explicit
/// designer mapping of a field to one. Concepts are created and changed with the organization design permission (like shared option
/// lists); a field is mapped with the design permission of its form. A mapping requires the concept's storage type and a Public or
/// Internal field in standard storage: a Confidential/Restricted or encrypted field is refused (ADR-PB-004, "protected fields never
/// participate"). Mappings confer nothing: search uses them only to choose candidate fields among those the Authority approved.
/// </summary>
public sealed partial class FieldConceptHandlers(IBusinessStore store, IAuthorizationAuthorityClient authority, TimeProvider clock) : IFieldConceptSearchSource
{
    public const int MaximumDisplayNameLength = 200;
    public const int MaximumDescriptionLength = 1000;

    /// <summary>Audit <c>conceptChange</c> codes.</summary>
    public static class ChangeKinds
    {
        public const string Created = "Created";
        public const string Updated = "Updated";
        public const string Retired = "Retired";
        public const string Reactivated = "Reactivated";
        public const string FieldMapped = "FieldMapped";
        public const string FieldUnmapped = "FieldUnmapped";
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$")]
    private static partial Regex KeyPattern();

    /// <summary>
    /// The organization's concepts; with <paramref name="formDefinitionId"/> also the concept of each field of that form. Without a form
    /// the organization design permission is required; with one, the form's design permission (designers of that form only).
    /// </summary>
    public async Task<FieldConceptCatalogueResponse> GetCatalogueAsync(RequestContext context, Guid? formDefinitionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var canManage = await MayDesignOrganizationAsync(context, cancellationToken).ConfigureAwait(false);
        if (formDefinitionId is { } formId)
        {
            await RequireFormDesignAsync(context, formId, cancellationToken).ConfigureAwait(false);
        }
        else if (!canManage)
        {
            throw new BusinessException("FORBIDDEN", 403, "designer role required");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        List<FieldDefinition>? fields = null;
        if (formDefinitionId is { } form)
        {
            _ = await scope.FindFormDefinitionAsync(context.OrganizationId, form, cancellationToken).ConfigureAwait(false) ?? throw new BusinessException("NOT_FOUND", 404, "form definition not found");
            fields = await scope.GetFieldDefinitionsAsync(form, cancellationToken).ConfigureAwait(false);
        }

        var concepts = await scope.GetFieldConceptsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        Dictionary<Guid, int>? counts = null;
        if (canManage)
        {
            counts = (await scope.GetFieldsMappedToConceptsAsync(context.OrganizationId, concepts.Select(c => c.FieldConceptId).ToList(), cancellationToken).ConfigureAwait(false))
                .GroupBy(f => f.FieldConceptId!.Value).ToDictionary(g => g.Key, g => g.Count());
        }

        return new FieldConceptCatalogueResponse(concepts.Select(c => ToResponse(c, canManage ? counts!.GetValueOrDefault(c.FieldConceptId) : null)).ToList(), canManage,
            fields?.Select(f => new FieldConceptMappingResponse(f.FieldDefinitionId, f.FieldConceptId, f.FieldDefinitionRevision)).ToList());
    }

    public async Task<FieldConceptResponse> CreateAsync(RequestContext context, CreateFieldConceptRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        await RequireOrganizationDesignAsync(context, cancellationToken).ConfigureAwait(false);
        var key = request.ConceptKey?.Trim() ?? string.Empty;
        var name = ValidName(request.ConceptDisplayName);
        var description = ValidDescription(request.ConceptDescription ?? string.Empty);
        if (!KeyPattern().IsMatch(key))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a concept key is 1..64 characters of lower-case letters, digits and underscores, starting with a letter") { Reason = ErrorReason.Of("FIELD_CONCEPT_KEY_INVALID").Number("maxLength", 64) };
        }

        if (request.ConceptDataType is not { } dataType || !FieldConceptDataTypes.All.Contains(dataType))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a concept data type is String, Integer, Decimal, Date, DateTime or Boolean") { Reason = ErrorReason.Of("FIELD_CONCEPT_DATA_TYPE_INVALID") };
        }

        var now = clock.GetUtcNow();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        if ((await scope.GetFieldConceptsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).Any(c => string.Equals(c.ConceptKey, key, StringComparison.Ordinal)))
        {
            throw new BusinessException("FIELD_CONCEPT_EXISTS", 409, "a concept with that key already exists");
        }

        var concept = new FieldConcept
        {
            FieldConceptId = Guid.CreateVersion7(), TenantId = context.OrganizationId, ConceptKey = key, ConceptDisplayName = name, ConceptDescription = description, ConceptDataType = dataType,
            ConceptLifecycleStatus = FieldConceptLifecycle.Active, FieldConceptRevision = 1, CreatedOn = now, CreatedByUserId = context.LocalUserId, ModifiedOn = now, ModifiedByUserId = context.LocalUserId,
        };
        scope.AddFieldConcept(concept);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Form, AuditActions.FieldConceptChanged, "field concept created", targetEntityType: "field_concept", targetEntityId: concept.FieldConceptId,
            metadata: new { conceptChange = ChangeKinds.Created, conceptDataType = dataType, fieldConceptId = concept.FieldConceptId, fieldConceptRevision = concept.FieldConceptRevision });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToResponse(concept, 0);
    }

    public async Task<FieldConceptResponse> UpdateAsync(RequestContext context, Guid fieldConceptId, UpdateFieldConceptRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        await RequireOrganizationDesignAsync(context, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var concept = await scope.FindFieldConceptAsync(context.OrganizationId, fieldConceptId, cancellationToken).ConfigureAwait(false) ?? throw new BusinessException("NOT_FOUND", 404, "field concept not found");
        if (request.ExpectedFieldConceptRevision != concept.FieldConceptRevision)
        {
            throw new BusinessException("FIELD_CONCEPT_REVISION_CONFLICT", 409, "the concept was changed by someone else; reload and retry");
        }

        if (request.ConceptLifecycleStatus is { } status && status is not (FieldConceptLifecycle.Active or FieldConceptLifecycle.Retired))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a concept is Active or Retired") { Reason = ErrorReason.Of("FIELD_CONCEPT_STATUS_INVALID") };
        }

        var name = request.ConceptDisplayName is null ? concept.ConceptDisplayName : ValidName(request.ConceptDisplayName);
        var description = request.ConceptDescription is null ? concept.ConceptDescription : ValidDescription(request.ConceptDescription);
        var lifecycle = request.ConceptLifecycleStatus ?? concept.ConceptLifecycleStatus;
        if (name == concept.ConceptDisplayName && description == concept.ConceptDescription && lifecycle == concept.ConceptLifecycleStatus)
        {
            return ToResponse(concept, null);
        }

        var change = lifecycle == concept.ConceptLifecycleStatus ? ChangeKinds.Updated : lifecycle == FieldConceptLifecycle.Retired ? ChangeKinds.Retired : ChangeKinds.Reactivated;
        concept.ConceptDisplayName = name;
        concept.ConceptDescription = description;
        concept.ConceptLifecycleStatus = lifecycle;
        concept.FieldConceptRevision++;
        concept.ModifiedOn = clock.GetUtcNow();
        concept.ModifiedByUserId = context.LocalUserId;
        AuditRecorder.Record(scope, context, clock, AuditCategories.Form, AuditActions.FieldConceptChanged, "field concept changed", targetEntityType: "field_concept", targetEntityId: concept.FieldConceptId,
            metadata: new { conceptChange = change, conceptDataType = concept.ConceptDataType, fieldConceptId = concept.FieldConceptId, fieldConceptRevision = concept.FieldConceptRevision });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToResponse(concept, null);
    }

    /// <summary>
    /// Maps the field to an Active concept of the same storage type, or clears the mapping. Refused for a Confidential/Restricted or
    /// encrypted field (<c>FIELD_CONCEPT_NOT_COMPATIBLE</c>, reason <c>FIELD_CONCEPT_FIELD_PROTECTED</c>) — protected fields never take
    /// part in concept search, even if a mapping row were forged (search authorizes every field with the Authority).
    /// </summary>
    public async Task<FieldConceptMappingResponse> SetFieldConceptAsync(RequestContext context, Guid formDefinitionId, Guid fieldDefinitionId, SetFieldConceptRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        await RequireFormDesignAsync(context, formDefinitionId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        _ = await scope.FindFormDefinitionAsync(context.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false) ?? throw new BusinessException("NOT_FOUND", 404, "form definition not found");
        var field = await scope.FindFieldDefinitionAsync(formDefinitionId, fieldDefinitionId, cancellationToken).ConfigureAwait(false) ?? throw new BusinessException("NOT_FOUND", 404, "field not found");
        if (request.ExpectedFieldDefinitionRevision != field.FieldDefinitionRevision)
        {
            throw new BusinessException("FIELD_REVISION_CONFLICT", 409, "the field was changed by someone else; reload and retry");
        }

        if (request.FieldConceptId == field.FieldConceptId)
        {
            return new FieldConceptMappingResponse(field.FieldDefinitionId, field.FieldConceptId, field.FieldDefinitionRevision);
        }

        FieldConcept? concept = null;
        if (request.FieldConceptId is { } conceptId)
        {
            concept = await scope.FindFieldConceptAsync(context.OrganizationId, conceptId, cancellationToken).ConfigureAwait(false) ?? throw new BusinessException("NOT_FOUND", 404, "field concept not found");
            RequireCompatible(field, concept);
        }

        var previous = field.FieldConceptId;
        field.FieldConceptId = concept?.FieldConceptId;
        field.FieldDefinitionRevision++;
        field.ModifiedOn = clock.GetUtcNow();
        field.ModifiedByUserId = context.LocalUserId;
        AuditRecorder.Record(scope, context, clock, AuditCategories.Form, AuditActions.FieldConceptChanged, concept is null ? "field unmapped from its concept" : "field mapped to a concept",
            formDefinitionId: formDefinitionId, fieldDefinitionId: fieldDefinitionId, targetEntityType: "field_definition", targetEntityId: fieldDefinitionId,
            metadata: new { conceptChange = concept is null ? ChangeKinds.FieldUnmapped : ChangeKinds.FieldMapped, conceptDataType = field.FieldDataType, fieldConceptId = concept?.FieldConceptId, previousFieldConceptId = previous, fieldDefinitionRevision = field.FieldDefinitionRevision });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new FieldConceptMappingResponse(field.FieldDefinitionId, field.FieldConceptId, field.FieldDefinitionRevision);
    }

    /// <summary>The compatibility rules of a mapping (also applied by tests): Active concept, same storage type, Public/Internal standard storage.</summary>
    public static void RequireCompatible(FieldDefinition field, FieldConcept concept)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(concept);
        if (concept.ConceptLifecycleStatus != FieldConceptLifecycle.Active)
        {
            throw new BusinessException("FIELD_CONCEPT_NOT_COMPATIBLE", 422, "a retired concept cannot receive new mappings") { Reason = ErrorReason.Of("FIELD_CONCEPT_RETIRED") };
        }

        if (field.FieldClassification is not ("Public" or "Internal") || field.FieldProtectionMode != FieldProtectionModes.Standard)
        {
            throw new BusinessException("FIELD_CONCEPT_NOT_COMPATIBLE", 422, "only a Public or Internal field in standard storage can be mapped to a concept; Confidential, Restricted and encrypted fields are never searchable") { Reason = ErrorReason.Of("FIELD_CONCEPT_FIELD_PROTECTED") };
        }

        if (!string.Equals(field.FieldDataType, concept.ConceptDataType, StringComparison.Ordinal))
        {
            throw new BusinessException("FIELD_CONCEPT_NOT_COMPATIBLE", 422, "the field's storage type differs from the concept's") { Reason = ErrorReason.Of("FIELD_CONCEPT_TYPE_MISMATCH") };
        }
    }

    public async Task<IReadOnlyList<FieldConceptSearchEntry>> GetActiveConceptsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return (await scope.GetFieldConceptsAsync(organizationId, cancellationToken).ConfigureAwait(false))
            .Where(c => c.ConceptLifecycleStatus == FieldConceptLifecycle.Active).Select(c => new FieldConceptSearchEntry(c.FieldConceptId, c.ConceptDisplayName, c.ConceptDataType)).ToList();
    }

    public async Task<FieldConceptSearchScope?> GetConceptScopeAsync(Guid organizationId, Guid fieldConceptId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var concept = (await scope.GetFieldConceptsAsync(organizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.FieldConceptId == fieldConceptId && c.ConceptLifecycleStatus == FieldConceptLifecycle.Active);
        if (concept is null)
        {
            return null;
        }

        var fields = await scope.GetFieldsMappedToConceptsAsync(organizationId, [fieldConceptId], cancellationToken).ConfigureAwait(false);
        return new FieldConceptSearchScope(new FieldConceptSearchEntry(concept.FieldConceptId, concept.ConceptDisplayName, concept.ConceptDataType),
            fields.Where(f => f.FieldDataType == concept.ConceptDataType).Select(f => new FieldConceptMappedField(f.FormDefinitionId, f.FieldDefinitionId)).ToList());
    }

    private static string ValidName(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumDisplayNameLength || name.Contains('<', StringComparison.Ordinal))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a concept needs a display name of 1..200 characters without markup") { Reason = ErrorReason.Of("FIELD_CONCEPT_NAME_INVALID").Number("maxLength", MaximumDisplayNameLength) };
        }

        return name;
    }

    private static string ValidDescription(string value)
    {
        var description = value.Trim();
        if (description.Length > MaximumDescriptionLength || description.Contains('<', StringComparison.Ordinal))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a concept description is at most 1000 characters without markup") { Reason = ErrorReason.Of("FIELD_CONCEPT_DESCRIPTION_INVALID").Number("maxLength", MaximumDescriptionLength) };
        }

        return description;
    }

    private static FieldConceptResponse ToResponse(FieldConcept c, int? mappedFieldCount) =>
        new(c.FieldConceptId, c.ConceptKey, c.ConceptDisplayName, c.ConceptDescription, c.ConceptDataType, c.ConceptLifecycleStatus, c.FieldConceptRevision, mappedFieldCount);

    private async Task<bool> MayDesignOrganizationAsync(RequestContext context, CancellationToken cancellationToken) =>
        (await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.DesignForm), cancellationToken).ConfigureAwait(false)).Allowed;

    private async Task RequireOrganizationDesignAsync(RequestContext context, CancellationToken cancellationToken)
    {
        if (!await MayDesignOrganizationAsync(context, cancellationToken).ConfigureAwait(false))
        {
            throw new BusinessException("FORBIDDEN", 403, "designer role required");
        }
    }

    private async Task RequireFormDesignAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        var decision = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormDefinition, formDefinitionId), ProtectedAction.DesignForm), cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new BusinessException("NOT_FOUND", 404, "form definition not found");
        }
    }
}
