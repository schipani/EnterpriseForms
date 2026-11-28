namespace EnterpriseForms.Domain.Features.Sharing;

/// <summary>
/// C11 WP1 (WP-0 Section 3.1): a member's request for more access to a record they can already discover (OD-C11-1 option A). The row is
/// untrusted business state and confers nothing: approval goes through the unchanged C10 share commands, which the Authority decides.
/// </summary>
public sealed class RecordAccessRequest
{
    public Guid RecordAccessRequestId { get; set; }

    public Guid TenantId { get; set; }

    public Guid FormRecordId { get; set; }

    public Guid RequesterUserId { get; set; }

    /// <summary>Reader | Contributor | Manager.</summary>
    public string RequestedAccessRole { get; set; } = "Reader";

    public DateTimeOffset? RequestedShareExpiresOn { get; set; }

    /// <summary>One of <see cref="AccessRequestReasonCodes.All"/>, or null when no reason was chosen (OD-C11-2 option B; never free text).</summary>
    public string? RequestReasonCode { get; set; }

    /// <summary>Submitted | Fulfilled | Declined | Cancelled | Closed (<see cref="AccessRequestStatuses"/>).</summary>
    public string RequestStatusName { get; set; } = AccessRequestStatuses.Submitted;

    public long RequestRevision { get; set; } = 1;

    public DateTimeOffset RequestSubmittedOn { get; set; }

    public DateTimeOffset? RequestResolvedOn { get; set; }

    public Guid? ResolvedByUserId { get; set; }

    /// <summary>The share an approval created or updated (set once the C10 command was accepted, pending or Effective).</summary>
    public Guid? FulfillingRecordShareId { get; set; }

    public Guid? FulfillingSecurityCommandId { get; set; }

    /// <summary>True when the linked approval updates the requester's existing share (C10 UpdateShareScope), false when it creates one.</summary>
    public bool ApprovalUpdatesExistingShare { get; set; }

    /// <summary>When the current approval link was made; a link nobody can resolve may be cleared after a bounded window (review C11-R2 #2).</summary>
    public DateTimeOffset? ApprovalLinkedOn { get; set; }

    /// <summary>SHA-256 (hex) of the linked approval's Idempotency-Key and body: only the same approval may replay or retry it (review C11-R3 #4).</summary>
    public string? ApprovalDigestHex { get; set; }

    /// <summary>SHA-256 (hex) of the canonical submission, so a reused Idempotency-Key with a different body is refused.</summary>
    public string SubmissionDigestHex { get; set; } = string.Empty;
}

public static class AccessRequestStatuses
{
    public const string Submitted = "Submitted";
    public const string Fulfilled = "Fulfilled";
    public const string Declined = "Declined";
    public const string Cancelled = "Cancelled";
    public const string Closed = "Closed";

    public static readonly IReadOnlyList<string> All = [Submitted, Fulfilled, Declined, Cancelled, Closed];
}

/// <summary>C-204 (OD-C11-2 option B, WP-0 Section 3.1.1): the closed allowlist of request reasons. The API carries only the code.</summary>
public static class AccessRequestReasonCodes
{
    public const string AdditionalFieldsOrDocuments = "AdditionalFieldsOrDocuments";
    public const string EditingRequired = "EditingRequired";
    public const string SharingRequired = "SharingRequired";
    public const string AccessExpiring = "AccessExpiring";
    public const string DirectAccessRequired = "DirectAccessRequired";
    public const string OtherBusinessNeed = "OtherBusinessNeed";

    public static readonly IReadOnlyList<string> All = [AdditionalFieldsOrDocuments, EditingRequired, SharingRequired, AccessExpiring, DirectAccessRequired, OtherBusinessNeed];
}
