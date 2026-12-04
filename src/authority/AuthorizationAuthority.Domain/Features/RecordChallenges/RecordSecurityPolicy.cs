namespace AuthorizationAuthority.Domain.Features.RecordChallenges;

/// <summary>
/// Phase C15 outstanding (OD-AI-1, CLAUDE.md §4C.2/§4C.5): the Authority-held record security minimum of an organization
/// (<see cref="RecordSecurityPolicyScopes.Organization"/>, no form) or of one form (<see cref="RecordSecurityPolicyScopes.Form"/>). It lives in
/// the Authority, never in layout JSON or BusinessDb, so a business database writer cannot weaken it. An absent row means
/// <see cref="RecordChallengeRequirements.Optional"/> and <see cref="RecordDiscoveryModes.AuthorizedListing"/>; the effective policy of a record
/// is the strictest of its organization's and its form's. Changing it never advances the authorization revision.
/// </summary>
public sealed class RecordSecurityPolicy
{
    public Guid RecordSecurityPolicyId { get; set; }

    public Guid OrganizationId { get; set; }

    public string PolicyScopeName { get; set; } = RecordSecurityPolicyScopes.Organization;

    /// <summary>The form of a <see cref="RecordSecurityPolicyScopes.Form"/> policy; null for the organization policy.</summary>
    public Guid? FormDefinitionId { get; set; }

    public string ChallengeRequirementName { get; set; } = RecordChallengeRequirements.Optional;

    public string DiscoveryModeName { get; set; } = RecordDiscoveryModes.AuthorizedListing;

    /// <summary>Incremented by every change (optimistic concurrency of the management APIs).</summary>
    public long PolicyRevision { get; set; }

    public DateTimeOffset PolicyCreatedOn { get; set; }

    public Guid PolicyCreatedByUserId { get; set; }

    public DateTimeOffset PolicyModifiedOn { get; set; }

    public Guid PolicyModifiedByUserId { get; set; }

    /// <summary>The Idempotency-Key of the last change (deterministic replay of that change only).</summary>
    public string? LastPolicyIdempotencyKey { get; set; }

    /// <summary>SHA-256 over the last change's canonical request.</summary>
    public byte[]? LastPolicyRequestDigest { get; set; }
}

public static class RecordSecurityPolicyScopes
{
    public const string Organization = "Organization";
    public const string Form = "Form";
}

public static class RecordChallengeRequirements
{
    public const string Optional = "Optional";
    public const string Required = "Required";

    public static bool IsValid(string? value) => value is Optional or Required;

    /// <summary>The stricter of two requirements (Required &gt; Optional).</summary>
    public static string Strictest(string a, string b) => a == Required || b == Required ? Required : Optional;
}

public static class RecordDiscoveryModes
{
    public const string AuthorizedListing = "AuthorizedListing";
    public const string Concealed = "Concealed";

    public static bool IsValid(string? value) => value is AuthorizedListing or Concealed;

    /// <summary>The stricter of two modes (Concealed &gt; AuthorizedListing).</summary>
    public static string Strictest(string a, string b) => a == Concealed || b == Concealed ? Concealed : AuthorizedListing;
}

/// <summary>
/// Phase C15 outstanding (OD-AI-5, CLAUDE.md §4C.5): a dual-control lost-passphrase recovery of one record. Requested by a holder of
/// <c>transfer_ownership</c> on the record; decided by a different organization owner or security administrator (who gains no record access);
/// once approved, the requester may Rotate once within the completion window without the old passphrase. Expiry is computed lazily.
/// </summary>
public sealed class RecordChallengeRecoveryRequest
{
    public Guid RecordChallengeRecoveryRequestId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public Guid RequestedByUserId { get; set; }

    public string RecoveryRequestReason { get; set; } = string.Empty;

    public DateTimeOffset RecoveryRequestedOn { get; set; }

    public DateTimeOffset RecoveryRequestExpiresOn { get; set; }

    public string RecoveryStatusName { get; set; } = RecordChallengeRecoveryStatuses.Requested;

    public Guid? DecidedByUserId { get; set; }

    public DateTimeOffset? RecoveryDecidedOn { get; set; }

    public DateTimeOffset? RecoveryCompletionDeadline { get; set; }

    public DateTimeOffset? RecoveryCompletedOn { get; set; }

    /// <summary>Review m-7 (PB-06): the Idempotency-Key the request was created with (a retry with the same key and request replays it).</summary>
    public string? RecoveryRequestIdempotencyKey { get; set; }

    /// <summary>SHA-256 over the creating request (record, requester, reason).</summary>
    public byte[]? RecoveryRequestDigest { get; set; }

    /// <summary>The Idempotency-Key of the last decision or withdrawal (a retry with the same key and request replays it).</summary>
    public string? LastDecisionIdempotencyKey { get; set; }

    /// <summary>SHA-256 over the last decision or withdrawal request.</summary>
    public byte[]? LastDecisionRequestDigest { get; set; }
}

