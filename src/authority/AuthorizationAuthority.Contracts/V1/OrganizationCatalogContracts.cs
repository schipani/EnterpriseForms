namespace AuthorizationAuthority.Contracts.V1;

// Phase C14b (design §3.7; OD-C14b-4 A; G21 §4.10; delta-review M5–M8; re-review CM-1, CM-2, X-1, m-1, m-2): organization catalogue heads.
// Private internal contract (/internal/v1/organization-catalogs), snake_case on the wire, business workload credential plus (where stated)
// the delegated user assertion. The Authority recomputes every digest (organization-catalog/v1, EnterpriseForms.Integrity.Catalogs) from
// the bodies it receives; no route accepts an opaque digest as a state, and no route signs anything. Heads: the nine policy types,
// ORGANIZATION_DEFAULTS, LIST_DEPENDENCY, OPTION_AFFINITY. Command states: Prepared → Committed (the commit point; G21 "Registered") →
// Finalized; Abandoned (only from Prepared); RecoveryBlocked.

/// <summary>Canonical body rows (wire mirror of EnterpriseForms.Integrity.Catalogs.*RowV1).</summary>
public sealed record CatalogOptionPolicyRow(Guid CatalogOptionId, bool IsOptionEnabled, string? CatalogOptionKey = null, Guid? FormDefinitionId = null);

public sealed record CatalogOptionAffinityRow(Guid OptionGeographicAffinityId, string CatalogTypeKey, Guid CatalogOptionId, Guid? CountryId, Guid? GeographicRegionId, int AffinityPriority);

public sealed record CatalogListConfigurationRow(Guid OrganizationListConfigurationId, Guid OptionListId, bool IsListEnabled, Guid? DefaultOptionListItemId);

public sealed record CatalogListDependencyRow(Guid ListOptionDependencyId, Guid ParentOptionListItemId, Guid ChildOptionListItemId, int DependencySortOrder);

public sealed record CatalogOrganizationDefaultsRow(string DefaultCountryCode, Guid? DefaultRegionId, string DefaultIanaTimeZoneId, string DefaultLanguageCode, string DefaultDateFormatPresetKey, string DefaultNumberFormatPresetKey);

/// <summary>The complete canonical body of one head (never a delta).</summary>
public sealed record OrganizationCatalogBody(
    string CatalogTypeKey,
    IReadOnlyList<CatalogOptionPolicyRow>? OptionPolicies = null,
    IReadOnlyList<CatalogOptionAffinityRow>? OptionAffinities = null,
    IReadOnlyList<CatalogListConfigurationRow>? ListConfigurations = null,
    IReadOnlyList<CatalogListDependencyRow>? ListDependencies = null,
    CatalogOrganizationDefaultsRow? OrganizationDefaults = null);

public sealed record OrganizationCatalogHeadsQuery(Guid OrganizationId, IReadOnlyList<string>? CatalogTypeKeys = null);

/// <summary>The head's pending command (Prepared, or Committed and not yet Finalized).</summary>
public sealed record PendingCatalogCommand(Guid OrganizationCatalogCommandId, string CommandStateName, long CandidateHeadRevision, string CandidatePolicyDigestHex, DateTimeOffset PreparedOn, DateTimeOffset ExpiresOn);

/// <summary>
/// One head. <c>Finalized</c>: visible rows must reproduce <c>CommittedPolicyDigestHex</c>. <c>Committed</c>: they must reproduce the committed
/// digest when the business's finalize marker names <c>CommittedCommandId</c>, and <c>PreviousPolicyDigestHex</c> otherwise (CM-1).
/// <c>RecoveryBlocked</c> and <c>Missing</c>: fail closed.
/// </summary>
/// <remarks>
/// Review m-2: <c>PreviousHeadRevision</c> is the revision whose digest is <c>PreviousPolicyDigestHex</c> (Committed only); a write validated
/// against the previous digest fences that revision. Review M-1: <c>BaselineProvenanceName</c> is the provenance of the head's first
/// registration (bootstrap or onboarding), sticky for the head's lifetime; <c>HeadProvenanceName</c> is the provenance of its latest
/// registration.
/// </remarks>
public sealed record OrganizationCatalogHeadView(string CatalogTypeKey, string HeadStateName, long HeadRevision, string? CommittedPolicyDigestHex, Guid? CommittedCommandId, string? PreviousPolicyDigestHex, string? HeadProvenanceName, DateTimeOffset? HeadModifiedOn, PendingCatalogCommand? PendingCommand,
    long? PreviousHeadRevision = null, string? BaselineProvenanceName = null);

