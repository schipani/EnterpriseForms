namespace EnterpriseForms.Application.Features.Search.CrossFormSearch;

/// <summary>An Active organization concept as search offers it.</summary>
public sealed record FieldConceptSearchEntry(Guid FieldConceptId, string ConceptDisplayName, string ConceptDataType);

/// <summary>One field a designer mapped to the concept, with the form it belongs to.</summary>
public sealed record FieldConceptMappedField(Guid FormDefinitionId, Guid FieldDefinitionId);

/// <summary>An Active concept and the fields mapped to it.</summary>
public sealed record FieldConceptSearchScope(FieldConceptSearchEntry Concept, IReadOnlyList<FieldConceptMappedField> MappedFields);

/// <summary>
/// Phase C16: the FormDesigner-owned concept catalogue as cross-form search reads it (search never reads the business store itself,
/// architecture boundary C7). The mappings are untrusted business metadata: they only <em>select</em> candidate fields. Every
/// candidate is searched only if the Authorization Authority lists it as approved for the caller with the requested operator, so a
/// forged mapping can neither make a Confidential/Restricted or unapproved field searchable nor widen any caller's scope.
/// </summary>
public interface IFieldConceptSearchSource
{
    Task<IReadOnlyList<FieldConceptSearchEntry>> GetActiveConceptsAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>The Active concept of the organization with its mapped fields, or null (unknown, retired or another organization's).</summary>
    Task<FieldConceptSearchScope?> GetConceptScopeAsync(Guid organizationId, Guid fieldConceptId, CancellationToken cancellationToken);
}
