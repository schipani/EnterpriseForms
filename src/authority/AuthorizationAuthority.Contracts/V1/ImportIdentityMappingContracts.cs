namespace AuthorizationAuthority.Contracts.V1;

// Phase C17 (OD-AI-16): Authority resolution and approval of a migration import's identity mapping. A package carries user and team
// references only as claims of the source organization; the importer maps each claim to an existing active principal of the target
// organization (or ignores it). The Authority decides whether every target is an active principal of the organization and records the
// approval (step-up; owner-type mappings need an Organization Owner) on the non-gating audit stream. Neither call is a security command,
// grants anything or changes the authorization revision: an approved owner mapping becomes an ordinary TransferOwnership command later,
// under the importer's own authority.

/// <summary>Target principal kinds of an identity mapping.</summary>
public static class ImportIdentityPrincipalKinds
{
    public const string User = "User";
    public const string Team = "Team";
}

/// <summary>One mapped target: the principal kind and id in the importing organization, and whether it receives ownership (owner-type).</summary>
public sealed record ImportIdentityMappingTarget(string PrincipalKind, Guid TargetPrincipalId, bool IsOwnerMapping);

/// <summary>Resolve (read-only): is every target an active principal of the organization; may the caller approve owner-type mappings?</summary>
public sealed record ResolveImportIdentityMappingRequest(Guid OrganizationId, Guid MigrationImportJobId, IReadOnlyList<ImportIdentityMappingTarget> Targets);

public sealed record ImportIdentityTargetResolution(string PrincipalKind, Guid TargetPrincipalId, bool IsAvailable);

public sealed record ImportIdentityMappingResolution(IReadOnlyList<ImportIdentityTargetResolution> Targets, bool CallerMayApproveOwnerMappings, long AuthorizationRevision, Guid CorrelationId);

/// <summary>
/// Approve (step-up): binds the mapping digest (computed by the business over the complete mapping) to the job and the approver. Every target
/// must be available; owner-type targets require the approver to be an Organization Owner (<c>IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED</c>).
/// </summary>
public sealed record ApproveImportIdentityMappingRequest(Guid OrganizationId, Guid MigrationImportJobId, string MappingDigestHex, IReadOnlyList<ImportIdentityMappingTarget> Targets, string? StepUpEvidence = null);

public sealed record ImportIdentityMappingApproval(
    Guid OrganizationId,
    Guid MigrationImportJobId,
    string MappingDigestHex,
    Guid ApprovedByUserId,
    DateTimeOffset ApprovedOn,
    int MappedTargetCount,
    int OwnerMappingCount,
    long AuthorizationRevision,
    Guid CorrelationId);
