namespace AuthorizationAuthority.Domain.Features.Organizations;

/// <summary>Independent resource registry (invariant A7): a business row that is not registered here is never a valid protected resource.</summary>
public sealed class AuthorityResource
{
    public Guid AuthorityResourceId { get; set; }

    public Guid OrganizationId { get; set; }

    public string ResourceTypeName { get; set; } = string.Empty;

    public Guid ResourceEntityId { get; set; }

    public string ResourceLifecycleState { get; set; } = ResourceLifecycleStates.Active;

    /// <summary>For form_record resources the registered form definition; for record_share resources the record. Otherwise null.</summary>
    public Guid? ParentResourceEntityId { get; set; }

    public Guid RegisteredBySecurityCommandId { get; set; }

    public DateTimeOffset ResourceRegisteredOn { get; set; }
}

public static class ResourceLifecycleStates
{
    public const string Registered = "Registered";
    public const string Active = "Active";
    public const string Revoked = "Revoked";
    public const string Quarantined = "Quarantined";

    /// <summary>C10 M1-WP1: a share that has passed its expiry time. Terminal state; cannot return to Active.</summary>
    public const string Expired = "Expired";

    /// <summary>C10 M1-WP1: a share invalidated due to upstream revocation, narrowing, path loss or migration. Terminal state.</summary>
    public const string Invalidated = "Invalidated";

    /// <summary>
    /// Phase C16 (OD-AI-10, DR-C7-1): a form_record registration that never received accepted content (revision 0) and was abandoned by
    /// the <c>AbandonRecordRegistration</c> transition. Terminal: excluded from every catalogue and permission; a later resumption of the
    /// same creation or import is refused with <c>RECORD_REGISTRATION_ABANDONED</c>.
    /// </summary>
    public const string Abandoned = "Abandoned";

    /// <summary>C10 M1-WP1: terminal states for shares that cannot transition back to Active.</summary>
    public static readonly IReadOnlySet<string> TerminalShareStates = new HashSet<string> { Expired, Invalidated };

    /// <summary>
    /// C16 (OD-AI-7): a form definition taken out of use by Archive (reversible by Unarchive). No record can be registered for it (create,
    /// child create, import); everything else about the form and its existing records stays as for an Active form.
    /// </summary>
    public const string Archived = "Archived";

    /// <summary>
    /// C16: whether <paramref name="resource"/> is a live registered resource: Active, or an Archived form definition (archive only stops new
    /// records). Record registration and import check <see cref="Archived"/> themselves.
    /// </summary>
    public static bool IsLive(AuthorityResource? resource) =>
        resource is not null && (resource.ResourceLifecycleState == Active || IsArchivedForm(resource));

    /// <summary>C16: an Archived form definition.</summary>
    public static bool IsArchivedForm(AuthorityResource? resource) =>
        resource is not null && resource.ResourceLifecycleState == Archived && resource.ResourceTypeName == ResourceTypeNames.FormDefinition;
}

/// <summary>SpiceDB object type names (spicedb.schema.zed) doubling as registry type names.</summary>
public static class ResourceTypeNames
{
    public const string Organization = "organization";
    public const string Team = "team";
    public const string FormDefinition = "form_definition";
    public const string FormRecord = "form_record";
    public const string RecordShare = "record_share";
    public const string FieldItem = "field_item";
    public const string DocumentItem = "document_item";
    public const string User = "user";
    public const string ProjectionStep = "projection_step";

    /// <summary>A field that must be application-encrypted (entity id = field definition id, parent = form definition id).</summary>
    public const string FieldProtectionRequirement = "field_protection_requirement";

    /// <summary>A field released from application encryption by an authorized downgrade (entity id = field definition id, parent = form). Amendment A1.</summary>
    public const string FieldProtectionRelease = "field_protection_release";

    /// <summary>A pending declassification of a field (entity id = field definition id, parent = form), consumed by the downgrade command. Amendment A1.</summary>
    public const string FieldReclassification = "field_reclassification";
}
