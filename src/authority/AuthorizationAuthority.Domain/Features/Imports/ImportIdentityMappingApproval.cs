namespace AuthorizationAuthority.Domain.Features.Imports;

/// <summary>
/// Phase C17 (OD-AI-16; review C17-M7): the Authority-held approval of one migration import's identity mapping. Insert-only: a changed
/// mapping is a new approval (the latest one of the job counts). It holds the complete per-claim mapping (source claim → target principal,
/// owner-type or not) bound to the Authority-published package it came from, the approver (who held <c>organization_owner</c> when it
/// contains owner-type entries) and the approval-time step-up. A later <c>TransferOwnership</c> of the migration import must name this job and
/// an owner-type entry of the latest live approval, performed by the same approver: the Authority refuses any transfer the approval does not
/// cover, so a business that flags an owner claim as non-owner gains nothing (that entry can never be used for ownership).
/// </summary>
public sealed class ImportIdentityMappingApproval
{
    public Guid ImportIdentityMappingApprovalId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid MigrationImportJobId { get; set; }

    /// <summary>SHA-256 of the business mapping (32 bytes), as the importer approved it.</summary>
    public byte[] MappingDigest { get; set; } = [];

    /// <summary>The Authority export authorization whose published package (manifest digest) the mapping belongs to.</summary>
    public Guid SourceExportAuthorizationId { get; set; }

    /// <summary>The published manifest SHA-256 (32 bytes) of that export.</summary>
    public byte[] PackageManifestSha256 { get; set; } = [];

    /// <summary>Canonical JSON of <see cref="ImportIdentityMappingApprovalEntry"/> entries (claims and targets only; no names or claim texts).</summary>
    public string ApprovedMappingJson { get; set; } = "[]";

    public int MappedTargetCount { get; set; }

    public int OwnerMappingCount { get; set; }

    public Guid ApprovedByAuthorityUserId { get; set; }

    public Guid ApprovedByIdentityBindingId { get; set; }

    public DateTimeOffset ApprovedOn { get; set; }

    public DateTimeOffset ApprovalExpiresOn { get; set; }

    /// <summary>
    /// C17 re-review 2 N-6: the owners of the package's records as the Authority held them in the source organization when the mapping
    /// was approved (canonical JSON: source record id → owner claims "User:id" / "Team:id"). A transfer is checked against this snapshot,
    /// not the live source graph, so a later change or offboarding of the source does not block it.
    /// </summary>
    public string SourceRecordOwnersJson { get; set; } = "{}";

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (owner decision, review M1): the document versions the package withheld, as the Authority published them for
    /// <see cref="SourceExportAuthorizationId"/> (<c>published_withheld_document_count</c>, read at approval). Above zero the package is partial.
    /// </summary>
    public int SourceWithheldDocumentCount { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (owner decision C-255): the challenged records the package's export left out (the Authority's own
    /// <c>excluded_challenged_record_count</c> of <see cref="SourceExportAuthorizationId"/>, which the sealed governance block must equal; read at
    /// approval). Above zero the package is partial, as for withheld documents.
    /// </summary>
    public int SourceExcludedChallengedRecordCount { get; set; }

    /// <summary>
    /// The approver's explicit acknowledgement that the package is partial: the manifest digest acknowledged, equal to
    /// <see cref="PackageManifestSha256"/>. Present exactly when <see cref="SourceWithheldDocumentCount"/> or
    /// <see cref="SourceExcludedChallengedRecordCount"/> is above zero.
    /// </summary>
    public byte[]? AcknowledgedPartialPackageManifestSha256 { get; set; }
}

/// <summary>One approved mapping entry: a source claim of the package and its target principal in the importing organization.</summary>
public sealed record ImportIdentityMappingApprovalEntry(string SourcePrincipalKind, Guid SourcePrincipalId, string TargetPrincipalKind, Guid TargetPrincipalId, bool IsOwnerMapping);
