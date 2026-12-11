using System.Text.Json.Serialization;

namespace AuthorizationAuthority.Contracts.V1;

// Phase C17 (OD-AI-16; review C17-M7): Authority resolution and approval of a migration import's identity mapping. A package carries user and
// team references only as claims of the source organization; the importer maps each claim to an existing active principal of the target
// organization (or ignores it). The Authority decides whether every target is an active principal of the organization, persists the approved
// per-claim mapping bound to the Authority-published package (step-up; owner-type entries need an Organization Owner) and later accepts a
// migration import's TransferOwnership only for an owner-type entry of that approval. Neither call is a security command, grants anything or
// changes the authorization revision.

/// <summary>Target principal kinds of an identity mapping.</summary>
public static class ImportIdentityPrincipalKinds
{
    public const string User = "User";
    public const string Team = "Team";
}

/// <summary>
/// One mapped target: the principal kind and id in the importing organization, whether it receives ownership (owner-type), and the source
/// claim it maps (required for approval; the persisted mapping is keyed by it).
/// </summary>
public sealed record ImportIdentityMappingTarget(
    string PrincipalKind,
    Guid TargetPrincipalId,
    bool IsOwnerMapping,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourcePrincipalKind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SourcePrincipalId = null);

/// <summary>Resolve (read-only): is every target an active principal of the organization; may the caller approve owner-type mappings?</summary>
public sealed record ResolveImportIdentityMappingRequest(Guid OrganizationId, Guid MigrationImportJobId, IReadOnlyList<ImportIdentityMappingTarget> Targets);

public sealed record ImportIdentityTargetResolution(string PrincipalKind, Guid TargetPrincipalId, bool IsAvailable);

public sealed record ImportIdentityMappingResolution(IReadOnlyList<ImportIdentityTargetResolution> Targets, bool CallerMayApproveOwnerMappings, long AuthorizationRevision, Guid CorrelationId);

/// <summary>
/// Approve (step-up): persists the mapping for the job, bound to the Authority-published package (<c>SourceExportAuthorizationId</c> and its
/// published <c>PackageManifestSha256Hex</c>), which must be of this organization or a governance package whose target is this organization
/// with the target approval recorded. Every target must be available and every entry names its source claim once; owner-type entries require
/// the approver to be an Organization Owner (<c>IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED</c>); the approver needs the designer role (a migration
/// import creates forms).
/// <para>
/// BL-DOCSEC-01 DS-2a (owner decisions, review M1 and C-255): when the package withheld document versions (the export's published withheld
/// count) or left challenged records out (the export's own excluded challenged record count), <c>AcknowledgedPartialPackageManifestSha256Hex</c>
/// must be exactly <c>PackageManifestSha256Hex</c> (422 <c>IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED</c>); otherwise it must be absent. The
/// approval keeps both counts and the acknowledgement.
/// </para>
/// </summary>
public sealed record ApproveImportIdentityMappingRequest(
    Guid OrganizationId,
    Guid MigrationImportJobId,
    string MappingDigestHex,
    IReadOnlyList<ImportIdentityMappingTarget> Targets,
    string? StepUpEvidence = null,
    Guid? SourceExportAuthorizationId = null,
    string? PackageManifestSha256Hex = null,
    string? AcknowledgedPartialPackageManifestSha256Hex = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", MigrationImportJobId = ").Append(MigrationImportJobId)
            .Append(", MappingDigestHex = ").Append(MappingDigestHex)
            .Append(", Targets = ").Append(Targets)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]")
            .Append(", SourceExportAuthorizationId = ").Append(SourceExportAuthorizationId)
            .Append(", PackageManifestSha256Hex = ").Append(PackageManifestSha256Hex)
            .Append(", AcknowledgedPartialPackageManifestSha256Hex = ").Append(AcknowledgedPartialPackageManifestSha256Hex);
        return true;
    }
}

public sealed record ImportIdentityMappingApproval(
    Guid OrganizationId,
    Guid MigrationImportJobId,
    string MappingDigestHex,
    Guid ApprovedByUserId,
    DateTimeOffset ApprovedOn,
    int MappedTargetCount,
    int OwnerMappingCount,
    long AuthorizationRevision,
    Guid CorrelationId,
    Guid? ImportIdentityMappingApprovalId = null,
    DateTimeOffset? ApprovalExpiresOn = null,
    int SourceWithheldDocumentCount = 0,
    string? AcknowledgedPartialPackageManifestSha256Hex = null,
    int SourceExcludedChallengedRecordCount = 0);
