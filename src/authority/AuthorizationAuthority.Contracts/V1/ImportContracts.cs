namespace AuthorizationAuthority.Contracts.V1;

// Phase C13 WP1 (WP-0 §3.4, §3.6, §3.8, §5) — the import-authorization service, the record_importer grant and the batched registration
// command. Private internal contract: business workload credential plus the delegated user assertion (revoke and evidence also accept
// the business workload alone). Approve, Check, Rebind, Revoke and Evidence are journaled evidence, never security commands, and never
// change the organization authorization revision; RegisterImportedRecords is one security command per batch. Item paths are structural
// identifiers chosen by the business (never source values): ^[A-Za-z0-9][A-Za-z0-9._~/-]{0,255}$.

/// <summary>Who owns the imported roots: the importer (<c>User</c>) or one team of which the importer is an active member (<c>Team</c>).</summary>
public static class ImportOwnerSubjectKinds
{
    public const string User = "User";
    public const string Team = "Team";
}

/// <summary>
/// Phase C13 (OD-C13-2 A): grants or revokes the per-form <c>record_importer</c> relation (import permission). Users only: a payload
/// naming teams is refused as an unknown member. Requires administer_security and step-up; a subject equal to the actor is refused
/// (<c>IMPORT_SELF_GRANT_REFUSED</c>). <c>StepUpEvidence</c> is stripped from the journaled payload. Grants nothing else.
/// </summary>
public sealed record UpdateRecordImportersPayload(Guid FormDefinitionId, IReadOnlyList<Guid> GrantUserIds, IReadOnlyList<Guid> RevokeUserIds, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("FormDefinitionId = ").Append(FormDefinitionId)
            .Append(", GrantUserIds = ").Append(GrantUserIds)
            .Append(", RevokeUserIds = ").Append(RevokeUserIds)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>The users holding a form's <c>record_importer</c> relation (desired state), for security administrators only.</summary>
/// <summary>
/// Phase C13 WP2 (WP-0 §3.3 "Who may start"): does the caller hold <c>import_records</c> and <c>create_record</c> on every named form (at most
/// 50)? Read-only, no authorization needed: the business asks it at job creation, at source completion and at the dry run, before any
/// approval exists. One 403 <c>IMPORT_PERMISSION_REQUIRED</c> for any missing permission; it never reports which.
/// </summary>
public sealed record CheckImportPermissionRequest(Guid OrganizationId, IReadOnlyList<Guid> FormDefinitionIds);

public sealed record ImportPermissionResult(bool Allowed, long AuthorizationRevision, Guid CorrelationId);

public sealed record RecordImportersRequest(Guid OrganizationId, Guid FormDefinitionId);

/// <summary>Users only; read behind the gate at one authorization revision; no revision change.</summary>
public sealed record RecordImportersResponse(Guid FormDefinitionId, IReadOnlyList<Guid> UserIds, long AuthorizationRevision, Guid CorrelationId);

/// <summary>One target form of an import with the version the dry run validated against and that version's Authority layout digest.</summary>
public sealed record ImportApprovedFormVersion(Guid FormDefinitionId, Guid FormVersionId, string LayoutDigestHex);

/// <summary>
/// One document version of an approved item (§3.8): the attachment (its ordinal within the item), the version number (strictly
/// increasing per attachment), the target file field, and the signed manifest's SHA-256 and size of the entry.
/// </summary>
public sealed record ImportDocumentEntry(int AttachmentOrdinal, int DocumentVersionNumber, Guid FileFieldDefinitionId, string ManifestSha256Hex, long DocumentSizeBytes);

/// <summary>
/// One approved item (§3.4): the source row number, the item path and (children) the parent item path, the target form and its
/// version, the record id derived from the job seed, (children) the relationship definition, the keyed item candidate digest and the
/// ordered document entries.
/// </summary>
public sealed record ImportApprovedItem(
    int RowNumber,
    string ItemPath,
    string? ParentItemPath,
    Guid FormDefinitionId,
    Guid FormVersionId,
    Guid FormRecordId,
    Guid? FormRelationshipDefinitionId,
    string ItemCandidateDigestHex,
    IReadOnlyList<ImportDocumentEntry> DocumentEntries);

/// <summary>
/// ApproveImport (step-up): binds the user, the session, the organization and the import job to the dry-run, parts and job-seed digests,
/// the owner subject, the form versions (checked against the Authority's registered publication and layout digest) and the approved
/// item set (at most 2,000 items). The order of <c>Items</c> is the approval order (item ordinal).
/// <para>
/// BL-DOCSEC-01 DS-2a (owner decision, review M1): an archive source names its export authorization and manifest digest
/// (<c>SourceExportAuthorizationId</c>, <c>SourceManifestSha256Hex</c>; the Authority checks the published digest). When that export withheld
/// document versions (its published withheld count) or left challenged records out (its own excluded challenged record count, owner decision
/// C-255), <c>AcknowledgedPartialSourceManifestSha256Hex</c> must be exactly that digest (422 <c>IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED</c>);
/// otherwise it must be absent. The authorization keeps both counts and the acknowledgement.
/// </para>
/// </summary>
public sealed record ApproveImportRequest(
    Guid OrganizationId,
    string SessionDigestBase64,
    Guid ImportJobId,
    string DryRunDigestHex,
    string PartsDigestHex,
    string JobSeedDigestHex,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    IReadOnlyList<ImportApprovedFormVersion> FormVersions,
    IReadOnlyList<ImportApprovedItem> Items,
    string? StepUpEvidence = null,
    Guid? SourceExportAuthorizationId = null,
    string? SourceManifestSha256Hex = null,
    string? AcknowledgedPartialSourceManifestSha256Hex = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", SessionDigestBase64 = ").Append(SessionDigestBase64)
            .Append(", ImportJobId = ").Append(ImportJobId)
            .Append(", DryRunDigestHex = ").Append(DryRunDigestHex)
            .Append(", PartsDigestHex = ").Append(PartsDigestHex)
            .Append(", JobSeedDigestHex = ").Append(JobSeedDigestHex)
            .Append(", OwnerSubjectKind = ").Append(OwnerSubjectKind)
            .Append(", OwnerTeamId = ").Append(OwnerTeamId)
            .Append(", FormVersions = ").Append(FormVersions)
            .Append(", Items = ").Append(Items)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]")
            .Append(", SourceExportAuthorizationId = ").Append(SourceExportAuthorizationId)
            .Append(", SourceManifestSha256Hex = ").Append(SourceManifestSha256Hex)
            .Append(", AcknowledgedPartialSourceManifestSha256Hex = ").Append(AcknowledgedPartialSourceManifestSha256Hex);
        return true;
    }
}

