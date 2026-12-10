namespace AuthorizationAuthority.Domain.Features.Exports;

/// <summary>
/// Phase C12 WP1 (WP-0 §3.4, §3.8.1): the Authority-held export authorization of one business export job. Everything that decides what
/// an export may contain and who may retrieve it lives here, never in BusinessDb: the requester, the bound session, the scope and
/// record-set digests, the resolved record set, the deadlines, the revocation state and (once) the signed publication binding. It is
/// evidence, not a security command: creating or changing it never advances the organization authorization revision.
/// </summary>
public sealed class ExportAuthorization
{
    public Guid ExportAuthorizationId { get; set; }

    public Guid OrganizationId { get; set; }

    /// <summary>The business export job id, fixed by the business before the first Authority call (one authorization per job).</summary>
    public Guid ExportJobId { get; set; }

    public Guid RequestedByAuthorityUserId { get; set; }

    public Guid RequestedByIdentityBindingId { get; set; }

    /// <summary>The Authority session the authorization is currently bound to (resume rebinds it atomically).</summary>
    public Guid BoundAuthenticatedSessionId { get; set; }

    /// <summary>SHA-256 of the bound session's secret (the digest the business presents).</summary>
    public byte[] BoundSessionDigest { get; set; } = [];

    public DateTimeOffset SessionBoundOn { get; set; }

    public int SessionRebindCount { get; set; }

    public string ExportIntentName { get; set; } = string.Empty;

    public string ExportFormatName { get; set; } = string.Empty;

    public string ExportScopeKindName { get; set; } = string.Empty;

    public Guid? ScopeFormDefinitionId { get; set; }

    public bool RelatedRecordsIncluded { get; set; }

    public bool DocumentsIncluded { get; set; }

    /// <summary>Phase C17: the executed data-governance grant of a <c>FullTenantAuthorized</c> or <c>MigrationPackage</c> export (null for <c>AuthorizedProjection</c>).</summary>
    public Guid? DataGovernanceGrantId { get; set; }

    /// <summary>Phase C17: MigrationPackage with earlier accepted revisions (bound by the scope digest).</summary>
    public bool RecordHistoryIncluded { get; set; }

    /// <summary>Phase C17: challenged records left out of a governance export (a count only; challenges are never bypassed).</summary>
    public int ExcludedChallengedRecordCount { get; set; }

    /// <summary>Phase C17: true for the governance intents (content basis is the executed grant, never the requester's own access).</summary>
    public bool IsGovernance => DataGovernanceGrantId is not null;

    /// <summary>The selected field ids (sorted canonical JSON), or null for "all readable fields" (bound by the scope digest; checked at Bind).</summary>
    public string? SelectedFieldDefinitionIdsJson { get; set; }

    /// <summary>The IANA zone of date-time values chosen at submission (bound by the scope digest; the manifest must state it).</summary>
    public string PresentationIanaTimeZoneId { get; set; } = string.Empty;

    /// <summary>SHA-256 over the canonical request selection (ExportDigests.ScopeDigest).</summary>
    public byte[] ScopeDigest { get; set; } = [];

    /// <summary>SHA-256 over the sorted <c>formRecordId:formDefinitionId:committedOperationId</c> lines (§3.8.1).</summary>
    public byte[] RecordSetDigest { get; set; } = [];

    /// <summary>
    /// C12 review finding 9: SHA-256 over the caller's readable projection of every resolved record at resolution (complete or partial,
    /// the readable field items in the selection, the downloadable documents when requested). Bind recomputes it; any difference is a
    /// scope change and the export is invalidated (WP-0 §4: a loss invalidates).
    /// </summary>
    public byte[] ReadableProjectionDigest { get; set; } = [];

    public int ResolvedRecordCount { get; set; }

    /// <summary>The resolved record set (record, Authority-bound form, committed operation, content revision, Authority parent) as canonical JSON.</summary>
    public string ResolvedRecordsJson { get; set; } = "[]";

    /// <summary>Every form of the resolved set (export_records is re-checked on each of them at every Check).</summary>
    public string ExportFormDefinitionIdsJson { get; set; } = "[]";

    public long ResolvedAuthorizationRevision { get; set; }

    /// <summary>The earliest grant expiry over the set at resolution (null when no share the caller holds expires).</summary>
    public DateTimeOffset? ScopeExpiresOn { get; set; }

    public DateTimeOffset GenerationDeadlineOn { get; set; }

    public DateTimeOffset AuthorizedOn { get; set; }

    public DateTimeOffset? AuthorizationRevokedOn { get; set; }

    public string? AuthorizationRevocationReasonCode { get; set; }

    public string? AuthorizationRevokedByName { get; set; }

    /// <summary>SHA-256 over the canonical bind inputs (manifest digest, parts digest, content digest): an identical retry returns the stored result.</summary>
    public byte[]? PublicationRequestDigest { get; set; }

