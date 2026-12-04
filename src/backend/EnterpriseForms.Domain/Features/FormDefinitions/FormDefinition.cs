namespace EnterpriseForms.Domain.Features.FormDefinitions;

/// <summary>Form template (CLAUDE.md §2.1). Stage A registers a minimal published version; the designer workflow is Phase 2.</summary>
public sealed class FormDefinition
{
    public Guid FormDefinitionId { get; set; }

    public Guid TenantId { get; set; }

    public string FormDefinitionName { get; set; } = string.Empty;

    public string FormDefinitionDescription { get; set; } = string.Empty;

    public Guid? CurrentFormVersionId { get; set; }

    public string VersionBehavior { get; set; } = "Latest";

    public string LifecycleStatus { get; set; } = "Active";

    public DateTimeOffset CreatedOn { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset ModifiedOn { get; set; }

    public Guid ModifiedByUserId { get; set; }

    /// <summary>Authority command that registered the form; without it the form is not a registered resource.</summary>
    public Guid? AuthorityCommandId { get; set; }

    /// <summary>Optimistic-concurrency revision of the editable catalog metadata (the display name). Identity, versions and records never change with it.</summary>
    public long FormDefinitionRevision { get; set; } = 1;

    /// <summary>
    /// Phase C14 (WP-0 §3.5): the language of <see cref="FormDefinitionName"/> and <see cref="FormDefinitionDescription"/> (one of
    /// <see cref="FormLanguages.All"/>; <c>en</c> for forms created before C14). Independent of any version's layout source language;
    /// changed only explicitly through the name-translation map.
    /// </summary>
    public string NameSourceLanguageCode { get; set; } = FormLanguages.English;

    /// <summary>Phase C14: aggregate optimistic-concurrency token of the name-translation map (the ETag of the map endpoint).</summary>
    public long NameTranslationsRevision { get; set; } = 1;
}

/// <summary>Naming rule shared by form creation and rename: trimmed, 1-200 characters, no control characters. Names need not be unique.</summary>
public static class FormDefinitionNameRules
{
    public const int MaximumLength = 200;

    public const string Requirement = "form_definition_name is required (max 200, no control characters)";

    /// <summary>The trimmed name, or null when it breaks the rule.</summary>
    public static string? Normalize(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > MaximumLength || trimmed.Any(char.IsControl) ? null : trimmed;
    }
}

/// <summary>Immutable published snapshot. Stage A layouts are schema v1 text fields only.</summary>
public sealed class FormVersion
{
    public Guid FormVersionId { get; set; }

    public Guid FormDefinitionId { get; set; }

    public int VersionNumber { get; set; }

    public int LayoutSchemaVersion { get; set; } = 1;

    public string LayoutJson { get; set; } = "{}";

    public DateTimeOffset CreatedOn { get; set; }

    public Guid CreatedByUserId { get; set; }

    public string ChangeReason { get; set; } = string.Empty;

    public Guid? RestoredFromFormVersionId { get; set; }

    public DateTimeOffset PublishedOn { get; set; }

    public Guid PublishedByUserId { get; set; }
}

/// <summary>Stable field identity; storage type immutable after creation. Stage A supports String fields.</summary>
public static class FieldClassifications
{
    public const string Public = "Public";
    public const string Internal = "Internal";
    public const string Confidential = "Confidential";
    public const string Restricted = "Restricted";
}

public static class FieldProtectionModes
{
    public const string Standard = "Standard";
    public const string ApplicationEncrypted = "ApplicationEncrypted";
}

public sealed class FieldDefinition
{
    public Guid FieldDefinitionId { get; set; }

    public Guid FormDefinitionId { get; set; }

    public string FieldKey { get; set; } = string.Empty;

    public string FieldDisplayName { get; set; } = string.Empty;

    public string FieldDescription { get; set; } = string.Empty;

    public string FieldDataType { get; set; } = "String";

    public string FieldClassification { get; set; } = "Internal";

    public bool IsSearchable { get; set; }

    public string LifecycleStatus { get; set; } = "Available";

    public DateTimeOffset CreatedOn { get; set; }

    public Guid CreatedByUserId { get; set; }

    /// <summary>Storage protection (ADR-PB-004): Standard (typed plaintext, readable by a database administrator) or ApplicationEncrypted (AES-256-GCM envelope per value). Strengthened only, never weakened.</summary>
    public string FieldProtectionMode { get; set; } = FieldProtectionModes.Standard;

    /// <summary>Increments on every classification/protection strengthening (audited migration step).</summary>
    public long ProtectionPolicyRevision { get; set; } = 1;

    public DateTimeOffset? ProtectionChangedOn { get; set; }

    public Guid? ProtectionChangedByUserId { get; set; }

    /// <summary>The authority's effective PublishFormSecurityRevision command for the current encryption requirement (null for fields never strengthened to encryption through the migration path).</summary>
    public Guid? ProtectionAuthorityCommandId { get; set; }

    /// <summary>Optimistic-concurrency revision of the editable catalog metadata (display name, description). Key, type and id never change.</summary>
    public long FieldDefinitionRevision { get; set; } = 1;

    public DateTimeOffset? ModifiedOn { get; set; }

    public Guid? ModifiedByUserId { get; set; }

    /// <summary>Single or Multiple selection for Option fields; permanent (a published control and stored rows depend on it).</summary>
    public string OptionSelectionMode { get; set; } = OptionSelectionModes.Single;

    /// <summary>The shared option list the field's options were copied from, when created from one.</summary>
    public Guid? OptionListId { get; set; }

    /// <summary>The repeating group the field belongs to (values stored per occurrence); permanent from creation, null for top-level fields.</summary>
    public Guid? GroupDefinitionId { get; set; }

    /// <summary>
    /// Phase C16 (CLAUDE.md §2.2): the organization concept a designer mapped this field to explicitly (same storage type, Public or
    /// Internal standard storage only), or null. Search metadata only: it confers no search or read permission.
    /// </summary>
    public Guid? FieldConceptId { get; set; }
}

/// <summary>
/// Stable identity of a repeating group of a form (CLAUDE.md §2.3, Phase C3). The published layout decides where the group
/// is placed and how many occurrences it allows; this row only fixes its identity and key.
/// </summary>
public sealed class GroupDefinition
{
    public Guid GroupDefinitionId { get; set; }

    public Guid FormDefinitionId { get; set; }

    public string GroupKey { get; set; } = string.Empty;

    public string GroupDisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Phase C16 nested repeating groups: the group whose entries this group repeats inside (one level of nesting per link, at most
    /// three levels in all). Permanent from creation, like a field's group membership, so stored occurrences never change meaning.
    /// </summary>
    public Guid? ParentGroupDefinitionId { get; set; }

    public string LifecycleStatus { get; set; } = "Available";

    public DateTimeOffset CreatedOn { get; set; }

    public Guid CreatedByUserId { get; set; }
}
