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
