using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// Phase C16 (OD-AI-9; C16-AIR-01): the user-plane retention routes of the private Authority contract (delegated assertion). The disposition
/// routes are not here: only the retention worker's own credential reaches them (<see cref="RetentionWorkerHttpClient"/>).
/// </summary>
public sealed partial class AuthorityHttpClient : IRetentionAuthority
{
    private const string RetentionPath = "internal/v1/retention-purge-authorizations";
    private const string LegalHoldPath = "internal/v1/retention-legal-holds";

    public Task<AuthorityRetentionPurgeAuthorization> ProposeRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, string dispositionBasis, string scopeDigestHex,
        AuthorityRetentionScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Post, RetentionPath, user, new
        {
            organization_id = organizationId,
            retention_purge_authorization_id = retentionPurgeAuthorizationId,
            disposition_basis = dispositionBasis,
            authorization_scope_digest_hex = scopeDigestHex,
            scope_kind = scope.ScopeKind,
            form_definition_id = scope.FormDefinitionId,
            category_names = scope.CategoryNames,
            cutoffs = scope.Cutoffs,
        }, null, cancellationToken);
    }

    public Task<AuthorityRetentionPurgeAuthorization> DecideRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, bool approve, string? stepUpEvidence,
        AuthorityRetentionScope? expectedScope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/decide", user, new
        {
            organization_id = organizationId,
            decision = approve ? "Approve" : "Reject",
            step_up_evidence = stepUpEvidence,
            expected_scope = expectedScope is null ? null : new
            {
                scope_kind = expectedScope.ScopeKind,
                form_definition_id = expectedScope.FormDefinitionId,
                category_names = expectedScope.CategoryNames,
                cutoffs = expectedScope.Cutoffs,
            },
        }, null, cancellationToken);
    }

    public Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeApprovedScopeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Get, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/approved-scope?organization_id={organizationId:D}", user, null, null, cancellationToken);
    }

    public async Task<IReadOnlyList<AuthorityRetentionLegalHold>> GetRetentionLegalHoldsAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return await SendAsync<List<AuthorityRetentionLegalHold>>(HttpMethod.Get, $"{LegalHoldPath}?organization_id={organizationId:D}", user, null, null, cancellationToken).ConfigureAwait(false);
    }

    public Task<AuthorityRetentionPurgeAuthorization> WithdrawRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/withdraw", user, new { organization_id = organizationId }, null, cancellationToken);
    }

    public Task<AuthorityRetentionLegalHold> PlaceRetentionLegalHoldAsync(DelegatedUserContext user, Guid organizationId, Guid retentionLegalHoldId, string holdScopeName, Guid? formDefinitionId, Guid? formRecordId,
        string? stepUpEvidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRetentionLegalHold>(HttpMethod.Post, LegalHoldPath, user, new
        {
            organization_id = organizationId,
            retention_legal_hold_id = retentionLegalHoldId,
            hold_scope_name = holdScopeName,
            form_definition_id = formDefinitionId,
            form_record_id = formRecordId,
            step_up_evidence = stepUpEvidence,
        }, null, cancellationToken);
    }

    public Task<AuthorityRetentionLegalHold> ReleaseRetentionLegalHoldAsync(DelegatedUserContext user, Guid organizationId, Guid retentionLegalHoldId, string? stepUpEvidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityRetentionLegalHold>(HttpMethod.Post, $"{LegalHoldPath}/{retentionLegalHoldId:D}/release", user,
            new { organization_id = organizationId, step_up_evidence = stepUpEvidence }, null, cancellationToken);
    }
}
