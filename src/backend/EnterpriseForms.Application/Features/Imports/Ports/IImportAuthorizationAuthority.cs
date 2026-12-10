using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Application.Features.Imports.Ports;

// Phase C13 WP1 (WP-0 §3.4, §3.6, §5): the business API's narrow port to the Authority import-authorization service and the payloads of
// the two import security commands. Every decision is the Authority's: import_records (evaluated nowhere else), create_record, step-up,
// session binding, the bound digests and form versions, the approved item set, batched registration and the content guard. The business
// passes the user's assertion and its session digest and receives identifiers, digests, counts and Authority evidence. DTOs mirror the
// private Authority contract (AuthorizationAuthority.Contracts.V1.ImportContracts, snake_case on the wire). Approve, Check, Rebind, Revoke
// and Evidence change no authorization revision; RegisterImportedRecords is submitted through IAuthorizationAuthorityClient as an ordinary
// security command (one authorization revision per batch). The approved item set digest is the shared
// EnterpriseForms.Integrity.Imports.ImportApprovedItemSetV1. Item paths are structural identifiers (ImportApprovedItemSetV1.ItemPathPattern),
// never source values.

/// <summary>Owner subject kinds (Authority <c>ImportOwnerSubjectKinds</c>).</summary>
public static class AuthorityImportOwnerSubjectKinds
{
    public const string User = "User";
    public const string Team = "Team";
}

/// <summary>The Authority's import error codes (WP-0 §5); the business maps them unchanged.</summary>
public static class AuthorityImportErrorCodes
{
    public const string SelfGrantRefused = "IMPORT_SELF_GRANT_REFUSED";
    public const string PermissionRequired = "IMPORT_PERMISSION_REQUIRED";
    public const string AuthorizationNotAvailable = "IMPORT_AUTHORIZATION_NOT_AVAILABLE";
    public const string AuthorizationConflict = "IMPORT_AUTHORIZATION_CONFLICT";
    public const string ResumeRequired = "IMPORT_RESUME_REQUIRED";
    public const string AuthorizationRevoked = "IMPORT_AUTHORIZATION_REVOKED";
    public const string Expired = "IMPORT_EXPIRED";
    public const string SessionInvalid = "IMPORT_SESSION_INVALID";
    public const string FormVersionChanged = "IMPORT_FORM_VERSION_CHANGED";
    public const string FormVersionNotRegistered = "IMPORT_FORM_VERSION_NOT_REGISTERED";
    public const string OwnerNotAvailable = "IMPORT_OWNER_NOT_AVAILABLE";
    public const string ApprovalInvalid = "IMPORT_APPROVAL_INVALID";
    public const string RecordIdUnavailable = "IMPORT_RECORD_ID_UNAVAILABLE";
    public const string ItemNotApproved = "IMPORT_ITEM_NOT_APPROVED";
    public const string ParentNotRegistered = "IMPORT_PARENT_NOT_REGISTERED";
    public const string BatchInvalid = "IMPORT_BATCH_INVALID";
    public const string ContentNotAuthorized = "IMPORT_CONTENT_NOT_AUTHORIZED";

    /// <summary>BL-DOCSEC-01 DS-2a review M1: a partial package approved without the acknowledgement of exactly its manifest digest.</summary>
    public const string PartialSourceNotAcknowledged = "IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED";
}

public sealed record AuthorityImportFormVersion(Guid FormDefinitionId, Guid FormVersionId, string LayoutDigestHex);

public sealed record AuthorityImportDocumentEntry(int AttachmentOrdinal, int DocumentVersionNumber, Guid FileFieldDefinitionId, string ManifestSha256Hex, long DocumentSizeBytes);

public sealed record AuthorityImportApprovedItem(
    int RowNumber,
    string ItemPath,
    string? ParentItemPath,
    Guid FormDefinitionId,
    Guid FormVersionId,
    Guid FormRecordId,
    Guid? FormRelationshipDefinitionId,
    string ItemCandidateDigestHex,
    IReadOnlyList<AuthorityImportDocumentEntry> DocumentEntries);

/// <summary>ApproveImport (step-up). <c>Items</c> are in approval order (the item ordinal).</summary>
public sealed record AuthorityApproveImportRequest(
    Guid OrganizationId,
    string SessionDigestBase64,
    Guid ImportJobId,
    string DryRunDigestHex,
    string PartsDigestHex,
    string JobSeedDigestHex,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    IReadOnlyList<AuthorityImportFormVersion> FormVersions,
    IReadOnlyList<AuthorityImportApprovedItem> Items,
    string? StepUpEvidence = null,
    Guid? SourceExportAuthorizationId = null,
    string? SourceManifestSha256Hex = null,
    string? AcknowledgedPartialSourceManifestSha256Hex = null);

