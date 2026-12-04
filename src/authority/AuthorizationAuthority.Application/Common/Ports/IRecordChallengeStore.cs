using AuthorizationAuthority.Domain.Features.RecordChallenges;

namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>
/// Phase C15: the Authority-held record access challenges, unlocks and attempt counters (tables record_access_challenges,
/// record_access_unlocks, record_challenge_attempts). Reads are tracked: a change to a returned row is written by the scope's commit.
/// Nothing here is a security command and nothing advances an authorization revision.
/// </summary>
public interface IRecordChallengeStore
{
    Task<RecordAccessChallenge?> FindChallengeAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>The enabled challenges among <paramref name="formRecordIds"/> (records without one, or with a disabled one, are absent).</summary>
    Task<List<RecordAccessChallenge>> GetEnabledChallengesAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken);

    /// <summary>Whether the organization has any enabled challenge (lets content checks skip item-to-record resolution entirely).</summary>
    Task<bool> OrganizationHasEnabledChallengesAsync(Guid organizationId, CancellationToken cancellationToken);

    void AddChallenge(RecordAccessChallenge challenge);

    /// <summary>Unrevoked unlocks of the user in the session for the given records (expiry and versions are decided by the caller).</summary>
    Task<List<RecordAccessUnlock>> GetUnrevokedUnlocksAsync(Guid organizationId, Guid authorityUserId, Guid authenticatedSessionId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken);

    /// <summary>Every unrevoked unlock of the record (any user, any session).</summary>
    Task<List<RecordAccessUnlock>> GetUnrevokedUnlocksOfRecordAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken);

    void AddUnlock(RecordAccessUnlock unlock);

    /// <summary>The counter row of one scope (<paramref name="authorityUserId"/> null for the record-wide counter), or null.</summary>
    Task<RecordChallengeAttempt?> FindAttemptAsync(Guid organizationId, Guid formRecordId, string attemptScopeName, Guid? authorityUserId, CancellationToken cancellationToken);

    void AddAttempt(RecordChallengeAttempt attempt);

    /// <summary>Every counter row of the record (the record-wide one and each user's), tracked; Rotate and Disable reset them.</summary>
    Task<List<RecordChallengeAttempt>> GetAttemptsOfRecordAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>
    /// The active Authority-held <c>form_record#parent</c> edges of the given child records, as (child, parent) pairs (the canonical
    /// desired-state graph, never BusinessDb links). One level; the gate walks the bounded chain.
    /// </summary>
    Task<List<(Guid ChildFormRecordId, Guid ParentFormRecordId)>> GetActiveParentEdgesAsync(Guid organizationId, IReadOnlyCollection<Guid> childFormRecordIds, CancellationToken cancellationToken);

    // ---- Phase C15 outstanding (OD-AI-1..5) ----

    /// <summary>Every record security policy of the organization (the organization row and the form rows; a small set), tracked.</summary>
    Task<List<RecordSecurityPolicy>> GetSecurityPoliciesAsync(Guid organizationId, CancellationToken cancellationToken);

    void AddSecurityPolicy(RecordSecurityPolicy policy);

    /// <summary>The registered form (authority_resources parent) of each given record; records without a registration are absent.</summary>
    Task<Dictionary<Guid, Guid>> GetRecordFormDefinitionsAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken);

    /// <summary>
    /// The active direct <c>owner</c> edges of the given records as (record, subject type, subject id) — a user, or a team whose participants
    /// own the record. The canonical desired state, never BusinessDb.
    /// </summary>
    Task<List<(Guid FormRecordId, string SubjectTypeName, Guid SubjectEntityId)>> GetActiveOwnerEdgesAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken);

    /// <summary>The ids of the active teams the user is an active member of.</summary>
    Task<HashSet<Guid>> GetActiveTeamsOfUserAsync(Guid organizationId, Guid authorityUserId, CancellationToken cancellationToken);

    Task<RecordChallengeRecoveryRequest?> FindRecoveryRequestAsync(Guid organizationId, Guid recordChallengeRecoveryRequestId, CancellationToken cancellationToken);

    /// <summary>The recovery requests of one record, newest first (tracked).</summary>
    Task<List<RecordChallengeRecoveryRequest>> GetRecoveryRequestsOfRecordAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>The organization's recovery requests in the given stored statuses (all when null), newest first, at most <paramref name="limit"/>.</summary>
    Task<List<RecordChallengeRecoveryRequest>> GetRecoveryRequestsAsync(Guid organizationId, IReadOnlyCollection<string>? statuses, int limit, CancellationToken cancellationToken);

    void AddRecoveryRequest(RecordChallengeRecoveryRequest request);
}
