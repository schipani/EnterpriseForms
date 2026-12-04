namespace AuthorizationAuthority.Domain.Features.Imports;

/// <summary>
/// Phase C16 (C13 WP-0 §18 R4, R14; C-221, C-226): an Authority-held two-person approval of one import operator action of an organization.
/// A Security Administrator or Organization Owner requests it with step-up and a reason; a <b>different</b> Security Administrator or
/// Organization Owner approves (or rejects) it with step-up; the requester may withdraw it while it is open. The business executes an
/// approved action once, only while it is approved and unexpired, and reports completion. Every transition is journaled on the audit
/// stream; no transition is a security command and none advances the organization authorization revision. No key material, source key,
/// record content or record id is ever held here.
/// </summary>
public sealed class ImportOperatorApproval
{
    public Guid ImportOperatorApprovalId { get; set; }

    public Guid OrganizationId { get; set; }

    /// <summary><see cref="ImportOperatorActions"/>.</summary>
    public string OperatorActionName { get; set; } = ImportOperatorActions.ReleaseImportSourceKeys;

    /// <summary>The business import job whose held source keys are released (<see cref="ImportOperatorActions.ReleaseImportSourceKeys"/> only).</summary>
    public Guid? ImportJobId { get; set; }

    /// <summary>
    /// <see cref="ImportOperatorActions.RotateImportDuplicateMacKey"/> only: the organization's current duplicate-ledger MAC key version the
    /// requester saw (a concurrency token: the rotation creates exactly the next version, once).
    /// </summary>
    public int? ExpectedMacKeyVersion { get; set; }

    public Guid RequestedByAuthorityUserId { get; set; }

    /// <summary>The requester's reason (10..500 characters). Administrative metadata, never record content.</summary>
    public string ApprovalRequestReason { get; set; } = string.Empty;

    public DateTimeOffset ApprovalRequestedOn { get; set; }

    /// <summary>The request and an approval expire together (24 h after the request): an approved action not executed by then is void.</summary>
    public DateTimeOffset ApprovalExpiresOn { get; set; }

    /// <summary><see cref="ImportOperatorApprovalStates"/> (expiry is derived from <see cref="ApprovalExpiresOn"/>, never stored).</summary>
    public string ApprovalStatusName { get; set; } = ImportOperatorApprovalStates.Requested;

    public Guid? DecidedByAuthorityUserId { get; set; }

    public DateTimeOffset? ApprovalDecidedOn { get; set; }

    public DateTimeOffset? ApprovalCompletedOn { get; set; }

    /// <summary>Rotation: the MAC key version the business created.</summary>
    public int? CompletedMacKeyVersion { get; set; }

    /// <summary>Release: the duplicate-ledger entries the business wrote from the Authority's evidence.</summary>
    public int? ReleasedLedgerEntryCount { get; set; }
}

public static class ImportOperatorActions
{
    /// <summary>Release the source keys an unreconciled or integrity-stopped import holds, from the Authority's evidence only (R4).</summary>
    public const string ReleaseImportSourceKeys = "ReleaseImportSourceKeys";

    /// <summary>Create the next duplicate-ledger MAC key version and make it current (R14).</summary>
    public const string RotateImportDuplicateMacKey = "RotateImportDuplicateMacKey";

    public static bool IsKnown(string? action) => action is ReleaseImportSourceKeys or RotateImportDuplicateMacKey;
}

public static class ImportOperatorApprovalStates
{
    public const string Requested = "Requested";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";
    public const string Completed = "Completed";

    /// <summary>Reported only (never stored): a Requested or Approved approval past its expiry.</summary>
    public const string Expired = "Expired";

    public static bool IsOpen(string state) => state is Requested or Approved;
}