public sealed record OrganizationCatalogHeads(Guid OrganizationId, string DigestScheme, bool Bootstrapped, IReadOnlyList<OrganizationCatalogHeadView> Heads, Guid CorrelationId,
    OrganizationLanguageEntitlement? LanguageEntitlement = null);

/// <summary>The committed body of a head (default), or the body a given command wrote for it (a candidate, a committed or an abandoned one).</summary>
public sealed record OrganizationCatalogHeadBodyQuery(Guid OrganizationId, string CatalogTypeKey, Guid? OrganizationCatalogCommandId = null);

public sealed record OrganizationCatalogHeadBody(string CatalogTypeKey, long HeadRevision, string PolicyDigestHex, OrganizationCatalogBody Body, Guid OrganizationCatalogCommandId, string CommandStateName, Guid CorrelationId);

/// <summary>
/// Prepare (delegated user; Idempotency-Key header): <c>ExpectedHeadRevisions</c> names EVERY head the change validated against and must
/// include every moved head (multi-head CAS, M6); <c>CandidateBodies</c> the complete post-change body of each moved head.
/// </summary>
/// <remarks>
/// Review m-12: <c>ReferenceListDependencies</c> are the global (reference) list dependency edges from the build-verified reference snapshot
/// that touch the candidate's list items; the Authority includes them in the cycle check (it cannot see the global rows itself).
/// </remarks>
public sealed record PrepareOrganizationCatalogCommandRequest(Guid OrganizationId, Guid OrganizationCatalogCommandId, string CommandKindName, IReadOnlyList<CatalogPolicyFenceEntry> ExpectedHeadRevisions, IReadOnlyList<OrganizationCatalogBody> CandidateBodies, string? ChangeReason = null,
    IReadOnlyList<ReferenceListDependency>? ReferenceListDependencies = null);

/// <summary>A global list dependency edge (parent item → child item) of the verified reference snapshot.</summary>
public sealed record ReferenceListDependency(Guid ParentOptionListItemId, Guid ChildOptionListItemId);

public sealed record OrganizationCatalogCommandHead(string CatalogTypeKey, long PreviousHeadRevision, long CandidateHeadRevision, string PreviousPolicyDigestHex, string CandidatePolicyDigestHex);

public sealed record OrganizationCatalogCommandView(Guid OrganizationCatalogCommandId, Guid OrganizationId, string CommandKindName, string CommandStateName, IReadOnlyList<OrganizationCatalogCommandHead> MovedHeads, IReadOnlyList<CatalogPolicyFenceEntry> ValidatedHeadRevisions,
    DateTimeOffset PreparedOn, DateTimeOffset ExpiresOn, DateTimeOffset? CommittedOn, DateTimeOffset? ResolvedOn, string? ResolutionReasonCode, Guid CorrelationId);

public sealed record OrganizationCatalogCommandReference(Guid OrganizationId);

public sealed record CatalogPolicyDigestEntry(string CatalogTypeKey, string PolicyDigestHex);

/// <summary>
/// Finalize a Committed command (business workload only): the digests of the business's now-visible rows (each must equal the committed
/// digest) and the operation id its untrusted finalize marker names (review m-5: must be the committed command).
/// </summary>
public sealed record FinalizeOrganizationCatalogCommandRequest(Guid OrganizationId, IReadOnlyList<CatalogPolicyDigestEntry> ObservedDigests, Guid FinalizeMarkerCommandId);

