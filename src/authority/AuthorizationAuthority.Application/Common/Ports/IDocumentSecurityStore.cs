using AuthorizationAuthority.Domain.Features.DocumentSecurity;

namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>
/// BL-DOCSEC-01 DS-1: the Authority-held document security state (tables organization_document_security_policies,
/// document_attachment_intents, document_security_registrations, document_security_legacy_attachments), in the scope's transaction.
/// Reads are tracked: a change to a returned row is written by the scope's commit. Callers hold the organization row lock for writes.
/// </summary>
public interface IDocumentSecurityStore
{
    /// <summary>The organization's policy row (tracked), or null (the default policy, Phase 1).</summary>
    Task<OrganizationDocumentSecurityPolicy?> FindPolicyAsync(Guid organizationId, CancellationToken cancellationToken);

    void AddPolicy(OrganizationDocumentSecurityPolicy policy);

    Task<DocumentAttachmentIntent?> FindIntentAsync(Guid organizationId, Guid documentAttachmentIntentId, CancellationToken cancellationToken);

    /// <summary>The Open intents of the organization for the given attachments (tracked).</summary>
    Task<List<DocumentAttachmentIntent>> GetOpenIntentsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken);

    /// <summary>
    /// The Consumed intents of the organization for one attachment (read-only), ordered by intent id. Used to bind a later imported version
    /// to the import intent that produced the accepted version before it.
    /// </summary>
    Task<List<DocumentAttachmentIntent>> GetConsumedIntentsForAttachmentAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken);

    /// <summary>
    /// The Consumed Import intents of one import authorization for one record (read-only), ordered by intent id: the documents of the approved
    /// manifest that attachments of this import already hold (C-253 N-2).
    /// </summary>
    Task<List<DocumentAttachmentIntent>> GetConsumedImportIntentsAsync(Guid organizationId, Guid importAuthorizationId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>Whether any intent (any kind, any state) of the organization names this attachment (C-253 N-1: the Phase 1 import fallback).</summary>
    Task<bool> AnyIntentForAttachmentAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken);

    /// <summary>Whether any intent (any state) of the organization holds this attachment id for a new attachment.</summary>
    Task<bool> NewAttachmentIntentExistsAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken);

    void AddIntent(DocumentAttachmentIntent intent);

    /// <summary>Open intents (any organization) whose expiry is before <paramref name="expiredBefore"/>, at most <paramref name="limit"/>, tracked.</summary>
    Task<List<DocumentAttachmentIntent>> GetOpenIntentsExpiredBeforeAsync(DateTimeOffset expiredBefore, int limit, CancellationToken cancellationToken);

    Task<List<DocumentSecurityRegistration>> GetRegistrationsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken);

    void AddRegistration(DocumentSecurityRegistration registration);

    /// <summary>The attachment ids among <paramref name="fileAttachmentIds"/> that are in the organization's legacy set.</summary>
    Task<HashSet<Guid>> GetLegacyAttachmentIdsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken);

    void AddLegacyAttachments(IEnumerable<DocumentSecurityLegacyAttachment> rows);

    /// <summary>
    /// Every attachment leaf of every record's current accepted manifest in the organization, as (record, attachment) pairs (read-only).
    /// Used by the impact preview counts (the legacy set is built from every accepted manifest, <see cref="GetAcceptedAttachmentLeavesPageAsync"/>).
    /// </summary>
    Task<List<(Guid FormRecordId, Guid FileAttachmentId)>> GetCurrentAttachmentLeavesAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>
    /// One page of the distinct (record, attachment) pairs of the attachment leaves of EVERY accepted manifest commit of the organization (so an
    /// attachment deleted or replaced before the cut-over is included), read-only, ordered by attachment id then record id and starting after
    /// <paramref name="after"/> (keyset; null for the first page); at most <paramref name="limit"/> pairs. Used by the Phase 2 activation.
    /// </summary>
    Task<List<(Guid FormRecordId, Guid FileAttachmentId)>> GetAcceptedAttachmentLeavesPageAsync(Guid organizationId, (Guid FileAttachmentId, Guid FormRecordId)? after, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Phase 2 readiness (counts only): the attachment leaves of current, not purged heads that carry no accepted version evidence (accepted
    /// before C10), and the number of records they belong to.
    /// </summary>
    Task<(int AttachmentCount, int RecordCount)> CountCurrentAttachmentsWithoutVersionEvidenceAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Every registration of the organization (read-only; impact preview counts).</summary>
    Task<List<DocumentSecurityRegistration>> GetOrganizationRegistrationsAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>The organization's legacy set (read-only), ordered by attachment id.</summary>
    Task<List<DocumentSecurityLegacyAttachment>> GetOrganizationLegacyAttachmentsAsync(Guid organizationId, CancellationToken cancellationToken);
}
