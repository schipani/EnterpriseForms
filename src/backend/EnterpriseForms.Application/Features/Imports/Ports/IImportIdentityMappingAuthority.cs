using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Application.Features.Imports.Ports;

// Phase C17 (OD-AI-16): the business API's narrow port to the Authority identity-mapping decisions of a migration import. DTOs mirror the
// private Authority contract (AuthorizationAuthority.Contracts.V1.ImportIdentityMappingContracts, snake_case on the wire). Neither call is a
// security command or grants anything.

public static class AuthorityImportIdentityErrorCodes
{
    public const string TargetUnavailable = "IMPORT_IDENTITY_TARGET_UNAVAILABLE";
    public const string OwnerApprovalRequired = "IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED";
}

public sealed record AuthorityImportIdentityMappingTarget(string PrincipalKind, Guid TargetPrincipalId, bool IsOwnerMapping);

public sealed record AuthorityResolveImportIdentityMappingRequest(Guid OrganizationId, Guid MigrationImportJobId, IReadOnlyList<AuthorityImportIdentityMappingTarget> Targets);

public sealed record AuthorityImportIdentityTargetResolution(string PrincipalKind, Guid TargetPrincipalId, bool IsAvailable);

public sealed record AuthorityImportIdentityMappingResolution(IReadOnlyList<AuthorityImportIdentityTargetResolution> Targets, bool CallerMayApproveOwnerMappings, long AuthorizationRevision, Guid CorrelationId);

public sealed record AuthorityApproveImportIdentityMappingRequest(Guid OrganizationId, Guid MigrationImportJobId, string MappingDigestHex, IReadOnlyList<AuthorityImportIdentityMappingTarget> Targets, string? StepUpEvidence = null);

public sealed record AuthorityImportIdentityMappingApproval(Guid OrganizationId, Guid MigrationImportJobId, string MappingDigestHex, Guid ApprovedByUserId, DateTimeOffset ApprovedOn,
    int MappedTargetCount, int OwnerMappingCount, long AuthorizationRevision, Guid CorrelationId);

public interface IImportIdentityMappingAuthority
{
    Task<AuthorityImportIdentityMappingResolution> ResolveAsync(DelegatedUserContext user, AuthorityResolveImportIdentityMappingRequest request, CancellationToken cancellationToken);

    Task<AuthorityImportIdentityMappingApproval> ApproveAsync(DelegatedUserContext user, AuthorityApproveImportIdentityMappingRequest request, CancellationToken cancellationToken);
}
