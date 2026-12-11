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

    /// <summary>
    /// WP-D: per record, the number of accepted attachment-version dispositions (one grouped query; dispositions are insert-only, so an equal
    /// count means no disposal was accepted in between). Records with none are absent.
    /// </summary>
    Task<Dictionary<Guid, int>> GetAttachmentDispositionCountsAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken);

    /// <summary>C17-M3: every accepted disposition of the organization of one kind (read-only), for the offboarding report verification.</summary>
    Task<List<RecordContentDisposition>> GetOrganizationDispositionsAsync(Guid organizationId, string dispositionKindName, CancellationToken cancellationToken);

    /// <summary>C16-AIR-01: the organization's legal holds (tracked), optionally only the Active ones.</summary>
    Task<List<RetentionLegalHold>> GetLegalHoldsAsync(Guid organizationId, bool activeOnly, CancellationToken cancellationToken);

    void AddLegalHold(RetentionLegalHold hold);

    /// <summary>C16-AIR-R02: the field's write-once first encryption upgrade, or null.</summary>
    Task<FieldProtectionFirstUpgrade?> FindFirstProtectionUpgradeAsync(Guid organizationId, Guid fieldDefinitionId, CancellationToken cancellationToken);

    /// <summary>C16-AIR-R02: records the field's first encryption upgrade (the planner adds it only when none is recorded; never replaced).</summary>
    void AddFirstProtectionUpgrade(FieldProtectionFirstUpgrade upgrade);
}

/// <summary>Phase C16: the retention state of a scope that holds none: nothing is recorded, so nothing is excused; writes are refused.</summary>
public sealed class NoRetentionState : IRetentionAuthorityStore
{
    public static NoRetentionState Instance { get; } = new();

    public Task<RetentionPurgeAuthorization?> FindAuthorizationAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) => Task.FromResult<RetentionPurgeAuthorization?>(null);

    public void AddAuthorization(RetentionPurgeAuthorization authorization) => throw new NotSupportedException("this scope holds no retention state");

    public Task<List<RecordContentDisposition>> GetDispositionsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) => Task.FromResult(new List<RecordContentDisposition>());

    public void AddDisposition(RecordContentDisposition disposition) => throw new NotSupportedException("this scope holds no retention state");

    public Task<Dictionary<Guid, int>> GetAttachmentDispositionCountsAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) => Task.FromResult(new Dictionary<Guid, int>());

    public Task<List<RecordContentDisposition>> GetOrganizationDispositionsAsync(Guid organizationId, string dispositionKindName, CancellationToken cancellationToken) => Task.FromResult(new List<RecordContentDisposition>());

    public Task<List<RetentionLegalHold>> GetLegalHoldsAsync(Guid organizationId, bool activeOnly, CancellationToken cancellationToken) => Task.FromResult(new List<RetentionLegalHold>());

    public void AddLegalHold(RetentionLegalHold hold) => throw new NotSupportedException("this scope holds no retention state");

    public Task<FieldProtectionFirstUpgrade?> FindFirstProtectionUpgradeAsync(Guid organizationId, Guid fieldDefinitionId, CancellationToken cancellationToken) => Task.FromResult<FieldProtectionFirstUpgrade?>(null);

    /// <summary>Not recorded here: without the fact, no field history is ever disposable (fail closed), which is all such a scope needs.</summary>
    public void AddFirstProtectionUpgrade(FieldProtectionFirstUpgrade upgrade)
    {
    }
}