/// <summary>
/// Phase C15 outstanding (review M-2): the recovery request rules the database enforces, mirrored in the domain so every transition is
/// checked before it is written (and tested without PostgreSQL). <see cref="DecisionCheckSql"/> is the exact text of
/// <c>ck_record_challenge_recovery_decision</c>; <see cref="AllowedTransitions"/> is what <c>guard_record_challenge_recovery_request_update</c>
/// allows. An approval may be withdrawn unused (its decision and deadline stay as recorded).
/// </summary>
public static class RecordChallengeRecoveryRules
{
    public const string DecisionCheckSql =
        "(recovery_status_name IN ('Requested', 'Withdrawn', 'Expired') OR (decided_by_user_id IS NOT NULL AND recovery_decided_on IS NOT NULL))"
        + " AND (decided_by_user_id IS NULL OR decided_by_user_id <> requested_by_user_id)"
        + " AND (recovery_status_name NOT IN ('Approved', 'Completed') OR recovery_completion_deadline IS NOT NULL)"
        + " AND (recovery_completion_deadline IS NULL OR recovery_status_name IN ('Approved', 'Completed', 'Expired', 'Withdrawn'))"
        + " AND ((recovery_status_name = 'Completed') = (recovery_completed_on IS NOT NULL))";

    /// <summary>The partial unique index of open requests (one per record): <c>uq_record_challenge_recovery_open</c>.</summary>
    public const string OpenRequestFilterSql = "recovery_status_name IN ('Requested', 'Approved')";

    public static readonly IReadOnlySet<(string From, string To)> AllowedTransitions = new HashSet<(string, string)>
    {
        (RecordChallengeRecoveryStatuses.Requested, RecordChallengeRecoveryStatuses.Approved),
        (RecordChallengeRecoveryStatuses.Requested, RecordChallengeRecoveryStatuses.Rejected),
        (RecordChallengeRecoveryStatuses.Requested, RecordChallengeRecoveryStatuses.Withdrawn),
        (RecordChallengeRecoveryStatuses.Requested, RecordChallengeRecoveryStatuses.Expired),
        (RecordChallengeRecoveryStatuses.Approved, RecordChallengeRecoveryStatuses.Completed),
        (RecordChallengeRecoveryStatuses.Approved, RecordChallengeRecoveryStatuses.Withdrawn),
        (RecordChallengeRecoveryStatuses.Approved, RecordChallengeRecoveryStatuses.Expired),
    };

    public static bool IsOpen(string status) => status is RecordChallengeRecoveryStatuses.Requested or RecordChallengeRecoveryStatuses.Approved;

    /// <summary>The row-level rule of <see cref="DecisionCheckSql"/> (and the reason and time checks of the table).</summary>
    public static bool IsConsistent(RecordChallengeRecoveryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var status = request.RecoveryStatusName;
        var decidedOk = status is RecordChallengeRecoveryStatuses.Requested or RecordChallengeRecoveryStatuses.Withdrawn or RecordChallengeRecoveryStatuses.Expired
                        || (request.DecidedByUserId is not null && request.RecoveryDecidedOn is not null);
        var notSelf = request.DecidedByUserId is null || request.DecidedByUserId != request.RequestedByUserId;
        var deadlineWhenNeeded = status is not (RecordChallengeRecoveryStatuses.Approved or RecordChallengeRecoveryStatuses.Completed) || request.RecoveryCompletionDeadline is not null;
        var deadlineOnlyWhenAllowed = request.RecoveryCompletionDeadline is null
                                      || status is RecordChallengeRecoveryStatuses.Approved or RecordChallengeRecoveryStatuses.Completed or RecordChallengeRecoveryStatuses.Expired or RecordChallengeRecoveryStatuses.Withdrawn;
        var completedIff = (status == RecordChallengeRecoveryStatuses.Completed) == (request.RecoveryCompletedOn is not null);
        var reasonLength = request.RecoveryRequestReason.EnumerateRunes().Count();
        return RecordChallengeRecoveryStatuses.IsValid(status) && decidedOk && notSelf && deadlineWhenNeeded && deadlineOnlyWhenAllowed && completedIff
               && reasonLength is >= 10 and <= 500 && request.RecoveryRequestExpiresOn > request.RecoveryRequestedOn;
    }

    /// <summary>Throws unless the change from <paramref name="previousStatus"/> is an allowed transition (or none) and the row is consistent.</summary>
    public static void Require(RecordChallengeRecoveryRequest request, string? previousStatus)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((previousStatus is not null && previousStatus != request.RecoveryStatusName && !AllowedTransitions.Contains((previousStatus, request.RecoveryStatusName))) || !IsConsistent(request))
        {
            throw new InvalidOperationException($"recovery request transition {previousStatus ?? "(new)"} -> {request.RecoveryStatusName} violates the stored rules");
        }
    }
}

public static class RecordChallengeRecoveryStatuses
{
    public const string Requested = "Requested";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";
    public const string Expired = "Expired";
    public const string Completed = "Completed";

    public static bool IsValid(string? value) => value is Requested or Approved or Rejected or Withdrawn or Expired or Completed;
}
