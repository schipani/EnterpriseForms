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

public sealed record MigrationChildLink(Guid ChildFormRecordId, Guid FormRelationshipDefinitionId, long ListSortOrder);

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
    IReadOnlyList<ExportRecordDocumentV1>? Documents,
    MigrationPrincipalClaim? OwnerClaim,
    MigrationPrincipalClaim? CreatedByClaim,
    IReadOnlyList<MigrationChildLink>? ChildLinks,
    DateTimeOffset? AcceptedOn = null,
    MigrationPrincipalClaim? ActorClaim = null,
    string? ActorKind = null);

public sealed record MigrationIdentityUser(Guid SourceUserId, string? DisplayNameClaim, string? EmailAddressClaim);

public sealed record MigrationIdentityTeam(Guid SourceTeamId, string? TeamNameClaim);

/// <summary><c>identities/principals.json</c>.</summary>
public sealed record MigrationIdentities(int SchemaVersion, IReadOnlyList<MigrationIdentityUser> Users, IReadOnlyList<MigrationIdentityTeam> Teams);

/// <summary>One record of the package: its current revision, its earlier revisions (ascending) and its signed parent link.</summary>
public sealed record MigrationPackageRecord(MigrationRecordEntry Current, IReadOnlyList<MigrationRecordEntry> History, Guid? ParentFormRecordId, Guid? ParentRelationshipDefinitionId, long ListSortOrder);

/// <summary>The verified package (in memory only; never stored).</summary>
public sealed record MigrationPackage(
    ExportManifestStatementV1 Statement,
    Guid? TargetOrganizationId,
    Guid? TargetApprovedByUserId,
    IReadOnlyList<MigrationFormDefinition> Forms,
    IReadOnlyDictionary<Guid, MigrationVersionEntry> Versions,
    IReadOnlyList<MigrationPackageRecord> Records,
    MigrationIdentities Identities,
    int DocumentCount)
{
    public Guid SourceOrganizationId => Statement.OrganizationId;

    public int HistoryRevisionCount => Records.Sum(r => r.History.Count);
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