public sealed record AuthorityImportAuthorizedItem(
    int ItemOrdinal,
    int RowNumber,
    string ItemPath,
    string? ParentItemPath,
    Guid FormDefinitionId,
    Guid FormVersionId,
    Guid FormRecordId,
    Guid? ParentFormRecordId,
    Guid? FormRelationshipDefinitionId,
    string ItemCandidateDigestHex,
    IReadOnlyList<AuthorityImportDocumentEntry> DocumentEntries,
    bool Registered);

public sealed record AuthorityImportAuthorization(
    Guid ImportAuthorizationId,
    Guid ImportJobId,
    string DryRunDigestHex,
    string PartsDigestHex,
    string JobSeedDigestHex,
    string ApprovedItemSetDigestHex,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    IReadOnlyList<AuthorityImportFormVersion> FormVersions,
    int ApprovedItemCount,
    int ApprovedDocumentEntryCount,
    DateTimeOffset ApprovedOn,
    DateTimeOffset ExpiresOn,
    int SessionRebindCount,
    long AuthorizationRevision,
    IReadOnlyList<AuthorityImportAuthorizedItem> Items,
    Guid CorrelationId,
    int SourceWithheldDocumentCount = 0,
    string? AcknowledgedPartialSourceManifestSha256Hex = null,
    int SourceExcludedChallengedRecordCount = 0);

/// <summary>CheckImport from the bound session; <c>ItemPaths</c> (at most 100) selects the approved items returned.</summary>
public sealed record AuthorityCheckImportRequest(Guid OrganizationId, string SessionDigestBase64, IReadOnlyList<string>? ItemPaths = null);

public sealed record AuthorityRebindImportRequest(Guid OrganizationId, string SessionDigestBase64, string? StepUpEvidence = null);

public sealed record AuthorityRevokeImportRequest(Guid OrganizationId, Guid? ImportAuthorizationId, Guid? ImportJobId, string ReasonCode);

public sealed record AuthorityImportRevocation(Guid ImportAuthorizationId, Guid ImportJobId, DateTimeOffset RevokedOn, string ReasonCode, bool AlreadyRevoked, Guid CorrelationId);

/// <summary>GetImportEvidence by job only (one authorization per job); the caller compares the returned authorization id with the bound one.</summary>
public sealed record AuthorityImportEvidenceRequest(Guid OrganizationId, Guid ImportJobId, int Offset = 0, int Limit = 250);

public sealed record AuthorityImportAttachmentVersion(Guid AttachmentVersionItemId, int AttachmentVersionNumber);

public sealed record AuthorityImportItemEvidence(
    int ItemOrdinal,
    int RowNumber,
    string ItemPath,
    Guid FormRecordId,
    bool Registered,
    Guid? RegisteredBySecurityCommandId,
    long CommittedContentRevision,
    Guid? CommittedOperationId,
    bool FirstContentCommittedUnderImport,
    Guid? FirstContentOperationId,
    bool ContentHeadQuarantined,
    IReadOnlyList<AuthorityImportAttachmentVersion> AttachmentVersions,
    int? ApprovedDocumentEntryCount);

public sealed record AuthorityImportEvidence(
    Guid ImportAuthorizationId,
    Guid ImportJobId,
    Guid RequestedByUserId,
    DateTimeOffset ExpiresOn,
    DateTimeOffset? RevokedOn,
    string? RevocationReasonCode,
    int ApprovedItemCount,
    int RegisteredItemCount,
    int FirstContentCommittedItemCount,
    IReadOnlyList<AuthorityImportItemEvidence> Items,
    int? NextOffset,
    long AuthorizationRevision,
    long ContentIntegrityRevision,
    Guid CorrelationId,
    int SourceWithheldDocumentCount = 0,
    int SourceExcludedChallengedRecordCount = 0);

/// <summary>One item of a RegisterImportedRecords batch (must equal its approved item; a root of a team-owned import names the bound team).</summary>
public sealed record AuthorityImportedRecordRegistration(
    string ItemPath,
    Guid FormRecordId,
    Guid FormDefinitionId,
    Guid FormVersionId,
    string ItemCandidateDigestHex,
    Guid? ParentFormRecordId = null,
    Guid? FormRelationshipDefinitionId = null,
    Guid? OwnerTeamId = null);

