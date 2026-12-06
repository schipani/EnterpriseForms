namespace EnterpriseForms.Contracts.Features;

// Phase C17 (OD-AI-15, OD-AI-16): the browser-facing /api/v1/migration-imports contract — import of a signed MigrationPackage (or
// FullTenantAuthorized) archive into the caller's organization: form definitions and their published versions, records with their history,
// and an Authority-approved identity mapping. Identifiers, codes and counts only, except the identity claims returned to the importer for the
// mapping review (read from the importer's own staged package; never stored as text by the server).

/// <summary>Completes the package upload: exactly <paramref name="ChunkCount"/> chunks of <paramref name="PackageBytes"/> bytes in total.</summary>
public sealed record CompleteMigrationPackageRequest(int ChunkCount, long PackageBytes);

/// <summary>A received package chunk (1-based; 4 MiB except the last).</summary>
public sealed record MigrationPackageChunkReceiptResponse(Guid MigrationImportJobId, int ChunkNumber, long ChunkBytes, IReadOnlyList<int> ReceivedChunkNumbers);

/// <summary>
/// One identity claim of the package and its mapping. <c>Usages</c>: <c>Owner</c> (a root record's owner: an approved mapping becomes an
/// ordinary ownership transfer under the importer's authority and needs an Organization Owner's approval), <c>ChildOwner</c> (reported only:
/// a child record is owned through its parent), <c>CreatedBy</c> and <c>RevisionActor</c> (provenance only). <c>TargetPrincipalId</c> null
/// means the claim is ignored (reported). <c>TargetAvailable</c> is the Authority's answer for the saved target (null when none).
/// </summary>
public sealed record MigrationIdentityClaimResponse(
    string PrincipalKind,
    Guid SourcePrincipalId,
    string? DisplayNameClaim,
    string? EmailAddressClaim,
    string? SubjectIdentifierClaim,
    IReadOnlyList<string> Usages,
    int RecordCount,
    Guid? TargetPrincipalId,
    bool? TargetAvailable);

public sealed record MigrationIdentityMappingResponse(Guid MigrationImportJobId, IReadOnlyList<MigrationIdentityClaimResponse> Claims, bool CallerMayApproveOwnerMappings, string ETag);

/// <summary>One mapping entry: a claim (kind and source id) and the target principal of the same kind in this organization, or null to ignore it.</summary>
public sealed record MigrationIdentityMappingEntry(string PrincipalKind, Guid SourcePrincipalId, Guid? TargetPrincipalId);

/// <summary>The complete mapping (If-Match): one entry per claim of the package.</summary>
public sealed record UpdateMigrationIdentityMappingRequest(IReadOnlyList<MigrationIdentityMappingEntry> Entries);

/// <summary>Approve the mapping (step-up; If-Match). Owner mappings need an Organization Owner.</summary>
/// <summary>
/// Approve the identity mapping (step-up; If-Match). BL-DOCSEC-01 DS-2a (owner decision, review M1): a partial package
/// (<c>WithheldDocumentCount</c> or <c>ExcludedChallengedRecordCount</c> above zero, owner decision C-255) is approved only with
/// <c>AcknowledgedPartialPackageManifestSha256Hex</c> equal to its <c>PackageManifestSha256Hex</c> (422 <c>IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED</c>; the Authority checks it against its own publication and
/// keeps it with the approval). Ignored for a complete package.
/// </summary>
public sealed record ApproveMigrationImportRequest(bool UseDevelopmentStepUp = false, string? AcknowledgedPartialPackageManifestSha256Hex = null);

/// <summary>
/// <c>ExcludedChallengedRecordCount</c> (job response): records the exporting organization left out of the package because a record access
/// challenge protected them (a count only, from the signed manifest; never an error). Above zero the package is partial (owner decision
/// C-255): it needs the same acknowledgement as a package with withheld documents and is never reported as complete.
/// <c>WithheldDocumentCount</c>, <c>PartialPackage</c> and <c>PackageManifestSha256Hex</c> (BL-DOCSEC-01 DS-2a review M1): the document
/// versions the package's signed manifest withheld (Protected content, level kept), whether the package is therefore partial (withheld
/// documents or excluded challenged records), and the
/// manifest digest its approval must acknowledge. Display hints; approval and execution decide from the verified package and the Authority. A
/// partial package's import is never complete (it ends <c>PartiallyCompleted</c>), and each record that lost documents is listed in
/// <c>Issues</c> with <c>MIGRATION_IMPORT_DOCUMENTS_WITHHELD</c>.
/// </summary>
/// <summary>One record or form that could not be imported (source identifier and a code; never a value).</summary>
public sealed record MigrationImportIssueResponse(Guid SourceEntityId, string Code);

public sealed record MigrationImportJobResponse(
    Guid MigrationImportJobId,
    string MigrationJobState,
    long MigrationJobRevision,
    string ETag,
    long PackageBytes,
    int ReceivedChunkCount,
    IReadOnlyList<int> ReceivedChunkNumbers,
    Guid? SourceOrganizationId,
    bool IsCrossOrganization,
    string? PackageIntent,
    int FormCount,
    int VersionCount,
    int RecordCount,
    int HistoryRevisionCount,
    int DocumentCount,
    int IdentityClaimCount,
    bool MappingSaved,
    DateTimeOffset? MappingApprovedOn,
    int ImportedFormCount,
    int PublishedVersionCount,
    int ImportedRecordCount,
    int ImportedRevisionCount,
    int AppliedOwnerCount,
    int IgnoredClaimCount,
    int FailedItemCount,
    int SkippedDocumentCount,
    int SkippedValueCount,
    int ExcludedChallengedRecordCount,
    string? LastErrorCode,
    DateTimeOffset CreatedOn,
    DateTimeOffset? TerminalOn,
    IReadOnlyList<MigrationImportIssueResponse> Issues,
    int WithheldDocumentCount = 0,
    bool PartialPackage = false,
    string? PackageManifestSha256Hex = null);

public sealed record MigrationImportJobPageResponse(IReadOnlyList<MigrationImportJobResponse> Jobs);