/// <summary>An approved item as the Authority holds it (returned by Check for the requested item paths).</summary>
public sealed record ImportAuthorizedItem(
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
    IReadOnlyList<ImportDocumentEntry> DocumentEntries,
    bool Registered);

/// <summary>The Authority-held import authorization (Approve, Check, Rebind).</summary>
public sealed record ImportAuthorizationResult(
    Guid ImportAuthorizationId,
    Guid ImportJobId,
    string DryRunDigestHex,
    string PartsDigestHex,
    string JobSeedDigestHex,
    string ApprovedItemSetDigestHex,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    IReadOnlyList<ImportApprovedFormVersion> FormVersions,
    int ApprovedItemCount,
    int ApprovedDocumentEntryCount,
    DateTimeOffset ApprovedOn,
    DateTimeOffset ExpiresOn,
    int SessionRebindCount,
    long AuthorizationRevision,
    IReadOnlyList<ImportAuthorizedItem> Items,
    Guid CorrelationId,
    int SourceWithheldDocumentCount = 0,
    string? AcknowledgedPartialSourceManifestSha256Hex = null,
    int SourceExcludedChallengedRecordCount = 0);

/// <summary>CheckImport: the caller's own live authorization from its bound session; <c>ItemPaths</c> (at most 100) selects the approved items returned.</summary>
public sealed record CheckImportRequest(Guid OrganizationId, string SessionDigestBase64, IReadOnlyList<string>? ItemPaths = null);

/// <summary>RebindImportSession (step-up): binds the authorization to the calling session of the same user (one bounded 24 h extension).</summary>
public sealed record RebindImportSessionRequest(Guid OrganizationId, string SessionDigestBase64, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", SessionDigestBase64 = ").Append(SessionDigestBase64)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>Revoke-only (cancel, failure, expiry): exactly one of the authorization id and the job id, and an upper-case reason code.</summary>
public sealed record RevokeImportRequest(Guid OrganizationId, Guid? ImportAuthorizationId, Guid? ImportJobId, string ReasonCode);

