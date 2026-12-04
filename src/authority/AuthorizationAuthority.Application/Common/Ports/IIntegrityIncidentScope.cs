using AuthorizationAuthority.Domain.Features.Journal;

namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>
/// Phase C16 (SD-1, PG-057): read-only journal and content-head reads for the integrity-incident query, the journaled incident
/// dispositions and the trust-health overview section. Implemented by the PostgreSQL store and the in-memory test store.
/// </summary>
public interface IIntegrityIncidentScope
{
    /// <summary>Entries of one stream and kind, highest stream revision first, below <paramref name="beforeStreamRevision"/> when given.</summary>
    Task<List<SecurityJournalEntry>> GetJournalEntriesOfKindAsync(Guid organizationId, string streamName, string eventKind, long? beforeStreamRevision, int limit, CancellationToken cancellationToken);

    /// <summary>Number of entries of one stream and kind and the creation time of the newest.</summary>
    Task<JournalKindTally> CountJournalEntriesOfKindAsync(Guid organizationId, string streamName, string eventKind, CancellationToken cancellationToken);

    /// <summary>Audit-stream entries of <paramref name="eventKind"/> whose body names the incident (<c>body.security_incident_id</c>), newest first.</summary>
    Task<List<SecurityJournalEntry>> GetIncidentDispositionEntriesAsync(Guid organizationId, string eventKind, Guid securityIncidentId, int limit, CancellationToken cancellationToken);

    /// <summary>Number of the organization's record content heads currently quarantined.</summary>
    Task<int> CountQuarantinedContentHeadsAsync(Guid organizationId, CancellationToken cancellationToken);
}

public sealed record JournalKindTally(int EntryCount, DateTimeOffset? LatestCreatedOn);
