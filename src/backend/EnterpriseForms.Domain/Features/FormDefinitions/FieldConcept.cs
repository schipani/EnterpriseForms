namespace EnterpriseForms.Domain.Features.FormDefinitions;

/// <summary>
/// Phase C16 (CLAUDE.md §2.2 FieldConcepts, §6 semantic search; OD-AI-11): an organization-scoped semantic concept such as
/// <c>email_address</c> or <c>family_name</c>. Designers map fields of compatible storage type to it explicitly
/// (<see cref="FieldDefinition.FieldConceptId"/>); two fields are never assumed to mean the same thing because both are strings.
/// A concept confers nothing: concept search still searches only fields the Authorization Authority approved for the caller
/// (ADR-PB-004), so a concept never makes a Confidential/Restricted or unapproved field searchable.
/// </summary>
public sealed class FieldConcept
{
    public Guid FieldConceptId { get; set; }

    public Guid TenantId { get; set; }

    /// <summary>Stable snake_case key, unique within the organization; never changes.</summary>
    public string ConceptKey { get; set; } = string.Empty;

    public string ConceptDisplayName { get; set; } = string.Empty;

    public string ConceptDescription { get; set; } = string.Empty;

    /// <summary>The storage type every mapped field must have (<see cref="FieldConceptDataTypes"/>); immutable.</summary>
    public string ConceptDataType { get; set; } = FieldConceptDataTypes.TextType;

    /// <summary><c>Active</c> or <c>Retired</c> (a retired concept keeps its mappings but is not offered for search or new mappings).</summary>
    public string ConceptLifecycleStatus { get; set; } = FieldConceptLifecycle.Active;

    public long FieldConceptRevision { get; set; } = 1;

    public DateTimeOffset CreatedOn { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset ModifiedOn { get; set; }

    public Guid ModifiedByUserId { get; set; }
}

/// <summary>Storage types a concept may have: the plain searchable scalar types (option ids are per field and never shared across forms).</summary>
public static class FieldConceptDataTypes
{
    public const string TextType = "String";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { TextType, "Integer", "Decimal", "Date", "DateTime", "Boolean" };
}

public static class FieldConceptLifecycle
{
    public const string Active = "Active";
    public const string Retired = "Retired";
}
