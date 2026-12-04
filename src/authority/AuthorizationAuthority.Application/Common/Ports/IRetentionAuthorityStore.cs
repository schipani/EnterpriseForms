using AuthorizationAuthority.Domain.Features.Retention;

namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>
/// Phase C16 (OD-AI-9): the retention purge authorizations and accepted content dispositions, in this scope's transaction. Reads are
/// tracked: a change to a returned authorization is written by the scope's commit. Dispositions are insert-only.
/// </summary>
public interface IRetentionAuthorityStore
{
    Task<RetentionPurgeAuthorization?> FindAuthorizationAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken);

    void AddAuthorization(RetentionPurgeAuthorization authorization);

    /// <summary>Every accepted disposition of the record (any kind).</summary>
    Task<List<RecordContentDisposition>> GetDispositionsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken);

    void AddDisposition(RecordContentDisposition disposition);
}
