namespace AuthorizationAuthority.Domain.Features.Imports;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §5): the Authority-held approval of one business import job. Everything that decides what the import may
/// create lives here, never in BusinessDb: the importer, the bound session, the dry-run, parts and job-seed digests, the owner subject,
/// the form versions with their Authority layout digests, the expiry and the revocation state. It is evidence, not a security command:
/// creating, rebinding or revoking it never advances the organization authorization revision. The bound digests, the form versions and
/// the owner are write-once (database guard); a revocation is final; the expiry moves at most once, by at most the bounded extension.
/// </summary>
public sealed class ImportAuthorization
{
    public Guid ImportAuthorizationId { get; set; }

    public Guid OrganizationId { get; set; }

    /// <summary>The business import job id, fixed by the business before approval (one authorization per job).</summary>
    public Guid ImportJobId { get; set; }

    public Guid RequestedByAuthorityUserId { get; set; }

    public Guid RequestedByIdentityBindingId { get; set; }

    /// <summary>The Authority session the authorization is currently bound to (Rebind replaces it).</summary>
    public Guid BoundAuthenticatedSessionId { get; set; }

    /// <summary>SHA-256 of the bound session's secret (the digest the business presents).</summary>
    public byte[] BoundSessionDigest { get; set; } = [];

    public DateTimeOffset SessionBoundOn { get; set; }

    public int SessionRebindCount { get; set; }

    /// <summary>SHA-256 over the canonical approval request (without session and step-up): an identical replay returns this authorization.</summary>
    public byte[] ApprovalRequestDigest { get; set; } = [];

    /// <summary>The business dry-run digest (DynamicForms/ImportDryRun/v1), bound as presented.</summary>
    public byte[] DryRunDigest { get; set; } = [];

    /// <summary>The business parts digest of the staged source parts.</summary>
    public byte[] PartsDigest { get; set; } = [];

    /// <summary>SHA-256 of the sealed job seed.</summary>
    public byte[] JobSeedDigest { get; set; } = [];

    /// <summary>SHA-256 over the approved item lines (EnterpriseForms.Integrity.Imports.ImportApprovedItemSetV1), computed by the Authority.</summary>
    public byte[] ApprovedItemSetDigest { get; set; } = [];

    /// <summary><see cref="ImportOwnerKinds"/>: User (the importer) or Team (<see cref="OwnerTeamId"/>).</summary>
    public string OwnerSubjectKindName { get; set; } = ImportOwnerKinds.User;

    public Guid? OwnerTeamId { get; set; }

    /// <summary>The form versions with their Authority layout digests (canonical JSON, sorted by form id).</summary>
    public string ApprovedFormVersionsJson { get; set; } = "[]";

    public int ApprovedItemCount { get; set; }

    public int ApprovedDocumentEntryCount { get; set; }

    public long ApprovedAuthorizationRevision { get; set; }

    public DateTimeOffset ApprovedOn { get; set; }

    /// <summary>The expiry set at approval (immutable): <see cref="AuthorizationExpiresOn"/> is this, or this plus one bounded extension.</summary>
    public DateTimeOffset OriginalExpiresOn { get; set; }

    public DateTimeOffset AuthorizationExpiresOn { get; set; }

    /// <summary>When the single rebind extension was used (null until then; write-once).</summary>
    public DateTimeOffset? ExpiryExtendedOn { get; set; }

    public DateTimeOffset? AuthorizationRevokedOn { get; set; }

    public string? AuthorizationRevocationReasonCode { get; set; }

    public string? AuthorizationRevokedByName { get; set; }
}

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §3.6, §3.8): one approved item of an import authorization. Everything is write-once at approval; the
/// registration stamp (the <c>RegisterImportedRecords</c> command that registered the item's record) and the first-content stamp (the
/// content operation whose commit created the record's first content head under this authorization) are each written once, from null.
/// The derived record id is unique per organization, so a record is registered under at most one import authorization.
/// </summary>
public sealed class ImportAuthorizationItem
{
    public Guid ImportAuthorizationItemId { get; set; }

    public Guid ImportAuthorizationId { get; set; }

    public Guid OrganizationId { get; set; }

    /// <summary>The position of the item in the approval request (0-based, contiguous).</summary>
    public int ItemOrdinal { get; set; }

    public int SourceRowNumber { get; set; }

    public string ItemPath { get; set; } = string.Empty;

    public string? ParentItemPath { get; set; }

    public Guid FormDefinitionId { get; set; }

    public Guid FormVersionId { get; set; }

    public Guid? FormRelationshipDefinitionId { get; set; }

    /// <summary>The record id the business derived from the job seed (registration must use exactly this id).</summary>
    public Guid DerivedFormRecordId { get; set; }

    /// <summary>For a child: the derived record id of the parent item (the parent must be registered under the same authorization first).</summary>
    public Guid? ParentFormRecordId { get; set; }

    /// <summary>HMAC-SHA-256 of the canonical mapped candidate under the seed-derived item key (32 bytes, as presented at approval).</summary>
    public byte[] ItemCandidateDigest { get; set; } = [];

    /// <summary>The ordered document entries (canonical JSON).</summary>
    public string DocumentEntriesJson { get; set; } = "[]";

    public int DocumentEntryCount { get; set; }

    public Guid? RegisteredBySecurityCommandId { get; set; }

    public DateTimeOffset? RecordRegisteredOn { get; set; }

    /// <summary>The content operation that committed the record's first content head under this authorization (null until then).</summary>
    public Guid? FirstContentOperationId { get; set; }

    public DateTimeOffset? FirstContentCommittedOn { get; set; }
}

public static class ImportOwnerKinds
{
    public const string User = "User";
    public const string Team = "Team";
}

/// <summary>Who revoked an import authorization.</summary>
public static class ImportRevokers
{
    public const string Requester = "Requester";
    public const string BusinessWorkload = "BusinessWorkload";
}