/// <summary>Abandon a Prepared command (never a Committed one; business workload only): an upper-case reason code.</summary>
public sealed record AbandonOrganizationCatalogCommandRequest(Guid OrganizationId, string ReasonCode);

/// <summary>
/// A Committed command whose switched rows verify against neither the committed nor the previous digest (business workload only): the
/// observed digest of every moved head. The command is blocked only when one of them matches neither; otherwise nothing changes.
/// </summary>
public sealed record BlockOrganizationCatalogCommandRequest(Guid OrganizationId, string ReasonCode, IReadOnlyList<CatalogPolicyDigestEntry> ObservedDigests);

/// <summary>
/// Business workload only (review M-2). The observed digest is required; a report whose digest equals the committed digest (or, while the
/// head is Committed, the previous digest) is not a mismatch and changes nothing.
/// </summary>
public sealed record ReportOrganizationCatalogMismatchRequest(Guid OrganizationId, string CatalogTypeKey, long ObservedHeadRevision, string ObservedPolicyDigestHex, string ReasonCode);

/// <summary>
/// CM-2 bootstrap of an existing organization (business worker's workload identity only; accepted only while the Authority has no head for
/// the organization). The nine policy heads are registered as the empty set without any business data (provenance Command). The
/// ORGANIZATION_DEFAULTS body, and LIST_DEPENDENCY / OPTION_AFFINITY bodies when rows exist, come from BusinessDb and are accepted only as
/// TrustOnFirstUse where the Authority's deployment permits it (Development/Testing); production refuses (the attested path is not
/// implemented in C14b). An empty or absent LIST_DEPENDENCY / OPTION_AFFINITY body registers the empty set (provenance Command).
/// </summary>
public sealed record BootstrapOrganizationCatalogueHeadsRequest(Guid OrganizationId, OrganizationCatalogBody OrganizationDefaultsBody, OrganizationCatalogBody? ListDependencyBody = null, OrganizationCatalogBody? OptionAffinityBody = null);

/// <summary>
/// Operator plane (m13; operator credential only, never the business workload): reconciliation of a RecoveryBlocked head. A dry run returns
/// the statement both approvers sign; execution needs two ES256 approvals from distinct registered approvers (DR-C7-3 pattern). The
/// Authority re-registers the head from its OWN journalled committed body (never from business data) as a new Committed revision; the
/// business then rebuilds and verifies its rows and finalizes it, or blocks it again.
/// </summary>
public sealed record OrganizationCatalogReconciliationRequest(Guid OperationId, Guid ConfirmOrganizationId, string CatalogTypeKey, string Justification, string IncidentReference, bool DryRun, IReadOnlyList<string>? Approvals = null);

/// <summary>What each approver signs (canonical JSON; its SHA-256 is the <c>statement_sha256</c> claim; target_authority_user_id is the empty id).</summary>
public sealed record OrganizationCatalogReconciliationStatement(int StatementVersion, Guid OperationId, string OperationKind, Guid OrganizationId, string CatalogTypeKey, long HeadRevision, string CommittedPolicyDigestHex,
    Guid CommittedCommandId, string Justification, string IncidentReference);

public sealed record OrganizationCatalogReconciliationResponse(bool DryRun, bool Eligible, string? RefusalCode, Guid OperationId, string OperationKind, Guid OrganizationId, string CatalogTypeKey, string? HeadStateName, long HeadRevision,
    string? CommittedPolicyDigestHex, string ApprovalStatementJson, string ApprovalStatementSha256, string ApprovalAssurance, string ApprovalAssuranceMode, long? ReconciledHeadRevision, bool Replayed, Guid CorrelationId);

public static class OrganizationCatalogReconciliationKinds
{
    public const string HeadReconciliation = "CATALOG_HEAD_RECONCILIATION";
}

/// <summary>Stable error codes of the catalogue head protocol.</summary>
public static class OrganizationCatalogErrorCodes
{
    /// <summary>409 (retryable after revalidation): a fenced head is not at the fenced revision.</summary>
    public const string PolicyChanged = "CATALOG_POLICY_CHANGED";

