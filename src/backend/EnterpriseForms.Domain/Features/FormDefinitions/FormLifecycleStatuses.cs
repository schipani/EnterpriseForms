namespace EnterpriseForms.Domain.Features.FormDefinitions;

/// <summary>
/// Phase C16 (OD-AI-7): <c>form_definitions.lifecycle_status</c>. Archived is reversible (Unarchive) and mirrors the Authority's registry state,
/// which alone decides whether records may be created; Deleted is reserved for the retention purge workflow.
/// </summary>
public static class FormLifecycleStatuses
{
    public const string Active = "Active";
    public const string Archived = "Archived";
    public const string Deleted = "Deleted";
}

/// <summary>
/// Phase C16 (OD-AI-8, CLAUDE.md §2.2): <c>field_definitions.lifecycle_status</c>. Deprecated: still placeable, designers are warned and the
/// add-existing-field picker hides it by default. Retired: a new version cannot place it (publish refuses with <c>FIELD_RETIRED</c>). Both
/// return to Available; values, attachments and history are never touched and the key is never reused.
/// </summary>
public static class FieldLifecycleStatuses
{
    public const string Available = "Available";
    public const string Deprecated = "Deprecated";
    public const string Retired = "Retired";

    public static readonly IReadOnlyList<string> All = [Available, Deprecated, Retired];

    public static bool IsKnown(string? value) => value is not null && All.Contains(value, StringComparer.Ordinal);
}
