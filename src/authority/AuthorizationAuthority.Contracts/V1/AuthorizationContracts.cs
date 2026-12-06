using System.Text.Json;
using System.Text.Json.Serialization;

namespace AuthorizationAuthority.Contracts.V1;

// Private internal contract (/internal/v1). Serialized with snake_case property names.
// Identity and tenant are resolved by the authority from the workload credential and the delegated user
// assertion; the organization_id in these DTOs is an assertion to check, never a source of truth.

public enum ResourceKind
{
    FormDefinition,
    FormRecord,
    FieldItem,
    DocumentItem,
    Team,
    Organization,
}

public enum RequestedAction
{
    Discover,
    Read,
    Edit,
    Download,
    Replace,
    Delegate,
    ManageAccess,
    TransferOwnership,
    DesignForm,
    CreateRecord,
    ManageOrganization,

    /// <summary>Organization-level security administration (SpiceDB <c>administer_security</c>: system administrators). Amendment A1 governance routes accept it alongside ManageOrganization.</summary>
    AdministerSecurity,

    /// <summary>Phase C7 M2 (OD-4): query the form's approved fields (SpiceDB <c>form_definition#query_fields</c>).</summary>
    QueryFields,

    /// <summary>C8 M4 (AC-8): read organization audit (SpiceDB <c>organization#view_audit</c>: Security Auditors). Grants no record content.</summary>
    ViewAudit,

    /// <summary>Phase C14b (§4F <c>organization.settings.view</c>): any member of the organization (the Authority's enabled identity binding; no SpiceDB relation).</summary>
    ViewOrganizationSettings,

    /// <summary>Phase C14b (§4F <c>organization.settings.manage</c>): SpiceDB <c>organization#manage_organization_settings</c> (organization owners only).</summary>
    ManageOrganizationSettings,

    /// <summary>Phase C14b (§4F <c>organization.catalog.manage</c>): SpiceDB <c>organization#manage_organization_catalog</c> (organization owners only).</summary>
    ManageOrganizationCatalog,

    /// <summary>Phase C14b (§4F <c>organization.localization.manage</c>): SpiceDB <c>organization#manage_organization_localization</c> (organization owners only).</summary>
    ManageOrganizationLocalization,

    /// <summary>Phase C16 (SD-2): SpiceDB <c>organization#view_security_summary</c> (organization owners and system administrators). Counts only.</summary>
    ViewSecuritySummary,

    /// <summary>Phase C16 (SD-3): SpiceDB <c>organization#view_security_incidents</c> (system administrators and security auditors). Read-only.</summary>
    ViewSecurityIncidents,
}

public sealed record ResourceRef(ResourceKind ResourceKind, Guid ResourceId);

public sealed record PermissionCheckRequest(
    Guid OrganizationId,
    ResourceRef Resource,
    RequestedAction RequestedAction,
    Guid? UnlockReference = null,
    long? MinimumContentRevision = null);

public sealed record PermissionDecision(
    bool Allowed,
    string? DenialReasonCode,
    long AuthorizationRevision,
    long ProjectionRevision,
    long? ContentRevision,
    Guid CorrelationId);

public sealed record PermissionCheckBatchRequest(IReadOnlyList<PermissionCheckRequest> Checks);

public sealed record PermissionCheckBatchResponse(IReadOnlyList<PermissionDecision> Decisions);

public sealed record DiscoverRecordsRequest(Guid OrganizationId, int PageSize, string? ContinuationToken = null);

public sealed record DiscoverResponse(IReadOnlyList<Guid> FormRecordIds, long AuthorizationRevision, string? ContinuationToken);

public enum SecurityCommandKind
{
    RegisterTeam,
    AddTeamMember,
    RemoveTeamMember,
    RegisterFormDefinition,
    RegisterRecord,
    TransferOwnership,
    CreateShare,
    UpdateShareScope,
    RevokeShare,
    GrantSystemRole,
    RevokeSystemRole,
    UpdateMandatoryPolicy,
    PublishFormSecurityRevision,
    UnlinkChildRecord,
    /// <summary>Grants or revokes the right to create records for an existing form (form_user edges). Never touches record ownership or shares.</summary>
    UpdateFormUsers,
    /// <summary>Declassifies a field to Public/Internal (organization owner or system administrator, governance approval reference required). Amendment A1.</summary>
    ReclassifyField,

