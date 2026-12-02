using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Common.Authority;

// Phase C14b (design §3.7; OD-C14b-4 A; G21 §4.10; delta-review dispositions M5–M8, m4, m13): the Authority-held organization catalogue
// heads. Private contract, snake_case on the wire, mirrored from AuthorizationAuthority.Contracts.V1.OrganizationCatalogContracts. The
// canonical bodies and the organization-catalog/v1 digest are EnterpriseForms.Integrity.Catalogs (shared, identical on both sides).
//
// Heads (M5): the nine policy types, ORGANIZATION_DEFAULTS (settings defaults + list configurations), LIST_DEPENDENCY, OPTION_AFFINITY.
// A head serves its last REGISTERED state (revision + Authority-computed digest) until the business has switched to a newer one.
//
// Command protocol (M6/M7; the Authority is the only commit point; nothing is ever inferred from BusinessDb rows):
//   0. Verify-before-change: GetHeadsAsync, then verify the visible rows of EVERY head the change validates against; on any mismatch
//      refuse CATALOG_INTEGRITY_UNVERIFIED and ReportIntegrityMismatchAsync. Missing heads fail closed (bootstrap first, M8).
//   1. Stage the candidate rows invisibly (tagged with the command id the business chooses) — never visible before step 4.
//   2. SubmitCommandAsync: expected revisions of EVERY head validated against (multi-head CAS) and the complete canonical candidate
//      BODY of every head that changes. The Authority checks the caller's permission per head itself, validates the bodies against each
//      other and its own facts, recomputes the digests, journals the bodies (replayable, G14) and commits the command: each moved head
//      gets one pending candidate revision. At most one pending command per head; any other command on it is refused
//      (CATALOG_COMMAND_PENDING; never superseded). A refused command commits nothing: the business discards its staged rows.
//   3. While pending, reads serve the last registered state and every fence on a moved head is refused (CATALOG_POLICY_CHANGED, retryable).
//   4. Switch: verify the staged rows against the Authority-computed candidate digests, make them visible, then ResolveCommandAsync
//      (Registered). If the business cannot verify them (lost or tampered staging), it rebuilds them from GetHeadBodyAsync (the journalled
//      candidate body) or resolves RecoveryBlocked: the head fails closed until the separately authorized operator recovery (m13).
//   After a lost response the business asks GetCommandAsync; it never decides from its own rows. There is no business-initiated
//   abandonment of a committed command.
// Fences (M5, m4): content Prepare (PrepareContentChangeRequest.CatalogPolicyFence) and the import registration payload carry the
// registered revisions of the heads validation consulted (FIELD_OPTION and LIST_OPTION whenever an option field is validated;
// LIST_DEPENDENCY for dependent fields; ORGANIZATION_DEFAULTS when list enablement is consulted; TIME_ZONE for import execution).
// OPTION_AFFINITY is never fenced. Refusals: 409 CATALOG_POLICY_CHANGED (advanced or pending; retryable after revalidation),
// 409 CATALOG_RECOVERY_BLOCKED, 409 CATALOG_HEAD_MISSING.

/// <summary>Head states reported by the Authority.</summary>
public static class OrganizationCatalogHeadStates
{
    /// <summary>The head has a registered state (possibly with one pending command).</summary>
    public const string Registered = "Registered";

    /// <summary>The business could not verify (a reported mismatch or an unswitchable command): the head fails closed until operator recovery.</summary>
    public const string RecoveryBlocked = "RecoveryBlocked";

    /// <summary>No head (the organization is not bootstrapped): fail closed for that type; no command is accepted.</summary>
    public const string Missing = "Missing";
}

/// <summary>States of a committed catalogue command.</summary>
public static class OrganizationCatalogCommandStates
{
    /// <summary>Committed by the Authority (bodies journalled); the business has not yet switched.</summary>
    public const string Pending = "Pending";

