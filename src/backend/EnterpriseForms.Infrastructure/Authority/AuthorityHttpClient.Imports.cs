using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports.Ports;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// Phase C13 WP1: the import-authorization calls of the private Authority contract (workload credential plus the user's assertion, except
/// the sweeper's workload revocation and evidence). Record registration is the RegisterImportedRecords security command, submitted through
/// <see cref="IAuthorizationAuthorityClient.SubmitSecurityCommandAsync"/>.
/// </summary>
public sealed partial class AuthorityHttpClient : IImportAuthorizationAuthority
{
    private const string ImportAuthorizations = "internal/v1/import-authorizations";

    public Task<AuthorityImportPermissionAnswer> CheckPermissionAsync(DelegatedUserContext user, AuthorityCheckImportPermissionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportPermissionAnswer>(HttpMethod.Post, ImportAuthorizations + "/permission", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportAuthorization> ApproveAsync(DelegatedUserContext user, AuthorityApproveImportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportAuthorization>(HttpMethod.Post, ImportAuthorizations + "/approve", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportAuthorization> CheckAsync(DelegatedUserContext user, Guid importAuthorizationId, AuthorityCheckImportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportAuthorization>(HttpMethod.Post, $"{ImportAuthorizations}/{importAuthorizationId:D}/check", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportAuthorization> RebindAsync(DelegatedUserContext user, Guid importAuthorizationId, AuthorityRebindImportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportAuthorization>(HttpMethod.Post, $"{ImportAuthorizations}/{importAuthorizationId:D}/rebind", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportRevocation> RevokeAsync(DelegatedUserContext user, AuthorityRevokeImportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportRevocation>(HttpMethod.Post, ImportAuthorizations + "/revoke", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportRevocation> RevokeAsWorkloadAsync(AuthorityRevokeImportRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityImportRevocation>(HttpMethod.Post, ImportAuthorizations + "/revoke", null, request, null, cancellationToken);

    public Task<AuthorityImportEvidence> GetEvidenceAsync(DelegatedUserContext user, AuthorityImportEvidenceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportEvidence>(HttpMethod.Post, ImportAuthorizations + "/evidence", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportEvidence> GetEvidenceAsWorkloadAsync(AuthorityImportEvidenceRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityImportEvidence>(HttpMethod.Post, ImportAuthorizations + "/evidence", null, request, null, cancellationToken);

    public Task<AuthorityRecordImporters> GetRecordImportersAsync(DelegatedUserContext user, RecordImportersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRecordImporters>(HttpMethod.Post, "internal/v1/record-importers", user, query, null, cancellationToken);
    }
}