    /// <summary>Phase C7 M2 (OD-3): records a published form version (number, canonical layout digest, field entries).</summary>
    RegisterPublishedFormVersion,

    /// <summary>Phase C7 M2 (AC-6): approves plaintext value search of one field (administer_security, step-up).</summary>
    ApproveFieldSearch,

    WithdrawFieldSearch,

    /// <summary>Phase C7 M2 (OD-4): grants/revokes the per-form field_searcher relation.</summary>
    UpdateFieldSearchers,

    /// <summary>C8 M2 (AC-7.1): grants organization_owner (with another owner's proposal) or designer. Owners only, step-up.</summary>
    GrantOrganizationRole,

    /// <summary>C8 M2 (AC-7.1): revokes organization_owner (with another owner's proposal) or designer. Never the last owner.</summary>
    RevokeOrganizationRole,

    /// <summary>C8 M2 (AC-7.1/7.2): first half of a two-owner change (grant/revoke owner, disable/enable an owner). Grants nothing.</summary>
    ProposeOrganizationOwnerChange,

    /// <summary>C8 M2 (AC-7.2): disables a membership (binding refused, sessions revoked, edges kept).</summary>
    DisableIdentityBinding,

    /// <summary>C8 M2 (AC-7.2): re-enables a disabled membership with its kept edges; grants nothing new.</summary>
    EnableIdentityBinding,

    /// <summary>C8 M2 (AC-7.4): records a request to add a person; only two operator approvals create the binding.</summary>
    RequestOrganizationMembership,

    /// <summary>C8 M2 (AC-7.5): an owner cancels a Pending membership request; it can never be approved afterwards.</summary>
    CancelOrganizationMembershipRequest,

    /// <summary>C8 M2 (AC-7.5): an owner edits a Pending request by atomically replacing it with a new request (new id, fresh expiry, no approval carried over).</summary>
    ReplaceOrganizationMembershipRequest,

    /// <summary>C-188 BF-1: records a form version the business is about to commit (before it commits); field search on the form fails closed until it is resolved.</summary>
    PrepareFormVersionPublication,

    /// <summary>C-188 BF-1: resolves the form's pending publication - Registered (from the staged manifest) or Abandoned (never committed).</summary>
    ResolveFormVersionPublication,

    /// <summary>Phase C12 (OD-C12-3 A): grants/revokes the per-form record_exporter relation (users only; administer_security, step-up, no self-grant).</summary>
    UpdateRecordExporters,

    /// <summary>Phase C13 (OD-C13-2 A): grants/revokes the per-form record_importer relation (users only; administer_security, step-up, no self-grant).</summary>
    UpdateRecordImporters,

    /// <summary>
    /// Phase C13 (OD-C13-4 B): registers up to 25 approved items of one live import authorization in one command (one authorization
    /// revision per batch); every item is planned with the unchanged RegisterRecord rules.
    /// </summary>
    RegisterImportedRecords,

    /// <summary>Phase C16 (OD-AI-7): takes a form out of use (no new records; existing records unchanged). Design on the form plus organization owner, step-up.</summary>
    ArchiveFormDefinition,

    /// <summary>Phase C16 (OD-AI-7): returns an archived form to use. Design on the form plus organization owner, step-up.</summary>
    UnarchiveFormDefinition,

    /// <summary>
    /// BL-DOCSEC-01 DS-1 (§9.4): changes the organization's permitted and minimum document security levels. Organization owner,
    /// step-up, If-Match on the policy revision; advances the authorization revision; the journal body holds previous and new values.
    /// </summary>
    UpdateDocumentSecurityPolicy,

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (§5.6): Secured → Protected with a new PIN (<see cref="DocumentPinCommandPayload"/>; resource = the record). Current
    /// record owner, step-up, the caller's own record unlock if challenged, If-Match on the registration revision; advances the revision and
    /// revokes the document's unlocks. The PIN never reaches the command row, its digest or the journal.
    /// </summary>
    ProtectDocument,