    /// <summary>
    /// 409 (retryable): the head is Committed and not yet Finalized and the write validated against the previous revision (review m-1); also
    /// emitted by business-only checks while a head they validate against is Committed and not Finalized (m-2).
    /// </summary>
    public const string PolicyPending = "CATALOG_POLICY_PENDING";

    /// <summary>Business: the heads or the rows could not be verified (fail closed).</summary>
    public const string IntegrityUnverified = "CATALOG_INTEGRITY_UNVERIFIED";

    /// <summary>409: an expected head revision of a command is stale (the business answers 412).</summary>
    public const string HeadRevisionStale = "CATALOG_HEAD_REVISION_STALE";

    /// <summary>409 (retryable): a head the command moves or validates against has a pending command; never superseded.</summary>
    public const string CommandPending = "CATALOG_COMMAND_PENDING";

    /// <summary>409: a head is RecoveryBlocked (fails closed until operator recovery).</summary>
    public const string RecoveryBlocked = "CATALOG_RECOVERY_BLOCKED";

    /// <summary>409: the organization has no head for a key (not bootstrapped).</summary>
    public const string HeadMissing = "CATALOG_HEAD_MISSING";

    /// <summary>409: bootstrap refused because the organization already has heads.</summary>
    public const string AlreadyBootstrapped = "CATALOG_ALREADY_BOOTSTRAPPED";

    /// <summary>403: trust-on-first-use bootstrap is not permitted in this deployment (the attested path is required).</summary>
    public const string BootstrapNotPermitted = "CATALOG_BOOTSTRAP_NOT_PERMITTED";

    /// <summary>422: a malformed body, key set or request.</summary>
    public const string BodyInvalid = "CATALOG_BODY_INVALID";

    /// <summary>422: a moved head's candidate equals its committed state.</summary>
    public const string NoChange = "CATALOG_NO_CHANGE";

    /// <summary>422: an organization default (settings or list configuration) would be disabled.</summary>
    public const string DefaultDisabled = "ORGANIZATION_DEFAULT_DISABLED";

    /// <summary>422: <c>en</c> (the translation fallback) would be disabled.</summary>
    public const string FallbackLanguageRequired = "CATALOG_FALLBACK_LANGUAGE_REQUIRED";

    /// <summary>422: organization list dependencies would form a cycle.</summary>
    public const string DependencyCycle = "DEPENDENCY_CYCLE";

    /// <summary>403: the caller lacks the manage permission of a moved head (also at Commit, after a revocation).</summary>
    public const string PermissionRequired = "CATALOG_PERMISSION_REQUIRED";

    /// <summary>422: a FIELD_OPTION row names a form or option that is absent, foreign, inactive or not readable by the caller (one code for all).</summary>
    public const string EntryUnavailable = "CATALOG_ENTRY_UNAVAILABLE";

    /// <summary>409: a finalize whose observed digests are not the committed digests (nothing changes).</summary>
    public const string SwitchUnverified = "CATALOG_SWITCH_UNVERIFIED";

    /// <summary>409: the command is not in a state that admits the request.</summary>
    public const string CommandStateInvalid = "CATALOG_COMMAND_STATE_INVALID";

    /// <summary>409: a Prepared command expired before it was committed (it is abandoned).</summary>
    public const string CommandExpired = "CATALOG_COMMAND_EXPIRED";

    /// <summary>409: reconciliation needs a RecoveryBlocked head.</summary>
    public const string HeadNotBlocked = "CATALOG_HEAD_NOT_BLOCKED";

    /// <summary>422: outside Development/Testing an onboarding request must carry the explicit country and derived defaults (review M-4 b).</summary>
    public const string InitialDefaultsRequired = "CATALOG_INITIAL_DEFAULTS_REQUIRED";

    /// <summary>409: the Authority's own stored committed body does not reproduce the head's committed digest (no reconciliation; alerted).</summary>
    public const string JournalBodyMismatch = "CATALOG_JOURNAL_BODY_MISMATCH";
}
