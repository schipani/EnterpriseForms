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

    /// <summary>
    /// BL-DOCSEC-01 DS-2a WP-D (C-255): the published document inventory of an export of <paramref name="organizationId"/> (read-only), or
    /// null when the export is unknown, of another organization, unpublished or published without inventory evidence (before WP-D).
    /// </summary>
    Task<PublishedExportDocumentInventory?> GetPublishedExportDocumentInventoryAsync(Guid organizationId, Guid exportAuthorizationId, CancellationToken cancellationToken);
}

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255): what the Authority verified and bound at an export's publication about its document versions: the six
/// counts (included and withheld, each current, retained or, review M1, removed from head: the removed-from-head counts are the last two
/// positional parameters and are required (round-2 N4), so no consumer can construct an inventory that silently reports zero), the SHA-256 of the canonical sorted inventory (<c>ExportDocumentInventoryV1</c>) and the withheld versions (canonical JSON, or
/// null when none). Offboarding (WP-C) consumes it; it is evidence of the verified publication, never an authorization.
/// </summary>
public sealed record PublishedExportDocumentInventory(
    Guid OrganizationId,
    Guid ExportAuthorizationId,
    Guid ExportJobId,
    string ExportIntentName,
    Guid? DataGovernanceGrantId,
    DateTimeOffset PublishedOn,
    byte[] PublishedManifestSha256,
    int IncludedCurrentDocumentCount,
    int IncludedRetainedDocumentCount,
    int WithheldCurrentDocumentCount,
    int WithheldRetainedDocumentCount,
    byte[] DocumentInventorySha256,
    string? WithheldDocumentsJson,
    int IncludedRemovedDocumentCount,
    int WithheldRemovedDocumentCount)
{
    public static PublishedExportDocumentInventory? Of(ExportAuthorization? authorization, Guid organizationId) =>
        authorization is { PublishedOn: { } publishedOn, PublishedManifestSha256: { } manifest, PublishedDocumentInventorySha256: { } digest } && authorization.OrganizationId == organizationId
            ? new PublishedExportDocumentInventory(authorization.OrganizationId, authorization.ExportAuthorizationId, authorization.ExportJobId, authorization.ExportIntentName,
                authorization.DataGovernanceGrantId, publishedOn, [.. manifest], authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount,
                authorization.PublishedWithheldCurrentDocumentCount, authorization.PublishedWithheldRetainedDocumentCount, [.. digest], authorization.PublishedWithheldDocumentsJson,
                authorization.PublishedIncludedRemovedDocumentCount, authorization.PublishedWithheldRemovedDocumentCount)
            : null;
}