    /// <summary>BL-DOCSEC-01 DS-2a (§5.6): sets a new PIN (also leaves <c>PinResetRequired</c>); increments the credential revision.</summary>
    ChangeDocumentPin,

    /// <summary>BL-DOCSEC-01 DS-2a (§5.6): Protected → Secured; refused where the effective minimum is Protected or higher and for Sealed.</summary>
    UnprotectDocument,

    /// <summary>BL-DOCSEC-01 DS-2a (§5.4, §5.6): lifts one user's block for the document and resets that user's counters.</summary>
    ReadmitDocumentPinUser,
}

/// <summary>command_payload is validated against the exact command-specific schema in the authority; unknown fields are rejected.</summary>
public sealed record SecurityCommandRequest(
    Guid OrganizationId,
    SecurityCommandKind CommandKind,
    ResourceRef Resource,
    long ExpectedAuthorizationRevision,
    JsonElement CommandPayload,
    string? ChangeReason = null,
    Guid? ApprovalReference = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", CommandKind = ").Append(CommandKind)
            .Append(", Resource = ").Append(Resource)
            .Append(", ExpectedAuthorizationRevision = ").Append(ExpectedAuthorizationRevision)
            .Append(", CommandPayload = [redacted]")
            .Append(", ChangeReason = ").Append(ChangeReason)
            .Append(", ApprovalReference = ").Append(ApprovalReference);
        return true;
    }
}

public enum CommandStatus
{
    Pending,
    CommittedAwaitingProjection,
    Effective,
    Rejected,
    FailedReconciliation,
}

public enum ProjectionGateState
{
    Ready,
    AwaitingProjection,
    AwaitingArchive,
    Quarantined,
}

public sealed record OperationStatus(
    Guid CommandId,
    CommandStatus CommandStatus,
    long AuthorizationRevision,
    long? ProjectionRevision,
    ProjectionGateState ProjectionGateState,
    string? RejectionReasonCode,
    Guid CorrelationId);

// Typed command payloads (serialized into SecurityCommandRequest.CommandPayload).

public sealed record RegisterTeamPayload(Guid TeamId);

public sealed record TeamMemberPayload(Guid TeamId, Guid MemberUserId);

public sealed record RegisterFormDefinitionPayload(Guid FormDefinitionId, IReadOnlyList<Guid> FormUserUserIds, IReadOnlyList<Guid> FormUserTeamIds);

