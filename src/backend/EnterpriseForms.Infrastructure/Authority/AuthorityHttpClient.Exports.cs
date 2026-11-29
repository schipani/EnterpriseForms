using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports.Ports;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>Phase C12 WP1: the export-authorization calls of the private Authority contract (workload credential plus, except for workload revocation and the signing keys, the user's assertion).</summary>
public sealed partial class AuthorityHttpClient : IExportAuthorizationAuthority
{
    private const string ExportAuthorizations = "internal/v1/export-authorizations";

    public Task<AuthorityExportScopeResolution> ResolveAsync(DelegatedUserContext user, AuthorityExportScopeRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportScopeResolution>(HttpMethod.Post, ExportAuthorizations + "/resolve", user, request, null, cancellationToken);

    public Task<AuthorityExportCheckResult> CheckAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityExportCheckRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportCheckResult>(HttpMethod.Post, $"{ExportAuthorizations}/{exportAuthorizationId:D}/check", user, request, null, cancellationToken);

    public Task<AuthorityExportPublication> BindPublicationAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityBindExportPublicationRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportPublication>(HttpMethod.Post, $"{ExportAuthorizations}/{exportAuthorizationId:D}/publication", user, request, null, cancellationToken);

    public Task<AuthorityExportDownloadAuthorizationIssued> IssueDownloadAuthorizationAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityIssueExportDownloadRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportDownloadAuthorizationIssued>(HttpMethod.Post, $"{ExportAuthorizations}/{exportAuthorizationId:D}/download-authorizations", user, request, null, cancellationToken);

    public Task<AuthorityExportDownloadAdmission> ConsumeDownloadAuthorizationAsync(DelegatedUserContext user, Guid exportAuthorizationId, Guid exportDownloadAuthorizationId, AuthorityConsumeExportDownloadRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportDownloadAdmission>(HttpMethod.Post, $"{ExportAuthorizations}/{exportAuthorizationId:D}/download-authorizations/{exportDownloadAuthorizationId:D}/consume", user, request, null, cancellationToken);

    public Task<AuthorityExportRevocation> RevokeAsync(DelegatedUserContext user, AuthorityRevokeExportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityExportRevocation>(HttpMethod.Post, ExportAuthorizations + "/revoke", user, request, null, cancellationToken);
    }

    public Task<AuthorityExportRevocation> RevokeAsWorkloadAsync(AuthorityRevokeExportRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportRevocation>(HttpMethod.Post, ExportAuthorizations + "/revoke", null, request, null, cancellationToken);

    public Task<AuthorityExportSigningKeys> GetSigningKeysAsync(CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportSigningKeys>(HttpMethod.Get, ExportAuthorizations + "/signing-keys", null, null, null, cancellationToken);
}
