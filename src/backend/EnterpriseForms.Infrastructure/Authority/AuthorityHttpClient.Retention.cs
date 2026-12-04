using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// Phase C16 (OD-AI-9): the retention purge routes of the private Authority contract. Proposal, decision and withdrawal carry the delegated
/// assertion; the disposition routes are called by the retention worker as the business workload without a user (no assertion header).
/// </summary>
public sealed partial class AuthorityHttpClient : IRetentionAuthority
{
    private const string RetentionPath = "internal/v1/retention-purge-authorizations";

    public Task<AuthorityRetentionPurgeAuthorization> ProposeRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, string dispositionBasis, string scopeDigestHex, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Post, RetentionPath, user,
            new { organization_id = organizationId, retention_purge_authorization_id = retentionPurgeAuthorizationId, disposition_basis = dispositionBasis, authorization_scope_digest_hex = scopeDigestHex }, null, cancellationToken);
    }

    public Task<AuthorityRetentionPurgeAuthorization> DecideRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, bool approve, string? stepUpEvidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/decide", user,
            new { organization_id = organizationId, decision = approve ? "Approve" : "Reject", step_up_evidence = stepUpEvidence }, null, cancellationToken);
    }

    public Task<AuthorityRetentionPurgeAuthorization> WithdrawRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/withdraw", user, new { organization_id = organizationId }, null, cancellationToken);
    }

    public Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Get, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}?organization_id={organizationId:D}", null, null, null, cancellationToken);

    public Task<AuthorityPurgeRecordResult> PurgeRecordContentAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityPurgeRecordResult>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/purge-record", null,
            new { organization_id = organizationId, form_record_id = formRecordId }, null, cancellationToken);

    public Task<AuthorityDisposeFieldHistoryResult> DisposeFieldHistoryAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fieldDefinitionId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityDisposeFieldHistoryResult>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/dispose-field-history", null,
            new { organization_id = organizationId, form_record_id = formRecordId, field_definition_id = fieldDefinitionId }, null, cancellationToken);
}