/// <summary>Delta of form_user subjects (create-record permission) for an existing form; independent of any form version.</summary>
/// <summary>Phase C16: payload of ArchiveFormDefinition and UnarchiveFormDefinition (the step-up evidence is stripped from the journalled payload).</summary>
public sealed record FormDefinitionLifecyclePayload(Guid FormDefinitionId, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("FormDefinitionId = ").Append(FormDefinitionId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

public sealed record UpdateFormUsersPayload(Guid FormDefinitionId, IReadOnlyList<Guid> GrantUserIds, IReadOnlyList<Guid> GrantTeamIds, IReadOnlyList<Guid> RevokeUserIds, IReadOnlyList<Guid> RevokeTeamIds);

/// <summary>
/// Records in the authority that a field must be application-encrypted from this protection policy revision on (the
/// designer's audited strengthening). It is the only basis on which the authority accepts workload reprotection
/// operations for that field; it creates no permission and touches no relationship.
/// </summary>
public sealed record PublishFormSecurityRevisionPayload(Guid FormDefinitionId, Guid FieldDefinitionId, string RequiredProtectionMode, long ProtectionPolicyRevision, string? FieldClassification = null);

/// <summary>The organization's data-protection policy as decided by its owner/system administrator; the authority keeps it for the reclassification and downgrade planners.</summary>
public sealed record UpdateMandatoryPolicyPayload(string MinimumFieldClassification, bool PlaintextInternalFieldsPermitted, bool PlaintextDowngradePermitted, bool PlaintextSearchPermitted = false);

/// <summary>Declassification of an encrypted field to Public or Internal; the approval reference identifies the governance decision and is journaled.</summary>
public sealed record ReclassifyFieldPayload(Guid FormDefinitionId, Guid FieldDefinitionId, string TargetClassification, string ApprovalReference);

/// <summary>One principal in a form's authoritative access state.</summary>
public sealed record FormAccessSubject(string SubjectKind, Guid SubjectId);

/// <summary>The authority's desired-state view of who may design and who may create records for a form, read behind the organization gate.</summary>
public sealed record FormAccessState(Guid FormDefinitionId, long AuthorizationRevision, long ProjectionRevision, IReadOnlyList<FormAccessSubject> Designers, IReadOnlyList<FormAccessSubject> FormUsers);

/// <summary>Top-level record: owner = actor or an eligible team. Child record (B-04): parent + relationship definition set, no owner edge; permissions derive from the parent.</summary>
/// <remarks>
/// C17 re-review 2 N-6: a migration import names its job and the package record the new record comes from; a later owner transfer of the
/// migration must name the same pair (the import provenance), so it applies only to that imported counterpart.
/// </remarks>
public sealed record RegisterRecordPayload(Guid FormRecordId, Guid FormDefinitionId, Guid? OwnerTeamId = null, Guid? ParentFormRecordId = null, Guid? FormRelationshipDefinitionId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? MigrationImportJobId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? MigrationSourceFormRecordId = null);

/// <summary>Removes the parent edge of a child record; the acting user becomes its owner (data preserved, no cascade delete).</summary>
public sealed record UnlinkChildRecordPayload(Guid FormRecordId, Guid ParentFormRecordId);

/// <summary>
/// G27: Transfer ownership requires step-up assurance. <c>StepUpEvidence</c> is the development-only synthetic marker
/// where the synthetic path is enabled; it is stripped from the journaled payload.
/// </summary>
/// <remarks>
/// Phase C17 (review C17-M7, C17-m11): a migration import's transfer names its job and the source claim being mapped; the Authority accepts it
/// only when the job's live identity mapping approval holds that claim as an owner-type entry with exactly this new owner, approved (with
/// step-up) by the same actor, who still holds organization_owner. That approval-time step-up is the assurance of the transfer; no new
/// step-up is presented. Absent fields: an ordinary transfer, which requires step-up.
/// </remarks>
public sealed record TransferOwnershipPayload(
    Guid FormRecordId,
    Guid? NewOwnerUserId,
    Guid? NewOwnerTeamId,
    string? StepUpEvidence = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? MigrationImportJobId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? SourcePrincipalKind = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? SourcePrincipalId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? SourceFormRecordId = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("FormRecordId = ").Append(FormRecordId)
            .Append(", NewOwnerUserId = ").Append(NewOwnerUserId)
            .Append(", NewOwnerTeamId = ").Append(NewOwnerTeamId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]")
            .Append(", MigrationImportJobId = ").Append(MigrationImportJobId)
            .Append(", SourcePrincipalKind = ").Append(SourcePrincipalKind)
            .Append(", SourcePrincipalId = ").Append(SourcePrincipalId)
            .Append(", SourceFormRecordId = ").Append(SourceFormRecordId);
        return true;
    }
}

/// <summary>
/// Creates a share with required human step-up and optional expiry. A non-owner must specify a single active Manager
/// parent. Only synthetic Development/Test accepts the development marker, which is excluded from committed evidence.
/// </summary>
public sealed record CreateSharePayload(Guid RecordShareId, Guid FormRecordId, Guid? RecipientUserId, Guid? RecipientTeamId,
    string RecipientRole, IReadOnlyList<Guid> FieldItemIds, string? StepUpEvidence = null, Guid? ParentRecordShareId = null,
    DateTimeOffset? ShareExpiresOn = null, IReadOnlyList<ShareDocumentEntry>? Documents = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("RecordShareId = ").Append(RecordShareId)
            .Append(", FormRecordId = ").Append(FormRecordId)
            .Append(", RecipientUserId = ").Append(RecipientUserId)
            .Append(", RecipientTeamId = ").Append(RecipientTeamId)
            .Append(", RecipientRole = ").Append(RecipientRole)
            .Append(", FieldItemIds = ").Append(FieldItemIds)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]")
            .Append(", ParentRecordShareId = ").Append(ParentRecordShareId)
            .Append(", ShareExpiresOn = ").Append(ShareExpiresOn)
            .Append(", Documents = ").Append(Documents);
        return true;
    }
}

