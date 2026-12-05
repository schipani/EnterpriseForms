using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// Phase C14b (design §3.7): the organization catalogue head calls of the private Authority contract (workload credential, plus the
/// delegated user assertion where one is given). No call signs anything; every decision (permission per head, body validation, digest,
/// multi-head compare-and-set, the commit point) is the Authority's.
/// </summary>
public sealed partial class AuthorityHttpClient : IOrganizationCatalogAuthority
{
    private const string OrganizationCatalogs = "internal/v1/organization-catalogs";

    public Task<AuthorityCatalogHeads> GetHeadsAsync(DelegatedUserContext? user, OrganizationCatalogHeadsQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogHeads>(HttpMethod.Post, OrganizationCatalogs + "/heads", user, query, null, cancellationToken);

    public Task<AuthorityCatalogHeadBody> GetHeadBodyAsync(DelegatedUserContext? user, OrganizationCatalogHeadBodyQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogHeadBody>(HttpMethod.Post, OrganizationCatalogs + "/head-body", user, query, null, cancellationToken);

    public Task<AuthorityCatalogCommand> PrepareCommandAsync(DelegatedUserContext user, PrepareOrganizationCatalogCommandRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityCatalogCommand>(HttpMethod.Post, OrganizationCatalogs + "/commands", user, request, idempotencyKey, cancellationToken);
    }

    public Task<AuthorityCatalogCommand> CommitCommandAsync(DelegatedUserContext? user, Guid organizationId, Guid organizationCatalogCommandId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogCommand>(HttpMethod.Post, $"{OrganizationCatalogs}/commands/{organizationCatalogCommandId:D}/commit", user, new CommandReference(organizationId), null, cancellationToken);

    public Task<AuthorityCatalogCommand> FinalizeCommandAsync(Guid organizationCatalogCommandId, FinalizeOrganizationCatalogCommandRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogCommand>(HttpMethod.Post, $"{OrganizationCatalogs}/commands/{organizationCatalogCommandId:D}/finalize", null, request, null, cancellationToken);

    public Task<AuthorityCatalogCommand> AbandonCommandAsync(Guid organizationCatalogCommandId, AbandonOrganizationCatalogCommandRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogCommand>(HttpMethod.Post, $"{OrganizationCatalogs}/commands/{organizationCatalogCommandId:D}/abandon", null, request, null, cancellationToken);

    public Task<AuthorityCatalogCommand> BlockCommandAsync(Guid organizationCatalogCommandId, BlockOrganizationCatalogCommandRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogCommand>(HttpMethod.Post, $"{OrganizationCatalogs}/commands/{organizationCatalogCommandId:D}/block", null, request, null, cancellationToken);

    public Task<AuthorityCatalogCommand> GetCommandAsync(DelegatedUserContext? user, Guid organizationId, Guid organizationCatalogCommandId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogCommand>(HttpMethod.Post, $"{OrganizationCatalogs}/commands/{organizationCatalogCommandId:D}/status", user, new CommandReference(organizationId), null, cancellationToken);

    public Task<AuthorityCatalogHead> ReportIntegrityMismatchAsync(ReportOrganizationCatalogMismatchRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogHead>(HttpMethod.Post, OrganizationCatalogs + "/mismatches", null, request, null, cancellationToken);

    public Task<AuthorityCatalogHeads> BootstrapHeadsAsync(BootstrapOrganizationCatalogueHeadsRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityCatalogHeads>(HttpMethod.Post, OrganizationCatalogs + "/bootstrap", null, request, null, cancellationToken);

    public Task<AuthorityLanguageEntitlementResult> EnableLanguagesAsync(DelegatedUserContext user, EnableOrganizationLanguagesRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityLanguageEntitlementResult>(HttpMethod.Post, OrganizationCatalogs + "/language-entitlement/enable", user, request, null, cancellationToken);
    }

    private sealed record CommandReference(Guid OrganizationId);
}
