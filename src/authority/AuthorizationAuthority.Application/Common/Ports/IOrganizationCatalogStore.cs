using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;

namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>
/// Phase C14b (design §3.7): the organization catalogue heads, their commands and the immutable journalled bodies of every head revision
/// (tables organization_catalog_heads, organization_catalog_commands, organization_catalog_head_revisions). Reads are tracked: a change
/// to a returned row is written by the scope's commit. Callers hold the organization row lock for every mutation.
/// </summary>
public interface IOrganizationCatalogStore
{
    Task<List<OrganizationCatalogHead>> GetHeadsAsync(Guid organizationId, CancellationToken cancellationToken);

    void AddHead(OrganizationCatalogHead head);

    Task<OrganizationCatalogCommand?> FindCommandAsync(Guid organizationCatalogCommandId, CancellationToken cancellationToken);

    Task<OrganizationCatalogCommand?> FindCommandByIdempotencyKeyAsync(Guid organizationId, string idempotencyKey, CancellationToken cancellationToken);

    void AddCommand(OrganizationCatalogCommand command);

    /// <summary>The body a command wrote for one head key (its candidate, in force once the command is Committed).</summary>
    Task<OrganizationCatalogHeadRevision?> FindRevisionAsync(Guid organizationCatalogCommandId, string catalogTypeKey, CancellationToken cancellationToken);

    /// <summary>Every body written for one head revision number (several candidates may exist; at most one of a committed command).</summary>
    Task<List<OrganizationCatalogHeadRevision>> GetRevisionsAsync(Guid organizationId, string catalogTypeKey, long headRevision, CancellationToken cancellationToken);

    Task<List<OrganizationCatalogHeadRevision>> GetRevisionsOfCommandAsync(Guid organizationCatalogCommandId, CancellationToken cancellationToken);

    void AddRevision(OrganizationCatalogHeadRevision revision);

    /// <summary>Review M-3: the field manifests of every Registered publication of a form (C-188 registry; read-only).</summary>
    Task<List<string>> GetRegisteredFieldManifestsAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken);

    /// <summary>
    /// BL-LANG-01 (C-245): the organization's language pack entitlement (table organization_language_entitlements), tracked: a change to the
    /// returned row is written by the scope's commit. Null: no row, which means unrestricted (every supported language permitted, none awaiting).
    /// </summary>
    Task<OrganizationLanguageEntitlementRow?> GetLanguageEntitlementAsync(Guid organizationId, CancellationToken cancellationToken);

    void AddLanguageEntitlement(OrganizationLanguageEntitlementRow row);
}
