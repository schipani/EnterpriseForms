using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Imports;

namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §5): the Authority-held import authorizations and their approved items. Reads are tracked: a change to a
/// returned row is written by the scope's commit. Nothing here is a security command and nothing advances an authorization revision.
/// </summary>
public interface IImportAuthorizationStore
{
    Task<ImportAuthorization?> FindAsync(Guid importAuthorizationId, CancellationToken cancellationToken);

    /// <summary>The authorization of one business import job (unique per organization and job).</summary>
    Task<ImportAuthorization?> FindByJobAsync(Guid organizationId, Guid importJobId, CancellationToken cancellationToken);

    void Add(ImportAuthorization authorization);

    void AddItems(IEnumerable<ImportAuthorizationItem> items);

    /// <summary>The approved items in ordinal order from <paramref name="offset"/> (at most <paramref name="limit"/>).</summary>
    Task<List<ImportAuthorizationItem>> GetItemsAsync(Guid importAuthorizationId, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>The approved items with the given paths (tracked; absent paths are absent).</summary>
    Task<List<ImportAuthorizationItem>> FindItemsByPathAsync(Guid importAuthorizationId, IReadOnlyCollection<string> itemPaths, CancellationToken cancellationToken);

    /// <summary>The approved items whose derived record id is one of <paramref name="formRecordIds"/> (tracked; any authorization of the organization).</summary>
    Task<List<ImportAuthorizationItem>> FindItemsByRecordAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken);

    Task<int> CountRegisteredItemsAsync(Guid importAuthorizationId, CancellationToken cancellationToken);

    Task<int> CountFirstContentItemsAsync(Guid importAuthorizationId, CancellationToken cancellationToken);

    /// <summary>Phase C17 (review C17-M7): persists a migration import's identity mapping approval (insert-only).</summary>
    void AddIdentityMappingApproval(ImportIdentityMappingApproval approval);

    /// <summary>The latest identity mapping approval of a migration import job (by approval time), or null (read-only).</summary>
    Task<ImportIdentityMappingApproval?> FindLatestIdentityMappingApprovalAsync(Guid organizationId, Guid migrationImportJobId, CancellationToken cancellationToken);

    /// <summary>C17 re-review 2 N-6: every identity mapping approval of the job (newest first).</summary>
    Task<List<ImportIdentityMappingApproval>> GetIdentityMappingApprovalsAsync(Guid organizationId, Guid migrationImportJobId, CancellationToken cancellationToken);

    /// <summary>The form's Registered publication with the highest version number (C-188 registry), or null (read-only).</summary>
    Task<FormVersionPublication?> FindLatestRegisteredPublicationAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken);

    /// <summary>Phase C16: one import operator approval (tracked), or null.</summary>
    Task<ImportOperatorApproval?> FindOperatorApprovalAsync(Guid importOperatorApprovalId, CancellationToken cancellationToken);

    /// <summary>Phase C16: the organization's import operator approvals, newest first (tracked; open only: stored Requested or Approved).</summary>
    Task<List<ImportOperatorApproval>> GetOperatorApprovalsAsync(Guid organizationId, bool openOnly, int limit, CancellationToken cancellationToken);

    void AddOperatorApproval(ImportOperatorApproval approval);
}
