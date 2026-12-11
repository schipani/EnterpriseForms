using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports.Ports;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>Phase C12 WP1: the export-authorization calls of the private Authority contract (workload credential plus, except for workload revocation and the signing keys, the user's assertion).</summary>
public sealed partial class AuthorityHttpClient : IExportAuthorizationAuthority
{
    private const string ExportAuthorizations = "internal/v1/export-authorizations";

    public Task<AuthorityExportScopeResolution> ResolveAsync(DelegatedUserContext user, AuthorityExportScopeRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportScopeResolution>(HttpMethod.Post, ExportAuthorizations + "/resolve", user, request, null, cancellationToken);

    /// <summary>
    /// The check purpose is chosen here, by trusted business code, as the Authority route: the Authority has one route per purpose and
    /// never reads a purpose from the body (CodeQL alert #10, C-168 precedent). Only the download route carries the download authorization id.
    /// </summary>
    public Task<AuthorityExportCheckResult> CheckAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityExportCheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var prefix = $"{ExportAuthorizations}/{exportAuthorizationId:D}/check/";
        if (request.Purpose == AuthorityExportCheckPurposes.Download)
        {
            if (request.ExportDownloadAuthorizationId is not { } downloadAuthorizationId)
            {
                throw new ArgumentException("a download check needs the download authorization id", nameof(request));
            }

            return SendAsync<AuthorityExportCheckResult>(HttpMethod.Post, prefix + "download", user,
                new { organization_id = request.OrganizationId, session_digest_base64 = request.SessionDigestBase64, export_download_authorization_id = downloadAuthorizationId }, null, cancellationToken);
        }

        var route = request.Purpose switch
        {
            AuthorityExportCheckPurposes.Generation => "generation",
            AuthorityExportCheckPurposes.Publication => "publication",
            AuthorityExportCheckPurposes.PublishedRead => "published-read",
            _ => throw new ArgumentException("unknown export check purpose", nameof(request)),
        };
        if (request.ExportDownloadAuthorizationId is not null)
        {
            throw new ArgumentException("only a download check carries a download authorization id", nameof(request));
        }

        return SendAsync<AuthorityExportCheckResult>(HttpMethod.Post, prefix + route, user,
            new { organization_id = request.OrganizationId, session_digest_base64 = request.SessionDigestBase64 }, null, cancellationToken);
    }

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

    public Task<AuthorityExportRetainedVersionInventory> GetRetainedVersionInventoryAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityExportRetainedVersionInventoryRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportRetainedVersionInventory>(HttpMethod.Post, $"{ExportAuthorizations}/{exportAuthorizationId:D}/retained-version-inventory", user, request, null, cancellationToken);

    public Task<AuthorityExportSigningKeys> GetSigningKeysAsync(CancellationToken cancellationToken) =>
        SendAsync<AuthorityExportSigningKeys>(HttpMethod.Get, ExportAuthorizations + "/signing-keys", null, null, null, cancellationToken);
}
