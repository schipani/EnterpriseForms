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

    // ---- BL-DOCSEC-01 DS-2a (§5.1, §5.4, §5.10) ----

    /// <summary>The registrations of one record (tracked; purge scrub, record-level revocations).</summary>
    Task<List<DocumentSecurityRegistration>> GetRecordRegistrationsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>The registrations of one protection lineage (read-only).</summary>
    Task<List<DocumentSecurityRegistration>> GetLineageRegistrationsAsync(Guid organizationId, Guid pinProtectionLineageId, CancellationToken cancellationToken);

    /// <summary>The Open intents of one record (tracked; purge abandons them).</summary>
    Task<List<DocumentAttachmentIntent>> GetRecordOpenIntentsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken);

    void AddUnlock(DocumentAccessUnlock unlock);

    /// <summary>The unrevoked unlocks of one user and session for one attachment (tracked). Callers still apply the full validity predicate.</summary>
    Task<List<DocumentAccessUnlock>> GetUnrevokedUnlocksAsync(Guid organizationId, Guid fileAttachmentId, Guid authorityUserId, Guid authenticatedSessionId, CancellationToken cancellationToken);

    /// <summary>Every unrevoked unlock of the given attachments, any user and session (tracked; owner commands and purge revoke them).</summary>
    Task<List<DocumentAccessUnlock>> GetUnrevokedUnlocksForAttachmentsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken);

    /// <summary>Every unrevoked unlock of the organization (tracked; the recovery runbook revocation).</summary>
    Task<List<DocumentAccessUnlock>> GetOrganizationUnrevokedUnlocksAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>
    /// The counter rows (read-only snapshots) of one user for one lineage (every per-document scope) and the user's organization-wide scopes
    /// (lineage <see cref="Guid.Empty"/>).
    /// </summary>
    Task<List<DocumentPinAttempt>> ReadAttemptsAsync(Guid organizationId, Guid authorityUserId, Guid pinProtectionLineageId, CancellationToken cancellationToken);

    /// <summary>Every counter row of one lineage, all users (read-only snapshots).</summary>
    Task<List<DocumentPinAttempt>> ReadLineageAttemptsAsync(Guid organizationId, Guid pinProtectionLineageId, CancellationToken cancellationToken);

    /// <summary>
    /// The atomic reservation (§5.4): one <c>INSERT … ON CONFLICT … DO UPDATE … RETURNING</c> that counts one failure in the scope's row and
    /// returns the row after the increment. With a <paramref name="window"/>, a row whose window started at or before <c>now - window</c>
    /// restarts at 1 (window start <paramref name="now"/>); without one the count only grows. The last failure time and the reservation id are
    /// set. Never read through the change tracker (callers use <see cref="ReadAttemptsAsync"/> snapshots). With an
    /// <paramref name="evaluationBound"/> (AI review M-1, the consecutive scope of a verification) the reservation is also counted as pending
    /// (in flight); a pending count whose latest reservation is older than the bound is stale (a crashed evaluation) and restarts at 1.
    /// </summary>
    Task<DocumentPinAttempt> IncrementAttemptAsync(Guid organizationId, string attemptScopeName, Guid authorityUserId, Guid pinProtectionLineageId, DateTimeOffset now, TimeSpan? window, Guid reservationId,
        CancellationToken cancellationToken, TimeSpan? evaluationBound = null);

    /// <summary>One guarded change of one existing counter row (no-op when the row does not exist), in a single UPDATE statement.</summary>
    Task ChangeAttemptAsync(Guid organizationId, string attemptScopeName, Guid authorityUserId, Guid pinProtectionLineageId, DocumentPinAttemptChange change, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Resets the window and consecutive counts and lockouts of every user of one lineage; blocks stay (§5.6 PIN change).</summary>
    Task ResetLineageCountersAsync(Guid organizationId, Guid pinProtectionLineageId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Clears every counter, lockout, block and alert of one lineage (record purge).</summary>
    Task ClearLineageAttemptsAsync(Guid organizationId, Guid pinProtectionLineageId, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// BL-DOCSEC-01 DS-2a: one change of a counter row. <c>FailureCountDelta</c> is added (never below zero) unless <c>ResetFailureCount</c>;
/// a lockout or block is set (a block keeps its first time) or cleared; an alert time is set; <c>PendingReservationDelta</c> is added to the
/// pending (in-flight) reservations (never below zero; AI review M-1). <c>AlignWindowOn</c> moves the row's window start to that time, keeping the count
/// (the per-user creation window following the organization's; the count is kept so a concurrent increment is never lost).
/// </summary>
public sealed record DocumentPinAttemptChange(
    int FailureCountDelta = 0,
    bool ResetFailureCount = false,
    DateTimeOffset? SetLockoutUntil = null,
    bool ClearLockout = false,
    DateTimeOffset? SetBlockedOn = null,
    bool ClearBlock = false,
    DateTimeOffset? SetAlertRaisedOn = null,
    int PendingReservationDelta = 0,
    DateTimeOffset? AlignWindowOn = null);
