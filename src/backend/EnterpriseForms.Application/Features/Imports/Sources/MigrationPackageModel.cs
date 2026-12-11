using System.Text.Json;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Integrity.Exports;

namespace EnterpriseForms.Application.Features.Imports.Sources;

// Phase C17 (docs/data-lifecycle/C17_MIGRATION_PACKAGE_FORMAT.md, lane L-MIGX): the parsed, verified content of a MigrationPackage (or
// FullTenantAuthorized) JsonArchive. Everything here is source-organization data: identifiers are the source organization's and confer
// nothing in the importing organization; principal references are claims. The reader produces it only after the ES256 statement, the
// manifest binding and every entry digest verified.

/// <summary>A principal reference of the source organization (a claim; never a key that grants anything).</summary>
public sealed record MigrationPrincipalClaim(string PrincipalKind, Guid SourcePrincipalId);

public sealed record MigrationFieldOption(Guid FieldOptionId, string OptionKey, string OptionDisplayText, int OptionSortOrder, bool IsActive);

public sealed record MigrationField(
    Guid FieldDefinitionId,
    string FieldKey,
    string FieldDisplayName,
    string? FieldDescription,
    string FieldDataType,
    string? FieldClassification,
    string? FieldProtectionMode,
    bool IsSearchable,
    string? LifecycleStatus,
    string? OptionSelectionMode,
    Guid? GroupDefinitionId,
    IReadOnlyList<MigrationFieldOption>? Options);

public sealed record MigrationGroup(Guid GroupDefinitionId, string GroupKey, string GroupDisplayName, string? LifecycleStatus);

public sealed record MigrationRelationship(Guid FormRelationshipDefinitionId, string RelationshipDefinitionKey, string RelationshipDisplayName, Guid ChildFormDefinitionId, int MinimumChildCount, int MaximumChildCount, string? LifecycleStatus);

public sealed record MigrationVersionInfo(Guid FormVersionId, int VersionNumber, int LayoutSchemaVersion, DateTimeOffset? PublishedOn, string? ChangeReason, Guid? RestoredFromFormVersionId);

/// <summary><c>definitions/forms/{formDefinitionId}.json</c>.</summary>
public sealed record MigrationFormDefinition(
    int SchemaVersion,
    Guid FormDefinitionId,
    string FormDefinitionName,
    string? FormDefinitionDescription,
    string? NameSourceLanguageCode,
    string? VersionBehavior,
    string? LifecycleStatus,
    Guid? CurrentFormVersionId,
    IReadOnlyList<MigrationField> Fields,
    IReadOnlyList<MigrationGroup>? Groups,
    IReadOnlyList<MigrationRelationship>? Relationships,
    IReadOnlyList<MigrationVersionInfo> Versions);

/// <summary><c>definitions/versions/{formVersionId}.json</c>: the immutable published layout as a JSON value.</summary>
public sealed record MigrationVersionEntry(int SchemaVersion, Guid FormVersionId, Guid FormDefinitionId, int VersionNumber, int LayoutSchemaVersion, JsonElement Layout);

/// <summary>An exported child's link to its exported parent, from the child's own signed header (format revision 2).</summary>
public sealed record MigrationParentLink(Guid ParentFormRecordId, Guid FormRelationshipDefinitionId, long ListSortOrder);

/// <summary>
/// A document reference of a record entry (<c>records/*.json</c>: with its entry name, type, size and SHA-256) or of a history entry
/// (<c>history/*.json</c>: attachment, version and field only). BL-DOCSEC-01 DS-2a WP-D review M1: <paramref name="RemovedFromHead"/> is true
/// for a version of an attachment no longer on the source record's exported head (carried as evidence; never imported as a live attachment).
/// </summary>
public sealed record MigrationDocumentReference(Guid FileAttachmentId, int VersionNumber, Guid FieldDefinitionId, string? EntryName = null, string? ContentType = null, long? ByteLength = null, string? Sha256 = null,
    bool? RemovedFromHead = null);

/// <summary><c>records/{id}.json</c> schema 2 and <c>history/{id}/{revision}.json</c> (with provenance members).</summary>
public sealed record MigrationRecordEntry(
    int SchemaVersion,
    Guid FormRecordId,
    Guid FormDefinitionId,
    Guid FormVersionId,
    long ContentRevision,
    Guid CommittedOperationId,
    string? Projection,
    string? RecordStatus,
    DateTimeOffset? SubmittedOn,
    string? DateTimeTimeZone,
    IReadOnlyList<ExportRecordValueV1> Values,
    IReadOnlyList<Guid>? ChildFormRecordIds,
    IReadOnlyList<MigrationDocumentReference>? Documents,
    MigrationPrincipalClaim? OwnerClaim,
    MigrationPrincipalClaim? CreatedByClaim,
    MigrationParentLink? ParentLink,
    DateTimeOffset? AcceptedOn = null,
    MigrationPrincipalClaim? ActorClaim = null,
    string? ActorKind = null,
    int WithheldDocumentCount = 0);