    /// <summary>The business switched and the heads' registered state is the command's.</summary>
    public const string Registered = "Registered";

    /// <summary>The business could not switch; the moved heads are RecoveryBlocked.</summary>
    public const string RecoveryBlocked = "RecoveryBlocked";

    /// <summary>Discarded only through the separately authorized operator recovery (never by the business runtime).</summary>
    public const string Abandoned = "Abandoned";
}

/// <summary>How a head's registered state came to be.</summary>
public static class OrganizationCatalogHeadProvenances
{
    public const string AttestedBaseline = "AttestedBaseline";
    public const string Onboarding = "Onboarding";
    public const string Command = "Command";
}

/// <summary>Command kinds (closed set; audit vocabulary).</summary>
public static class OrganizationCatalogCommandKinds
{
    public const string OptionPolicyUpdate = "OPTION_POLICY_UPDATE";
    public const string OrganizationSettingsUpdate = "ORGANIZATION_SETTINGS_UPDATE";
    public const string ListConfigurationUpdate = "LIST_CONFIGURATION_UPDATE";
    public const string ListDependencyUpdate = "LIST_DEPENDENCY_UPDATE";
    public const string OptionAffinityUpdate = "OPTION_AFFINITY_UPDATE";
}

/// <summary>One head revision a validating write or a command checked against (a fence entry or a multi-head CAS precondition).</summary>
public sealed record CatalogPolicyFenceEntry(string CatalogTypeKey, long HeadRevision);

/// <summary>Batched head read (null keys: all twelve). The delegated user (any bound member) or the business workload alone.</summary>
public sealed record OrganizationCatalogHeadsQuery(Guid OrganizationId, IReadOnlyList<string>? CatalogTypeKeys = null);

public sealed record AuthorityPendingCatalogCommand(Guid OrganizationCatalogCommandId, long CandidateHeadRevision, string CandidatePolicyDigestHex, DateTimeOffset CommittedOn);

/// <summary>
/// <c>HeadRevision</c> and <c>RegisteredPolicyDigestHex</c>: the registered state the visible rows must reproduce (null digest only for
/// <c>Missing</c>). A pending command is never served.
/// </summary>
public sealed record AuthorityCatalogHead(string CatalogTypeKey, string HeadStateName, long HeadRevision, string? RegisteredPolicyDigestHex, string? HeadProvenanceName, Guid? RegisteredCommandId, DateTimeOffset? HeadModifiedOn, AuthorityPendingCatalogCommand? PendingCommand);

public sealed record AuthorityCatalogHeads(Guid OrganizationId, string DigestScheme, bool Bootstrapped, IReadOnlyList<AuthorityCatalogHead> Heads, Guid CorrelationId);

/// <summary>A journalled body: the registered state (null revision) or one candidate/historic revision of a head.</summary>
public sealed record OrganizationCatalogHeadBodyQuery(Guid OrganizationId, string CatalogTypeKey, long? HeadRevision = null);

public sealed record AuthorityCatalogHeadBody(string CatalogTypeKey, long HeadRevision, string PolicyDigestHex, OrganizationCatalogBodyV1 Body, bool IsRegistered, Guid CorrelationId);

/// <summary>
/// One command (delegated user; Idempotency-Key header bound to the canonical request): <c>ExpectedHeadRevisions</c> names EVERY head the
/// change validated against (it must include every changed head); <c>CandidateBodies</c> the complete post-change body of each moved
/// head. Optional reason (≤ 500 characters, journalled only on the Authority audit stream).
/// </summary>
public sealed record SubmitOrganizationCatalogCommandRequest(Guid OrganizationId, Guid OrganizationCatalogCommandId, string CommandKindName, IReadOnlyList<CatalogPolicyFenceEntry> ExpectedHeadRevisions, IReadOnlyList<OrganizationCatalogBodyV1> CandidateBodies, string? ChangeReason = null);