public sealed record ImportAuthorizationRevocation(Guid ImportAuthorizationId, Guid ImportJobId, DateTimeOffset RevokedOn, string ReasonCode, bool AlreadyRevoked, Guid CorrelationId);

/// <summary>
/// GetImportEvidence: approved items in ordinal order from <c>Offset</c> (at most <c>Limit</c> ≤ 250 per page). The authorization is always
/// found by its job (one authorization per job, unique on organization and job): no caller-supplied value selects the lookup (PR #99 CodeQL
/// <c>cs/user-controlled-bypass</c>, C-168 precedent). The caller compares the returned authorization id with the one it bound.
/// </summary>
public sealed record ImportEvidenceRequest(Guid OrganizationId, Guid ImportJobId, int Offset = 0, int Limit = 250);

/// <summary>An attachment version in the record's accepted head (the attachment version row's item id and its version number).</summary>
public sealed record ImportAttachmentVersionEvidence(Guid AttachmentVersionItemId, int AttachmentVersionNumber);

/// <summary>
/// One approved item, from Authority tables only: registered or not (and by which command), the accepted content head (revision 0 and
/// no operation when none), whether the first content head was committed under this import authorization by the importer, and the
/// attachment versions in the accepted head, and (seventh AI review F3) the item's approved document entry count (immutable, from the
/// approved item set), so the business never takes it from its own rows.
/// </summary>
public sealed record ImportItemEvidence(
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
    IReadOnlyList<ImportAttachmentVersionEvidence> AttachmentVersions,
    int ApprovedDocumentEntryCount);

public sealed record ImportEvidence(
    Guid ImportAuthorizationId,
    Guid ImportJobId,
    Guid RequestedByUserId,
    DateTimeOffset ExpiresOn,
    DateTimeOffset? RevokedOn,
    string? RevocationReasonCode,
    int ApprovedItemCount,
    int RegisteredItemCount,
    int FirstContentCommittedItemCount,
    IReadOnlyList<ImportItemEvidence> Items,
    int? NextOffset,
    long AuthorizationRevision,
    long ContentIntegrityRevision,
    Guid CorrelationId,
    int SourceWithheldDocumentCount = 0,
    int SourceExcludedChallengedRecordCount = 0);

/// <summary>
/// One item of a <c>RegisterImportedRecords</c> batch as the business presents it; every field must equal the approved item (the parent
/// record id is the approved parent item's record, already registered under the same authorization; the owner team is the bound team for
/// a root of a team-owned import and absent otherwise).
/// </summary>
public sealed record ImportedRecordRegistration(
    string ItemPath,
    Guid FormRecordId,
    Guid FormDefinitionId,
    Guid FormVersionId,
    string ItemCandidateDigestHex,
    Guid? ParentFormRecordId = null,
    Guid? FormRelationshipDefinitionId = null,
    Guid? OwnerTeamId = null);

/// <summary>
/// Phase C13 (OD-C13-4 B): a bounded batch (1..25 items) of one live import authorization, presented from the bound session. The
/// attempt number (1..1000) is part of the request (and of the business idempotency key), so a refused attempt is retried with the next
/// number; an item already registered under the same authorization is idempotent success. The resource is the organization.
/// <c>SessionDigestBase64</c> is never journaled.
/// </summary>
/// <remarks>
/// Phase C14b (OD-C14b-4 A, delta-review M5): <c>CatalogPolicyFence</c> names the organization catalogue head revisions the import execution
/// validated against (option heads and the interpretation TIME_ZONE); refused with 409 <c>CATALOG_POLICY_CHANGED</c> when one advanced. Each
/// imported record's content Prepare carries its own fence as well.
/// </remarks>
public sealed record RegisterImportedRecordsPayload(Guid ImportAuthorizationId, int AttemptNumber, string SessionDigestBase64, IReadOnlyList<ImportedRecordRegistration> Items, IReadOnlyList<CatalogPolicyFenceEntry>? CatalogPolicyFence = null);
