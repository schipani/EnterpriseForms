namespace AuthorizationAuthority.Domain.Features.OrganizationCatalogs;

/// <summary>
/// Phase C14b (design §3.7; delta-review M5–M8; re-review CM-1, X-1): one Authority-held head per (organization, head key).
/// <c>HeadRevision</c>/<c>CommittedPolicyDigest</c>/<c>CommittedCatalogCommandId</c> are the state committed by the Authority (the commit
/// point). While the head is <c>Committed</c> (the business has not finalized its switch), <c>PreviousPolicyDigest</c> keeps the state
/// before it: business readers verify against the committed digest when their untrusted finalize marker names the committed command, and
/// against the previous digest otherwise. At most one pending command per head (<c>PendingCatalogCommandId</c>: a Prepared or a
/// Committed-not-Finalized command). A head is never deleted and its revision only grows; a RecoveryBlocked head fails closed until the
/// separately authorized operator recovery.
/// </summary>
public sealed class OrganizationCatalogHead
{
    public Guid OrganizationCatalogHeadId { get; set; }

    public Guid OrganizationId { get; set; }

    public string CatalogTypeKey { get; set; } = string.Empty;

    public long HeadRevision { get; set; }

    /// <summary>SHA-256 organization-catalog/v1 of the committed body (32 bytes).</summary>
    public byte[] CommittedPolicyDigest { get; set; } = [];

    public Guid CommittedCatalogCommandId { get; set; }

    /// <summary>The digest before the committed command while the head is Committed (not yet finalized); null otherwise.</summary>
    public byte[]? PreviousPolicyDigest { get; set; }

    /// <summary>The provenance of the head's latest registration (Command after any command; see <see cref="BaselineProvenanceName"/>).</summary>
    public string HeadProvenanceName { get; set; } = OrganizationCatalogHeadProvenances.Command;

    /// <summary>
    /// Review M-1: the provenance of the head's first registration (bootstrap or onboarding), sticky for its lifetime (trigger-enforced).
    /// A TrustOnFirstUse baseline stays visible after later commands, because their bodies may carry unedited baseline rows.
    /// </summary>
    public string BaselineProvenanceName { get; set; } = OrganizationCatalogHeadProvenances.Command;

    public string HeadStateName { get; set; } = OrganizationCatalogHeadStates.Finalized;

    public Guid? PendingCatalogCommandId { get; set; }

    public DateTimeOffset HeadCreatedOn { get; set; }

    public DateTimeOffset HeadModifiedOn { get; set; }
}

/// <summary>
/// One catalogue command (the business chooses its id, which tags its staged candidate rows and its finalize marker). Created at Prepare
/// when the Authority accepts it (a refused Prepare leaves only audit-stream evidence). Bootstrap and onboarding registrations are commands
/// too (actor null, Finalized at creation).
/// </summary>
public sealed class OrganizationCatalogCommand
{
    public Guid OrganizationCatalogCommandId { get; set; }

    public Guid OrganizationId { get; set; }

    /// <summary>The bound actor; null for bootstrap and onboarding.</summary>
    public Guid? ActorIdentityBindingId { get; set; }

    /// <summary>The actor's Authority user (its permission is re-checked at Commit); null for bootstrap and onboarding.</summary>
    public Guid? ActorAuthorityUserId { get; set; }

    public string CommandKindName { get; set; } = string.Empty;

    /// <summary>Null for bootstrap and onboarding (not idempotency-keyed requests).</summary>
    public string? CommandIdempotencyKey { get; set; }

    public byte[] CommandRequestDigest { get; set; } = [];

    public string CommandStateName { get; set; } = OrganizationCatalogCommandStates.Prepared;

    /// <summary>Canonical JSON of every (head key, revision) the command validated against (multi-head CAS, re-checked at Commit).</summary>
    public string ValidatedHeadRevisionsJson { get; set; } = "[]";

    public string? CommandReasonText { get; set; }

    /// <summary>
    /// Review m-12: canonical JSON of the global (reference) list dependency edges the Prepare request supplied, or null. Kept with the
    /// command so Commit repeats the cycle check over the then-committed organization dependencies plus the same global edges.
    /// </summary>
    public string? ReferenceListDependenciesJson { get; set; }

    public Guid CorrelationIdentifier { get; set; }