public sealed record AuthorityCatalogCommandHead(string CatalogTypeKey, long PreviousHeadRevision, long CandidateHeadRevision, string PreviousPolicyDigestHex, string CandidatePolicyDigestHex);

public sealed record AuthorityCatalogCommand(Guid OrganizationCatalogCommandId, Guid OrganizationId, string CommandKindName, string CommandStateName, IReadOnlyList<AuthorityCatalogCommandHead> MovedHeads, IReadOnlyList<CatalogPolicyFenceEntry> ValidatedHeadRevisions, DateTimeOffset CommittedOn, DateTimeOffset? ResolvedOn, Guid CorrelationId);

/// <summary>
/// The business's switch outcome: <c>Registered</c> with the digests of its now-visible rows (each must equal the candidate digest), or
/// <c>RecoveryBlocked</c> with an upper-case reason code. The preparing user or the business workload.
/// </summary>
public sealed record ResolveOrganizationCatalogCommandRequest(Guid OrganizationId, string Resolution, IReadOnlyList<CatalogPolicyDigestEntry>? ObservedDigests = null, string? ReasonCode = null);

public sealed record CatalogPolicyDigestEntry(string CatalogTypeKey, string PolicyDigestHex);

/// <summary>Visible rows of a head do not reproduce its registered state: the head becomes RecoveryBlocked; incident on the Authority audit stream.</summary>
public sealed record ReportOrganizationCatalogMismatchRequest(Guid OrganizationId, string CatalogTypeKey, long ObservedHeadRevision, string? ObservedPolicyDigestHex, string ReasonCode);

/// <summary>
/// M8: one-time, idempotent registration of all twelve heads of an existing organization from its current rows, provenance
/// <c>AttestedBaseline</c> (declared residual: trusts BusinessDb at bootstrap). Business workload only. Accepted only while the
/// organization has no head at all; an identical replay returns the heads; anything else is refused (CATALOG_ALREADY_BOOTSTRAPPED).
/// </summary>
public sealed record BootstrapOrganizationCatalogueHeadsRequest(Guid OrganizationId, IReadOnlyList<OrganizationCatalogBodyV1> Bodies);

/// <summary>Phase C14b: the organization catalogue head port. No generic signing; every decision is the Authority's.</summary>
public interface IOrganizationCatalogAuthority
{
    /// <param name="user">null: the business workload alone.</param>
    Task<AuthorityCatalogHeads> GetHeadsAsync(DelegatedUserContext? user, OrganizationCatalogHeadsQuery query, CancellationToken cancellationToken);

    Task<AuthorityCatalogHeadBody> GetHeadBodyAsync(DelegatedUserContext? user, OrganizationCatalogHeadBodyQuery query, CancellationToken cancellationToken);

    /// <summary>The commit point (idempotent by key and canonical request).</summary>
    Task<AuthorityCatalogCommand> SubmitCommandAsync(DelegatedUserContext user, SubmitOrganizationCatalogCommandRequest request, string idempotencyKey, CancellationToken cancellationToken);

    Task<AuthorityCatalogCommand> GetCommandAsync(DelegatedUserContext? user, Guid organizationId, Guid organizationCatalogCommandId, CancellationToken cancellationToken);

    /// <summary>Idempotent: resolving a resolved command with the same outcome returns it.</summary>
    Task<AuthorityCatalogCommand> ResolveCommandAsync(DelegatedUserContext? user, Guid organizationCatalogCommandId, ResolveOrganizationCatalogCommandRequest request, CancellationToken cancellationToken);

    Task<AuthorityCatalogHead> ReportIntegrityMismatchAsync(DelegatedUserContext? user, ReportOrganizationCatalogMismatchRequest request, CancellationToken cancellationToken);

    Task<AuthorityCatalogHeads> BootstrapHeadsAsync(BootstrapOrganizationCatalogueHeadsRequest request, CancellationToken cancellationToken);
}
