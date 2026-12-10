namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §5): the import error codes the Authority returns. The business API maps them unchanged; every code is
/// stable and carries no value, file name, item path or record content.
/// </summary>
public static class ImportErrorCodes
{
    /// <summary>403: <c>UpdateRecordImporters</c> named the actor as a subject to grant (OD-C13-2 A; the G25 precedent).</summary>
    public const string SelfGrantRefused = "IMPORT_SELF_GRANT_REFUSED";

    /// <summary>403: <c>import_records</c> or <c>create_record</c> is missing on at least one form of the import.</summary>
    public const string PermissionRequired = "IMPORT_PERMISSION_REQUIRED";

    /// <summary>404: no import authorization of this caller with this id or job (another user's, another organization's or none).</summary>
    public const string AuthorizationNotAvailable = "IMPORT_AUTHORIZATION_NOT_AVAILABLE";

    /// <summary>409: an approval for this job already exists with different inputs (approve once per job).</summary>
    public const string AuthorizationConflict = "IMPORT_AUTHORIZATION_CONFLICT";

    /// <summary>409: the authorization is bound to another session; Rebind (step-up) moves it to this one.</summary>
    public const string ResumeRequired = "IMPORT_RESUME_REQUIRED";

    /// <summary>409: the authorization was revoked (cancelled, failed, expired by the sweeper). Final.</summary>
    public const string AuthorizationRevoked = "IMPORT_AUTHORIZATION_REVOKED";

    /// <summary>410: the authorization's expiry has passed.</summary>
    public const string Expired = "IMPORT_EXPIRED";

    /// <summary>401: the presented session is not a live session of the caller (logout, expiry, revocation, another identity).</summary>
    public const string SessionInvalid = "IMPORT_SESSION_INVALID";

    /// <summary>409: a form's latest registered publication or its layout digest is not the approved one, or a publication is pending.</summary>
    public const string FormVersionChanged = "IMPORT_FORM_VERSION_CHANGED";

    /// <summary>422: a form has no Authority-registered publication (C-188) for the presented version.</summary>
    public const string FormVersionNotRegistered = "IMPORT_FORM_VERSION_NOT_REGISTERED";

    /// <summary>403: the owner team is not an active team of which the importer is an active member (approval or later).</summary>
    public const string OwnerNotAvailable = "IMPORT_OWNER_NOT_AVAILABLE";

    /// <summary>422: the approval request is malformed or exceeds the bounds (items, documents, depth, paths, digests).</summary>
    public const string ApprovalInvalid = "IMPORT_APPROVAL_INVALID";

    /// <summary>409: a derived record id is already registered or reserved by another import authorization.</summary>
    public const string RecordIdUnavailable = "IMPORT_RECORD_ID_UNAVAILABLE";

    /// <summary>409: a batch item is not in the approved set, or differs from its approved item (digest, record id, form, version, owner, parent).</summary>
    public const string ItemNotApproved = "IMPORT_ITEM_NOT_APPROVED";

    /// <summary>409: a child's parent item is not registered under the same authorization yet.</summary>
    public const string ParentNotRegistered = "IMPORT_PARENT_NOT_REGISTERED";

    /// <summary>422: a batch is empty, larger than the bound, or names an item or record twice.</summary>
    public const string BatchInvalid = "IMPORT_BATCH_INVALID";

    /// <summary>
    /// 409: content Prepare or Commit of a record registered under an import authorization, before its first content head, without a
    /// live authorization of that importer (revoked, expired, or another actor).
    /// </summary>
    public const string ContentNotAuthorized = "IMPORT_CONTENT_NOT_AUTHORIZED";

    /// <summary>
    /// Phase C16: 403: the caller may not request or decide import operator approvals (neither a Security Administrator nor an Organization
    /// Owner of the organization), or tried to approve or reject an approval they requested (two-person rule).
    /// </summary>
    public const string OperatorApprovalNotAllowed = "IMPORT_OPERATOR_APPROVAL_NOT_ALLOWED";

    /// <summary>Phase C16: 404: no import operator approval with this id in the organization.</summary>
    public const string OperatorApprovalNotFound = "IMPORT_OPERATOR_APPROVAL_NOT_FOUND";

    /// <summary>
    /// Phase C16: 409: an open approval of the same action (and job) already exists, or the approval is not in a state that permits the
    /// transition (decided, withdrawn, completed or expired).
    /// </summary>
    public const string OperatorApprovalConflict = "IMPORT_OPERATOR_APPROVAL_CONFLICT";

    /// <summary>Phase C16: 422: the approval request is malformed (unknown action, missing job or key version, reason not 10..500 characters).</summary>
    public const string OperatorApprovalInvalid = "IMPORT_OPERATOR_APPROVAL_INVALID";

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (owner decision, review M1): 422: the source is a partial package (its export withheld Protected document versions,
    /// as the Authority published them) and the approval does not carry the importer's acknowledgement of exactly its manifest digest
    /// (missing, or another digest). C13 ApproveImport and C17 ApproveImportIdentityMapping.
    /// </summary>
    public const string PartialSourceNotAcknowledged = "IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED";
}