public sealed record MigrationIdentityUser(Guid SourceUserId, string? DisplayNameClaim, string? EmailAddressClaim, string? SubjectIdentifierClaim = null);

public sealed record MigrationIdentityTeam(Guid SourceTeamId, string? TeamNameClaim);

/// <summary><c>identities/principals.json</c>.</summary>
public sealed record MigrationIdentities(int SchemaVersion, IReadOnlyList<MigrationIdentityUser> Users, IReadOnlyList<MigrationIdentityTeam> Teams);

/// <summary>One record of the package: its current revision, its earlier revisions (ascending) and its signed parent link.</summary>
public sealed record MigrationPackageRecord(MigrationRecordEntry Current, IReadOnlyList<MigrationRecordEntry> History, Guid? ParentFormRecordId, Guid? ParentRelationshipDefinitionId, long ListSortOrder);

/// <summary>
/// One document version whose bytes the package carries, verified against the signed manifest (entry, size, SHA-256). <see cref="FileName"/> is
/// the sanitized entry segment (customer data, passed only to the document pipeline); <see cref="ContentType"/> is the source's verified type,
/// passed as the declared type (the Worker's content sniffing decides). <see cref="HeadDisposition"/> is the signed manifest's head disposition
/// of the version (null, or <c>RemovedFromHead</c> for a version of an attachment no longer on the source record's exported head; BL-DOCSEC-01
/// DS-2a WP-D round-2 N1): such a version is never imported as a live document, whichever revision of the history references it.
/// </summary>
public sealed record MigrationDocumentVersion(Guid SourceAttachmentId, int VersionNumber, Guid FieldDefinitionId, string FileName, string ContentType, string Sha256Hex, long ByteLength, long DataOffset, int EntryIndex,
    string? HeadDisposition)
{
    /// <summary>True when the signed manifest classifies this version <c>RemovedFromHead</c>.</summary>
    public bool RemovedFromHead => HeadDisposition == ExportManifestJsonV1.HeadDispositionRemovedFromHead;
}

/// <summary>The verified package (in memory only; never stored).</summary>
public sealed record MigrationPackage(
    ExportManifestStatementV1 Statement,
    Guid? TargetOrganizationId,
    Guid? TargetApprovedByUserId,
    IReadOnlyList<MigrationFormDefinition> Forms,
    IReadOnlyDictionary<Guid, MigrationVersionEntry> Versions,
    IReadOnlyList<MigrationPackageRecord> Records,
    MigrationIdentities Identities,
    int DocumentCount,
    IReadOnlyDictionary<(Guid SourceAttachmentId, int VersionNumber), MigrationDocumentVersion> Documents,
    int ExcludedChallengedRecordCount = 0,
    IReadOnlyList<ExportManifestWithheldDocumentV1>? WithheldDocuments = null,
    bool RetainedVersionsComplete = false)
{
    public Guid SourceOrganizationId => Statement.OrganizationId;

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1: the document versions the signed manifest withheld (Protected content; level kept). Above zero the
    /// package is partial: its approval needs the acknowledgement of its manifest digest, and its import is never complete.
    /// </summary>
    public int WithheldDocumentCount => WithheldDocuments?.Count ?? 0;

    /// <summary>
    /// Owner decision C-255: a package is partial when it withheld document versions or left challenged records out
    /// (<see cref="ExcludedChallengedRecordCount"/>, the sealed governance block's count). Its approval needs the acknowledgement of its
    /// manifest digest, and its import is never complete.
    /// </summary>
    public bool IsPartial => WithheldDocumentCount > 0 || ExcludedChallengedRecordCount > 0;

    public int HistoryRevisionCount => Records.Sum(r => r.History.Count);

    // BL-DOCSEC-01 DS-2a WP-D round-2 N3: RetainedVersionsComplete is the signed manifest's governance marker (true only in a package the
    // Authority published after verifying its exact retained-version inventory, C-255). Without it a missing earlier version is never
    // accepted as a disposal: the importer reports the gap (MIGRATION_IMPORT_DOCUMENT_BYTES_MISSING).
}

/// <summary>What a migration package must be bound to: the importing organization and the pinned Authority export keys.</summary>
public sealed record MigrationPackageExpectations(Guid ImportingOrganizationId, Exports.Ports.AuthorityExportSigningKeys SigningKeys, IReadOnlyCollection<string> TrustedSealKeyFingerprints);

/// <summary>Package refusal codes (whole package; never a value).</summary>
public static class MigrationPackageErrorCodes
{
    public const string IntentNotSupported = "MIGRATION_PACKAGE_INTENT_NOT_SUPPORTED";
    public const string TargetOrganizationMismatch = "MIGRATION_PACKAGE_TARGET_MISMATCH";
    public const string CrossOrganizationNotApproved = "MIGRATION_PACKAGE_CROSS_ORGANIZATION_NOT_APPROVED";
}
