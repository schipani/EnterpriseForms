namespace EnterpriseForms.Contracts.Features;

// Phase C16 (CLAUDE.md §2.2 FieldConcepts, §6 Search, §4T.1 / ADR-PB-004; OD-AI-11): organization field concepts, designer mappings
// and search across forms (concept search and "all text fields"). Search predicate values travel in POST bodies only.

/// <summary>
/// One organization concept. <c>ConceptDataType</c>: String, Integer, Decimal, Date, DateTime or Boolean; <c>ConceptLifecycleStatus</c>:
/// Active or Retired. <c>MappedFieldCount</c>: fields of the organization's forms mapped to it (null for callers who cannot design).
/// </summary>
public sealed record FieldConceptResponse(Guid FieldConceptId, string ConceptKey, string ConceptDisplayName, string ConceptDescription, string ConceptDataType,
    string ConceptLifecycleStatus, long FieldConceptRevision, int? MappedFieldCount);

/// <summary>
/// The organization's concepts and, when a form is named, the concept of each field of that form (designers of the form only).
/// <c>CanManage</c>: the caller may create concepts and change mappings (organization design permission).
/// </summary>
public sealed record FieldConceptCatalogueResponse(IReadOnlyList<FieldConceptResponse> Concepts, bool CanManage, IReadOnlyList<FieldConceptMappingResponse>? Mappings = null);

public sealed record FieldConceptMappingResponse(Guid FieldDefinitionId, Guid? FieldConceptId, long FieldDefinitionRevision);

/// <summary>A new concept: snake_case key (unique in the organization, permanent), display name, optional description and a storage type.</summary>
public sealed record CreateFieldConceptRequest(string? ConceptKey, string? ConceptDisplayName, string? ConceptDescription, string? ConceptDataType);

/// <summary>Renames, describes, retires or reactivates a concept (key and data type are permanent). Optimistic on the concept revision.</summary>
public sealed record UpdateFieldConceptRequest(long ExpectedFieldConceptRevision, string? ConceptDisplayName = null, string? ConceptDescription = null, string? ConceptLifecycleStatus = null);

/// <summary>
/// Maps a field to a concept (or clears the mapping with a null id). Only an Active concept of the same storage type, and only a
/// Public or Internal field in standard storage: a Confidential/Restricted or encrypted field is refused (ADR-PB-004). Optimistic on
/// the field revision.
/// </summary>
public sealed record SetFieldConceptRequest(Guid? FieldConceptId, long ExpectedFieldDefinitionRevision);

/// <summary>
/// What search across forms offers the caller. <c>Available</c> false with <c>UnavailableReasonCode</c> TRUSTED_SEARCH_NOT_ENABLED where
/// trusted execution is off. <c>Concepts</c>: the organization's Active concepts with the operators of their storage type (a field takes
/// part only if the Authority approved it for the caller with that operator).
/// </summary>
public sealed record CrossFormSearchCapabilitiesResponse(bool Available, string? UnavailableReasonCode, int MinimumTextLength, int MaximumTextLength,
    IReadOnlyList<CrossFormSearchConceptResponse> Concepts);

public sealed record CrossFormSearchConceptResponse(Guid FieldConceptId, string ConceptDisplayName, string ConceptDataType, IReadOnlyList<string> Operators);

/// <summary>
/// Search across the forms the caller may search. <c>SearchMode</c> <c>FreeText</c>: <c>Text</c> (substring, case-insensitive) in any
/// Authority-approved text field approved for <c>contains</c>. <c>Concept</c>: <c>FieldConceptId</c> with <c>Operator</c> and a typed
/// invariant <c>Value</c> (or bounds) over the fields mapped to the concept that the Authority approved for the caller with that operator.
/// Conditions on several fields of one form combine with OR. The metadata filters mean what they mean in My Records. The response is a
/// <see cref="FieldSearchResponse"/>; its later pages come from <c>POST /api/v1/form-records/field-search/page</c>.
/// </summary>
public sealed record CrossFormSearchRequest(
    string? SearchMode,
    string? Text = null,
    Guid? FieldConceptId = null,
    string? Operator = null,
    string? Value = null,
    string? LowerBound = null,
    string? UpperBound = null,
    string? RecordStatus = null,
    bool IncludeArchived = false,
    bool IncludeChildren = false,
    string? SortBy = null,
    string? SortDirection = null,
    int PageSize = 25);
