using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Application.Features.Organizations.Retention.Ports;

// Phase C16 (OD-AI-9; C16-AIR-01): the business ports to the Authority retention routes (private contract, snake_case). Proposal, decision,
// withdrawal and legal holds carry the delegated user (IRetentionAuthority). Dispositions and the authorization read are the retention
// worker's own workload identity (IRetentionWorkerAuthority); the business API's workload credential cannot call them.

public static class AuthorityRetentionErrorCodes
{
    public const string RecordPurged = "RECORD_PURGED";
    public const string SelfApprovalRefused = "RETENTION_PURGE_SELF_APPROVAL_REFUSED";
    public const string PermissionRequired = "RETENTION_PURGE_PERMISSION_REQUIRED";
    public const string AuthorizationConflict = "RETENTION_PURGE_AUTHORIZATION_CONFLICT";
    public const string RecordQuarantined = "RETENTION_RECORD_QUARANTINED";
    public const string LegalHoldActive = "RETENTION_LEGAL_HOLD_ACTIVE";
    public const string OutOfScope = "RETENTION_OUT_OF_SCOPE";
    public const string NotEligible = "RETENTION_NOT_ELIGIBLE";
    public const string HeadChanged = "RETENTION_HEAD_CHANGED";
    public const string ScopeMismatch = "RETENTION_SCOPE_MISMATCH";
}

/// <summary>The Authority's purge authorization, including the approved scope it holds (scope kind, form, categories, cut-offs).</summary>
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
    DateTimeOffset AuthorizationExpiresOn,
    string ScopeKind,
    Guid? FormDefinitionId,
    IReadOnlyList<string> CategoryNames,
    IReadOnlyList<AuthorityRetentionCutoff> Cutoffs,
    Guid? DecidedByPlatformOperatorId = null);

/// <summary>The eligibility cut-off of one authorized category.</summary>
public sealed record AuthorityRetentionCutoff(string CategoryName, DateTimeOffset CutoffOn);

/// <summary>The structured scope the Authority holds and checks every disposition against.</summary>
public sealed record AuthorityRetentionScope(string ScopeKind, Guid? FormDefinitionId, IReadOnlyList<string> CategoryNames, IReadOnlyList<AuthorityRetentionCutoff> Cutoffs);

/// <summary>C16-AIR-R01: <paramref name="VerifiedStorageObjectKeys"/> are the only objects the worker deletes for the record.</summary>
public sealed record AuthorityPurgeRecordResult(Guid FormRecordId, bool AlreadyPurged, long PurgedContentRevision, DateTimeOffset ContentPurgedOn,
    IReadOnlyList<string>? VerifiedStorageObjectKeys = null, int UnverifiedAttachmentRowCount = 0);

public sealed record AuthorityDisposeFieldHistoryResult(Guid FormRecordId, Guid FieldDefinitionId, long DisposedBeforeContentRevision, Guid? CurrentCommittedOperationId, bool AlreadyDisposed);

/// <summary>C16-AIR-R01: <paramref name="VerifiedStorageObjectKey"/> is the only object the worker deletes for the version.</summary>
public sealed record AuthorityDisposeAttachmentVersionResult(Guid FormRecordId, Guid FileAttachmentId, int AttachmentVersionNumber, bool AlreadyDisposed, string? VerifiedStorageObjectKey = null);

public sealed record AuthorityRetentionLegalHold(
    Guid RetentionLegalHoldId,
    Guid OrganizationId,
    string HoldScopeName,
    Guid? FormDefinitionId,
    Guid? FormRecordId,
    string HoldStatusName,
    Guid? PlacedByAuthorityUserId,
    DateTimeOffset HoldPlacedOn,
    Guid? ReleasedByAuthorityUserId,
    DateTimeOffset? HoldReleasedOn,
    Guid? PlacedByPlatformOperatorId = null);

/// <summary>User-plane retention routes (delegated user; the Authority decides permission, the two-person rule and step-up).</summary>
public interface IRetentionAuthority
{
    Task<AuthorityRetentionPurgeAuthorization> ProposeRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, string dispositionBasis, string scopeDigestHex,
        AuthorityRetentionScope scope, CancellationToken cancellationToken);

    /// <summary>C16-AIR-R04: an approval carries the scope the approver was shown; the Authority refuses it unless it is the scope it holds.</summary>
    Task<AuthorityRetentionPurgeAuthorization> DecideRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, bool approve, string? stepUpEvidence,
        AuthorityRetentionScope? expectedScope, CancellationToken cancellationToken);

    /// <summary>C16-AIR-R04: the authorization with its Authority-held structured scope, for the approval screen.</summary>
    Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeApprovedScopeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken);

    /// <summary>C16-AIR-R07: the organization's Authority-held legal holds (the business rows are only their display copy).</summary>
    Task<IReadOnlyList<AuthorityRetentionLegalHold>> GetRetentionLegalHoldsAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken);

    Task<AuthorityRetentionPurgeAuthorization> WithdrawRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken);

    Task<AuthorityRetentionLegalHold> PlaceRetentionLegalHoldAsync(DelegatedUserContext user, Guid organizationId, Guid retentionLegalHoldId, string holdScopeName, Guid? formDefinitionId, Guid? formRecordId,
        string? stepUpEvidence, CancellationToken cancellationToken);

    Task<AuthorityRetentionLegalHold> ReleaseRetentionLegalHoldAsync(DelegatedUserContext user, Guid organizationId, Guid retentionLegalHoldId, string? stepUpEvidence, CancellationToken cancellationToken);
}

/// <summary>Worker-plane retention routes (the retention worker credential; no user).</summary>
public interface IRetentionWorkerAuthority
{
    /// <summary>The authorization state and its Authority-held approved scope.</summary>
    Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken);

    /// <summary>The organization's Active Authority-held legal holds.</summary>
    Task<IReadOnlyList<AuthorityRetentionLegalHold>> GetActiveLegalHoldsAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken);

    /// <summary>
    /// Purges the record's content after verifying <paramref name="observedItems"/> against the accepted head (idempotent); returns the object keys
    /// of the submitted attachment-version rows the Authority accepted for the record (C16-AIR-R01).
    /// </summary>
    Task<AuthorityPurgeRecordResult> PurgeRecordContentAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, string categoryName, Guid expectedCommittedOperationId,
        IReadOnlyList<StagedContentItem> observedItems, IReadOnlyList<string> attachmentVersionRowsBase64, CancellationToken cancellationToken);

    /// <summary>Records the field's disposed pre-upgrade history (idempotent).</summary>
    Task<AuthorityDisposeFieldHistoryResult> DisposeFieldHistoryAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fieldDefinitionId, CancellationToken cancellationToken);

    /// <summary>Records the disposal of one attachment version that left the record (never a current version) (idempotent).</summary>
    Task<AuthorityDisposeAttachmentVersionResult> DisposeAttachmentVersionAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fileAttachmentId, int attachmentVersionNumber,
        string attachmentVersionRowBase64, CancellationToken cancellationToken);
}
