using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports.Ports;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>Phase C17 (OD-AI-16): the identity-mapping calls of the private Authority contract (workload credential plus the user's assertion).</summary>
public sealed partial class AuthorityHttpClient : IImportIdentityMappingAuthority
{
    private const string ImportIdentityMappings = "internal/v1/import-identity-mappings";

    Task<AuthorityImportIdentityMappingResolution> IImportIdentityMappingAuthority.ResolveAsync(DelegatedUserContext user, AuthorityResolveImportIdentityMappingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportIdentityMappingResolution>(HttpMethod.Post, ImportIdentityMappings + "/resolve", user, request, null, cancellationToken);
    }

    Task<AuthorityImportIdentityMappingApproval> IImportIdentityMappingAuthority.ApproveAsync(DelegatedUserContext user, AuthorityApproveImportIdentityMappingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportIdentityMappingApproval>(HttpMethod.Post, ImportIdentityMappings + "/approve", user, request, null, cancellationToken);
    }
}
