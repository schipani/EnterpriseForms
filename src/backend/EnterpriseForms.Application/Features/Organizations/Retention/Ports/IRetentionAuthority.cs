using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Application.Features.Organizations.Retention.Ports;

// Phase C16 (OD-AI-9): the business port to the Authority retention routes (private contract, snake_case). Proposal, decision and
// withdrawal carry the delegated user; dispositions are workload-only (the retention worker) and need an Approved authorization.

public static class AuthorityRetentionErrorCodes
{
    public const string RecordPurged = "RECORD_PURGED";
    public const string SelfApprovalRefused = "RETENTION_PURGE_SELF_APPROVAL_REFUSED";
    public const string PermissionRequired = "RETENTION_PURGE_PERMISSION_REQUIRED";
    public const string AuthorizationConflict = "RETENTION_PURGE_AUTHORIZATION_CONFLICT";
    public const string RecordQuarantined = "RETENTION_RECORD_QUARANTINED";
}

public sealed record AuthorityRetentionPurgeAuthorization(
    Guid RetentionPurgeAuthorizationId,
    Guid OrganizationId,
    string DispositionBasis,
    string AuthorizationStatus,
    string AuthorizationScopeDigestHex,
    Guid ProposedByAuthorityUserId,
    DateTimeOffset AuthorizationProposedOn,
    Guid? DecidedByAuthorityUserId,
    DateTimeOffset? AuthorizationDecidedOn,
    DateTimeOffset AuthorizationExpiresOn);

public sealed record AuthorityPurgeRecordResult(Guid FormRecordId, bool AlreadyPurged, long PurgedContentRevision, DateTimeOffset ContentPurgedOn);

public sealed record AuthorityDisposeFieldHistoryResult(Guid FormRecordId, Guid FieldDefinitionId, long DisposedBeforeContentRevision, Guid? CurrentCommittedOperationId, bool AlreadyDisposed);

public interface IRetentionAuthority
{
    Task<AuthorityRetentionPurgeAuthorization> ProposeRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, string dispositionBasis, string scopeDigestHex, CancellationToken cancellationToken);

    Task<AuthorityRetentionPurgeAuthorization> DecideRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, bool approve, string? stepUpEvidence, CancellationToken cancellationToken);

    Task<AuthorityRetentionPurgeAuthorization> WithdrawRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken);

    /// <summary>Workload (no user): the authorization state.</summary>
    Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken);

    /// <summary>Workload (no user): marks the record's content purged (idempotent).</summary>
    Task<AuthorityPurgeRecordResult> PurgeRecordContentAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>Workload (no user): records the field's disposed history (idempotent).</summary>
    Task<AuthorityDisposeFieldHistoryResult> DisposeFieldHistoryAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fieldDefinitionId, CancellationToken cancellationToken);
}