    /// <summary>SHA-256 of the manifest.json bytes, computed by the Authority from the bytes it received.</summary>
    public byte[]? PublishedManifestSha256 { get; set; }

    public byte[]? PublishedPartsDigest { get; set; }

    /// <summary>CSV only: SHA-256 of the delivered CSV bytes.</summary>
    public byte[]? PublishedContentSha256 { get; set; }

    /// <summary>The committed part list (sequence, attempt id, ciphertext SHA-256) as canonical JSON.</summary>
    public string? PublishedPartListJson { get; set; }

    /// <summary>The canonical signed statement bytes (ExportManifestStatement).</summary>
    public byte[]? PublishedStatementBytes { get; set; }

    /// <summary>The ES256 signature (64-byte IEEE P1363) over <see cref="PublishedStatementBytes"/>.</summary>
    public byte[]? PublishedStatementSignature { get; set; }

    public string? PublicationSigningKeyName { get; set; }

    public int? PublicationSigningKeyVersion { get; set; }

    public DateTimeOffset? PublishedOn { get; set; }

    /// <summary>The Authority-held end of the artifact's Ready lifetime (downloads are refused after it whatever BusinessDb says).</summary>
    public DateTimeOffset? ArtifactExpiresOn { get; set; }

    public int PublishedRecordCount { get; set; }

    public int PublishedDocumentCount { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a: the document versions the published manifest withholds, each re-verified at publication as Protected at its
    /// registration revision. Zero with a null list when nothing is withheld; a non-zero count marks the package partial (never full fidelity).
    /// </summary>
    public int PublishedWithheldDocumentCount { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: the withheld document versions as canonical JSON (identifiers, level, registration revision, reason), or null.</summary>
    public string? PublishedWithheldDocumentsJson { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a WP-D (C-255): the published document inventory the Authority verified at publication, bound once with it (guard
    /// trigger): included and withheld versions by head disposition (current: the version on the exported head; retained: an earlier
    /// version of an attachment still on the head; removed from head: any version of an attachment no longer on the head, review M1), and
    /// the SHA-256 of the canonical sorted version list (<c>ExportDocumentInventoryV1</c>). Null digest and zero counts before publication.
    /// </summary>
    public int PublishedIncludedCurrentDocumentCount { get; set; }

    public int PublishedIncludedRetainedDocumentCount { get; set; }

    public int PublishedIncludedRemovedDocumentCount { get; set; }

    public int PublishedWithheldCurrentDocumentCount { get; set; }

    public int PublishedWithheldRetainedDocumentCount { get; set; }

    public int PublishedWithheldRemovedDocumentCount { get; set; }

    public byte[]? PublishedDocumentInventorySha256 { get; set; }
}

/// <summary>Phase C12 WP1 (WP-0 §3.4, §3.9): a single-use, session-bound download authorization (5 minutes by default).</summary>
public sealed class ExportDownloadAuthorization
{
    public Guid ExportDownloadAuthorizationId { get; set; }

    public Guid ExportAuthorizationId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid DownloadAuthenticatedSessionId { get; set; }

    public byte[] DownloadSessionDigest { get; set; } = [];

    public DateTimeOffset DownloadAuthorizationIssuedOn { get; set; }

    public DateTimeOffset DownloadAuthorizationExpiresOn { get; set; }

    public DateTimeOffset? DownloadAuthorizationConsumedOn { get; set; }
}

public static class ExportIntents
{
    public const string AuthorizedProjection = "AuthorizedProjection";
    public const string FullTenantAuthorized = "FullTenantAuthorized";
    public const string MigrationPackage = "MigrationPackage";
}

public static class ExportFormats
{
    public const string JsonArchive = "JsonArchive";
    public const string Csv = "Csv";
}

public static class ExportScopeKinds
{
    /// <summary>Every record the Authority binds to one form and the caller can discover.</summary>
    public const string Form = "Form";

    /// <summary>An explicit list of at most 500 record ids, every one discoverable by the caller.</summary>
    public const string RecordList = "RecordList";

    /// <summary>Phase C17: every record of the organization (governance intents with an Organization-scoped grant only).</summary>
    public const string Organization = "Organization";
}

/// <summary>Who revoked an authorization.</summary>
public static class ExportRevokers
{
    public const string Requester = "Requester";
    public const string BusinessWorkload = "BusinessWorkload";
    public const string Authority = "Authority";
}

/// <summary>Reasons recorded when the Authority itself revokes an authorization.</summary>
public static class ExportRevocationReasons
{
    public const string ScopeChanged = "SCOPE_CHANGED";
    public const string PublicationConflict = "PUBLICATION_CONFLICT";
    public const string ManifestRejected = "MANIFEST_REJECTED";

    /// <summary>Phase C17: the export's data-governance grant was revoked (PB13-15).</summary>
    public const string GovernanceGrantRevoked = "GOVERNANCE_GRANT_REVOKED";
}