    public DateTimeOffset CommandPreparedOn { get; set; }

    public DateTimeOffset CommandExpiresOn { get; set; }

    public DateTimeOffset? CommandCommittedOn { get; set; }

    /// <summary>When the command reached a terminal state (Finalized, Abandoned, RecoveryBlocked).</summary>
    public DateTimeOffset? CommandResolvedOn { get; set; }

    public string? ResolutionReasonCode { get; set; }
}

/// <summary>
/// The immutable body of one head revision (the replayable policy body, G14): canonical JSON of the organization-catalog/v1 body and its
/// Authority-computed digest, written at Prepare (a candidate) and in force once its command is Committed. Unique per (command, head key);
/// an abandoned candidate's row stays as immutable evidence (it was never in force), so a revision number may have several candidate rows
/// but at most one of a Committed (or later) command.
/// </summary>
public sealed class OrganizationCatalogHeadRevision
{
    public Guid OrganizationCatalogHeadRevisionId { get; set; }

    public Guid OrganizationId { get; set; }

    public string CatalogTypeKey { get; set; } = string.Empty;

    public long HeadRevision { get; set; }

    public Guid OrganizationCatalogCommandId { get; set; }

    public byte[] PolicyDigest { get; set; } = [];

    public string PolicyBodyJson { get; set; } = "{}";

    public string DigestSchemeName { get; set; } = string.Empty;

    public DateTimeOffset RevisionCreatedOn { get; set; }
}

/// <summary>Head states (X-1 vocabulary). <c>Missing</c> is reported only (no row).</summary>
public static class OrganizationCatalogHeadStates
{
    public const string Committed = "Committed";
    public const string Finalized = "Finalized";
    public const string RecoveryBlocked = "RecoveryBlocked";
    public const string Missing = "Missing";
}

/// <summary>Command states (X-1): Prepared → Committed (the commit point; G21 "Registered") → Finalized; Abandoned (only from Prepared); RecoveryBlocked.</summary>
public static class OrganizationCatalogCommandStates
{
    public const string Prepared = "Prepared";
    public const string Committed = "Committed";
    public const string Finalized = "Finalized";
    public const string Abandoned = "Abandoned";
    public const string RecoveryBlocked = "RecoveryBlocked";
}

/// <summary>
/// Head provenance (X-1): Command (an authorized command, an onboarding registration, or an empty set known to the Authority), Attested (G21
/// §6 two-approver evidence comparison; not implemented in C14b), TrustOnFirstUse (Development/Test bootstrap only).
/// </summary>
public static class OrganizationCatalogHeadProvenances
{
    public const string Command = "Command";
    public const string Attested = "Attested";
    public const string TrustOnFirstUse = "TrustOnFirstUse";
}

public static class OrganizationCatalogCommandKinds
{
    public const string OptionPolicyUpdate = "OPTION_POLICY_UPDATE";
    public const string OrganizationSettingsUpdate = "ORGANIZATION_SETTINGS_UPDATE";
    public const string ListConfigurationUpdate = "LIST_CONFIGURATION_UPDATE";
    public const string ListDependencyUpdate = "LIST_DEPENDENCY_UPDATE";
    public const string OptionAffinityUpdate = "OPTION_AFFINITY_UPDATE";

    /// <summary>Internal: the bootstrap of an existing organization (CM-2).</summary>
    public const string Bootstrap = "BOOTSTRAP";

    /// <summary>Internal: the initial heads of an onboarded organization (OD-C14b-8).</summary>
    public const string Onboarding = "ONBOARDING";

    /// <summary>
    /// Operator plane (m13): the dual-approved re-registration of a RecoveryBlocked head from the Authority's own journalled committed body.
    /// The command id is the operation id; it is Committed at creation and is finalized (or blocked again) by the business like any other.
    /// </summary>
    public const string Reconciliation = "RECONCILIATION";

    /// <summary>The kinds without an organization member as actor (no identity binding, no idempotency key).</summary>
    public static readonly IReadOnlySet<string> WithoutMember = new HashSet<string>([Bootstrap, Onboarding, Reconciliation], StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> Submittable = new HashSet<string>([OptionPolicyUpdate, OrganizationSettingsUpdate, ListConfigurationUpdate, ListDependencyUpdate, OptionAffinityUpdate], StringComparer.Ordinal);
}