/// <summary>
/// The payload of <see cref="SecurityCommandKind.RegisterImportedRecords"/> (resource: the organization; 1..25 items; attempt 1..1000, part
/// of the business idempotency key so a refused attempt is retried with the next number).
/// </summary>
/// <remarks>
/// Phase C14b (OD-C14b-4 A, WP-0 §3.7.3): <c>CatalogPolicyFence</c> — the committed revisions of the organization catalogue heads the
/// execution-time validation used (option heads of the import's forms and the interpretation <c>TIME_ZONE</c>); the Authority refuses the
/// batch when one advanced (<c>CATALOG_POLICY_CHANGED</c>). Omitted from the payload when null.
/// </remarks>
public sealed record AuthorityRegisterImportedRecordsPayload(Guid ImportAuthorizationId, int AttemptNumber, string SessionDigestBase64, IReadOnlyList<AuthorityImportedRecordRegistration> Items,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Common.Authority.CatalogPolicyFenceEntry>? CatalogPolicyFence = null);

/// <summary>The payload of <see cref="SecurityCommandKind.UpdateRecordImporters"/> (resource: the form; users only; step-up; no self-grant).</summary>
public sealed record AuthorityUpdateRecordImportersPayload(Guid FormDefinitionId, IReadOnlyList<Guid> GrantUserIds, IReadOnlyList<Guid> RevokeUserIds, string? StepUpEvidence = null);

public sealed record RecordImportersQuery(Guid OrganizationId, Guid FormDefinitionId);

/// <summary>Phase C13 WP2: import_records and create_record on every named form (before an approval exists).</summary>
public sealed record AuthorityCheckImportPermissionRequest(Guid OrganizationId, IReadOnlyList<Guid> FormDefinitionIds);

public sealed record AuthorityImportPermissionAnswer(bool Allowed, long AuthorizationRevision, Guid CorrelationId);

public sealed record AuthorityRecordImporters(Guid FormDefinitionId, IReadOnlyList<Guid> UserIds, long AuthorizationRevision, Guid CorrelationId);

public interface IImportAuthorizationAuthority
{
    /// <summary>Phase C13 WP2: one 403 IMPORT_PERMISSION_REQUIRED unless import_records and create_record are held on every named form.</summary>
    Task<AuthorityImportPermissionAnswer> CheckPermissionAsync(DelegatedUserContext user, AuthorityCheckImportPermissionRequest request, CancellationToken cancellationToken);

    /// <summary>ApproveImport (step-up); an identical replay for the job returns the same authorization.</summary>
    Task<AuthorityImportAuthorization> ApproveAsync(DelegatedUserContext user, AuthorityApproveImportRequest request, CancellationToken cancellationToken);

    Task<AuthorityImportAuthorization> CheckAsync(DelegatedUserContext user, Guid importAuthorizationId, AuthorityCheckImportRequest request, CancellationToken cancellationToken);

    /// <summary>RebindImportSession (step-up): binds the authorization to this session (one bounded extension).</summary>
    Task<AuthorityImportAuthorization> RebindAsync(DelegatedUserContext user, Guid importAuthorizationId, AuthorityRebindImportRequest request, CancellationToken cancellationToken);

    Task<AuthorityImportRevocation> RevokeAsync(DelegatedUserContext user, AuthorityRevokeImportRequest request, CancellationToken cancellationToken);

    /// <summary>The sweeper's revoke-only call: the business workload credential alone, no user.</summary>
    Task<AuthorityImportRevocation> RevokeAsWorkloadAsync(AuthorityRevokeImportRequest request, CancellationToken cancellationToken);

    Task<AuthorityImportEvidence> GetEvidenceAsync(DelegatedUserContext user, AuthorityImportEvidenceRequest request, CancellationToken cancellationToken);

    /// <summary>Evidence for sweeper reports: the business workload credential alone, no user.</summary>
    Task<AuthorityImportEvidence> GetEvidenceAsWorkloadAsync(AuthorityImportEvidenceRequest request, CancellationToken cancellationToken);

    /// <summary>The users holding the form's record_importer relation (security administrators only).</summary>
    Task<AuthorityRecordImporters> GetRecordImportersAsync(DelegatedUserContext user, RecordImportersQuery query, CancellationToken cancellationToken);
}
