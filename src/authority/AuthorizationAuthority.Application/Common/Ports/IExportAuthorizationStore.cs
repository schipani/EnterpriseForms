using AuthorizationAuthority.Domain.Features.Exports;

namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>
/// Phase C12 WP1 (WP-0 §3.4, §5): the Authority-held export authorizations and their single-use download authorizations. Reads are
/// tracked: a change to a returned row is written by the scope's commit. Nothing here is a security command and nothing advances an
/// authorization revision.
/// </summary>
public interface IExportAuthorizationStore
{
    Task<ExportAuthorization?> FindAsync(Guid exportAuthorizationId, CancellationToken cancellationToken);

    /// <summary>The authorization of one business export job (unique per organization and job).</summary>
    Task<ExportAuthorization?> FindByJobAsync(Guid organizationId, Guid exportJobId, CancellationToken cancellationToken);

    void Add(ExportAuthorization authorization);

    Task<ExportDownloadAuthorization?> FindDownloadAuthorizationAsync(Guid exportDownloadAuthorizationId, CancellationToken cancellationToken);

    void AddDownloadAuthorization(ExportDownloadAuthorization downloadAuthorization);

    /// <summary>Phase C17: a data-governance grant (tracked).</summary>
    Task<DataGovernanceGrant?> FindGrantAsync(Guid dataGovernanceGrantId, CancellationToken cancellationToken);

    /// <summary>Phase C17: the grants of an organization, or naming it as the target, newest first (at most <paramref name="limit"/>).</summary>
    Task<List<DataGovernanceGrant>> ListGrantsAsync(Guid organizationId, int limit, CancellationToken cancellationToken);

    void AddGrant(DataGovernanceGrant grant);
}
