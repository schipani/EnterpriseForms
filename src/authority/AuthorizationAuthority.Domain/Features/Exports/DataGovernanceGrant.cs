namespace AuthorizationAuthority.Domain.Features.Exports;

/// <summary>
/// Phase C17 (OD-AI-15): the independent data-governance approval a <c>FullTenantAuthorized</c> or <c>MigrationPackage</c> export needs.
/// Requested by an OrganizationOwner (step-up), approved by a <b>different</b> OrganizationOwner or Security Administrator (step-up),
/// and, for a cross-organization migration package, also by an OrganizationOwner of the target organization. Valid for 24 hours unless
/// executed; executed exactly once by the export authorization it authorizes. Evidence, not a security command: it never advances the
/// organization authorization revision and never grants record access outside that one export.
/// </summary>
public sealed class DataGovernanceGrant
{
    public Guid DataGovernanceGrantId { get; set; }

    public Guid OrganizationId { get; set; }

    public string ExportIntentName { get; set; } = string.Empty;

    public string GrantScopeKindName { get; set; } = DataGovernanceGrantScopeKinds.Organization;

    public Guid? ScopeFormDefinitionId { get; set; }

    /// <summary>MigrationPackage only: another organization the package is destined for (null: the same organization).</summary>
    public Guid? TargetOrganizationId { get; set; }

    public bool RecordHistoryIncluded { get; set; }

    public string GrantRequestReason { get; set; } = string.Empty;

    public Guid RequestedByUserId { get; set; }

    public DateTimeOffset GrantRequestedOn { get; set; }

    public DateTimeOffset GrantExpiresOn { get; set; }

    public string GrantStatusName { get; set; } = DataGovernanceGrantStatuses.Requested;

    public Guid? ApprovedByUserId { get; set; }

    public DateTimeOffset? GrantDecidedOn { get; set; }

    public Guid? TargetApprovedByUserId { get; set; }

    public DateTimeOffset? TargetApprovedOn { get; set; }

    public Guid? ExecutedExportAuthorizationId { get; set; }

    public Guid? ExecutedExportJobId { get; set; }

    public DateTimeOffset? GrantExecutedOn { get; set; }

    public DateTimeOffset? GrantRevokedOn { get; set; }

    public Guid? GrantRevokedByUserId { get; set; }

    public string? GrantRevocationReasonCode { get; set; }

    public long GrantRevision { get; set; } = 1;

    /// <summary>The effective status at <paramref name="now"/>: an undecided or unexecuted grant past its expiry is <c>Expired</c> (computed lazily).</summary>
    public string EffectiveStatus(DateTimeOffset now) =>
        GrantStatusName is DataGovernanceGrantStatuses.Requested or DataGovernanceGrantStatuses.Approved && now >= GrantExpiresOn ? DataGovernanceGrantStatuses.Expired : GrantStatusName;

    /// <summary>Approved by the source organization and (cross-organization) by the target organization, unexpired and unexecuted.</summary>
    public bool IsExecutable(DateTimeOffset now) =>
        EffectiveStatus(now) == DataGovernanceGrantStatuses.Approved && (TargetOrganizationId is null || TargetApprovedByUserId is not null);
}

public static class DataGovernanceGrantStatuses
{
    public const string Requested = "Requested";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";
    public const string Revoked = "Revoked";
    public const string Executed = "Executed";
    public const string Expired = "Expired";
}

public static class DataGovernanceGrantScopeKinds
{
    /// <summary>Every form of the organization.</summary>
    public const string Organization = "Organization";

    /// <summary>One form (child forms reached through related records included).</summary>
    public const string Form = "Form";
}