/// <summary>
/// C10 WP8 (WP-0 Section 3.6): one shared document. View is required; download and replace each imply view. The share covers the
/// attachment's versions up to the one the Authority recorded as current when the share is granted.
/// </summary>
public sealed record ShareDocumentEntry(Guid FileAttachmentId, bool CanViewDocument, bool CanDownloadDocument, bool CanReplaceDocument);

/// <summary>
/// C10 M1-WP4: Updates the scope (fields, role, expiry) of an existing Active share with step-up and expected share
/// revision. Owner may update root shares; a non-owner must name their current committed parent Manager share.
/// Terminal/expired shares cannot be updated. StepUpEvidence is stripped from the journaled payload.
/// </summary>
public sealed record UpdateShareScopePayload(Guid RecordShareId, Guid FormRecordId, string RecipientRole,
    IReadOnlyList<Guid> FieldItemIds, long ExpectedShareRevision, string? StepUpEvidence = null,
    Guid? ParentRecordShareId = null, DateTimeOffset? ShareExpiresOn = null, IReadOnlyList<ShareDocumentEntry>? Documents = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("RecordShareId = ").Append(RecordShareId)
            .Append(", FormRecordId = ").Append(FormRecordId)
            .Append(", RecipientRole = ").Append(RecipientRole)
            .Append(", FieldItemIds = ").Append(FieldItemIds)
            .Append(", ExpectedShareRevision = ").Append(ExpectedShareRevision)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]")
            .Append(", ParentRecordShareId = ").Append(ParentRecordShareId)
            .Append(", ShareExpiresOn = ").Append(ShareExpiresOn)
            .Append(", Documents = ").Append(Documents);
        return true;
    }
}

/// <summary>
/// G27: Revoking a share requires step-up assurance. <c>StepUpEvidence</c> is the development-only synthetic marker
/// where the synthetic path is enabled; it is stripped from the journaled payload.
/// </summary>
public sealed record RevokeSharePayload(Guid RecordShareId, Guid FormRecordId, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("RecordShareId = ").Append(RecordShareId)
            .Append(", FormRecordId = ").Append(FormRecordId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

public static class RecipientRoles
{
    public const string Reader = "Reader";
    public const string Contributor = "Contributor";
    public const string Manager = "Manager";
}

/// <summary>
/// The Authority's error body. <c>Detail</c> is an English diagnostic only: callers decide by <c>ErrorCode</c> and the typed
/// fields, never by the text (C14 AC-C14-04/-06; C-235). The typed fields are present only on the errors that define them and are
/// omitted otherwise: <c>ConditionNumber</c> — the 1-based position of the refused condition of an indexed search
/// (<c>SEARCH_FIELD_NOT_ALLOWED</c>, <c>SEARCH_OPERATOR_NOT_SUPPORTED</c>); <c>LimitKind</c> — which caller-owned quantity hit its
/// limit (<c>SEARCH_VERIFICATION_LIMIT</c>: discoverable, items, results or time); <c>OwnedRecordCount</c> — how many active records
/// the person directly owns (<c>OWNS_RECORDS</c>, returned only to an organization owner allowed to administer that member; a count,
/// never record identifiers); <c>NotReadyReason</c> — why the Authority is not ready (<c>AUTHORITY_NOT_READY</c> from a closed organization
/// gate or an undelivered content checkpoint: <c>AwaitingProjection</c> or <c>AwaitingArchive</c>).
/// </summary>
public sealed record ErrorResponse(
    string ErrorCode,
    Guid CorrelationId,
    bool Retryable,
    string? Detail = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ConditionNumber = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LimitKind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? OwnedRecordCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NotReadyReason = null);
