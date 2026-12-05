using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Common.Authority;

// Phase C14b (design §3.7; OD-C14b-4 A; G21 §4.10; delta-review M5–M8, m4, m13; re-review CM-1, CM-2, X-1, m-1, m-2): the Authority-held
// organization catalogue heads. Private contract, snake_case on the wire, mirrored from AuthorizationAuthority.Contracts.V1
// .OrganizationCatalogContracts. The canonical bodies and the organization-catalog/v1 digest are EnterpriseForms.Integrity.Catalogs (shared,
// identical on both sides).
//
// Heads (M5): the nine policy types, ORGANIZATION_DEFAULTS (settings defaults + list configurations), LIST_DEPENDENCY, OPTION_AFFINITY.
// Command states (X-1): Prepared -> Committed (the Authority's commit point; G21 calls it "Registered") -> Finalized; Abandoned (only from
// Prepared); RecoveryBlocked. Head states: Finalized, Committed (committed, business switch not yet finalized), RecoveryBlocked, Missing.
//
// Protocol (no outcome after the commit point is ever derived from BusinessDb rows):
//   0. Verify-before-change: GetHeadsAsync, then verify the visible rows of EVERY head the change validates against (rule below); on a
//      mismatch refuse CATALOG_INTEGRITY_UNVERIFIED and ReportIntegrityMismatchAsync. Missing heads (not bootstrapped) fail closed.
//   1. PrepareCommandAsync: expected revisions of EVERY head validated against (multi-head CAS) and the complete canonical candidate BODY of
//      each moved head. The Authority checks the permission per head itself, validates the bodies, recomputes the digests, stores the
//      candidates. No head moves; at most one pending command per head (a new command on it is refused, CATALOG_COMMAND_PENDING).
//   2. Stage the candidate rows invisibly, tagged with the command id; verify them against the Authority's candidate digests. If staging
//      fails, AbandonCommandAsync (harmless: the candidate was never in force).
//   3. CommitCommandAsync: the commit point. Everything is re-checked against the issuing user's current permissions; any refusal abandons
//      the command (and the business discards its staged rows). The heads become Committed and the bodies are journalled (G14).
//   4. Switch: make the staged rows visible and write the untrusted finalize marker naming the committed command id, in one business
//      transaction; then FinalizeCommandAsync (business workload) with the digests of the visible rows and the marker's command id.
//   Verification rule (CM-1): Finalized -> rows reproduce CommittedPolicyDigestHex. Committed -> rows reproduce CommittedPolicyDigestHex when
//   the finalize marker names CommittedCommandId, and PreviousPolicyDigestHex otherwise (never both silently). Recovery of a Committed head:
//   if the switched rows (or rows rebuilt from GetHeadBodyAsync) verify against the committed digest, write the marker and finalize without
//   operator action; BlockCommandAsync (RecoveryBlocked) only when neither digest verifies (the Authority ignores a block or mismatch report
//   whose observed digest is the committed or previous one). After a lost response, GetCommandAsync decides. Finalize, abandon, block and
//   mismatch are business-workload operations (review M-2); RecoveryBlocked is left only through the operator reconciliation (m13).
//   Fence while a head is Committed: name PreviousHeadRevision when the previous digest was used (refused CATALOG_POLICY_PENDING until the
//   switch is finalized), HeadRevision when the committed digest was used.
// Fences (M5, m4): content Prepare (PrepareContentChangeRequest.CatalogPolicyFence) and the import registration payload carry the committed
// revisions of the heads validation consulted (FIELD_OPTION and LIST_OPTION whenever an option field is validated; LIST_DEPENDENCY for
// dependent fields; ORGANIZATION_DEFAULTS when list enablement is consulted; TIME_ZONE for import execution); never OPTION_AFFINITY.
// Refusals: 409 CATALOG_POLICY_CHANGED (the committed revision is not the fenced one; retryable after revalidation), 409 CATALOG_POLICY_PENDING
// (the fenced revision is the previous one of a Committed, not yet Finalized head; retryable), 409
// CATALOG_RECOVERY_BLOCKED, 409 CATALOG_HEAD_MISSING. Business-only checks (m-2: preferences, designer translations, list binding, publication
// defaults, export zone) refuse CATALOG_POLICY_PENDING while a head they validate against is Committed and not yet Finalized.

/// <summary>Head states reported by the Authority.</summary>
public static class OrganizationCatalogHeadStates
{
    public const string Finalized = "Finalized";

    /// <summary>The Authority committed a command; the business switch is not finalized (see the verification rule above).</summary>
    public const string Committed = "Committed";

    /// <summary>Fails closed (lookups, validating saves, fences) until the separately authorized operator recovery.</summary>
    public const string RecoveryBlocked = "RecoveryBlocked";

    /// <summary>No head (the organization is not bootstrapped): fail closed with CATALOG_INTEGRITY_UNVERIFIED.</summary>
    public const string Missing = "Missing";
}

/// <summary>Command states (X-1).</summary>
public static class OrganizationCatalogCommandStates
{
    public const string Prepared = "Prepared";
    public const string Committed = "Committed";
    public const string Finalized = "Finalized";
    public const string Abandoned = "Abandoned";
    public const string RecoveryBlocked = "RecoveryBlocked";
}

/// <summary>Head provenance (X-1).</summary>
public static class OrganizationCatalogHeadProvenances
{
    public const string Command = "Command";
    public const string Attested = "Attested";
    public const string TrustOnFirstUse = "TrustOnFirstUse";
}

/// <summary>Command kinds (closed set; audit vocabulary).</summary>
public static class OrganizationCatalogCommandKinds
{
    public const string OptionPolicyUpdate = "OPTION_POLICY_UPDATE";
    public const string OrganizationSettingsUpdate = "ORGANIZATION_SETTINGS_UPDATE";
    public const string ListConfigurationUpdate = "LIST_CONFIGURATION_UPDATE";
    public const string ListDependencyUpdate = "LIST_DEPENDENCY_UPDATE";
    public const string OptionAffinityUpdate = "OPTION_AFFINITY_UPDATE";

    /// <summary>
    /// Not submittable by the business: the Authority's operator reconciliation (m13; step-up and two approvers) re-registers a
    /// RecoveryBlocked head from its own committed body as a new Committed revision of a command of this kind; the business then rebuilds
    /// the head's rows from that body (<c>GetHeadBodyAsync</c>), verifies them against the committed digest and finalizes.
    /// </summary>
    public const string Reconciliation = "RECONCILIATION";
}

/// <summary>Error codes of the catalogue head protocol (Authority codes plus the business-only ones).</summary>
public static class OrganizationCatalogErrorCodes
{
    public const string PolicyChanged = "CATALOG_POLICY_CHANGED";
    public const string PolicyPending = "CATALOG_POLICY_PENDING";
    public const string IntegrityUnverified = "CATALOG_INTEGRITY_UNVERIFIED";
    public const string HeadRevisionStale = "CATALOG_HEAD_REVISION_STALE";
    public const string CommandPending = "CATALOG_COMMAND_PENDING";
    public const string RecoveryBlocked = "CATALOG_RECOVERY_BLOCKED";
    public const string HeadMissing = "CATALOG_HEAD_MISSING";
    public const string AlreadyBootstrapped = "CATALOG_ALREADY_BOOTSTRAPPED";
    public const string BootstrapNotPermitted = "CATALOG_BOOTSTRAP_NOT_PERMITTED";
    public const string BodyInvalid = "CATALOG_BODY_INVALID";
    public const string NoChange = "CATALOG_NO_CHANGE";
    public const string DefaultDisabled = "ORGANIZATION_DEFAULT_DISABLED";
    public const string FallbackLanguageRequired = "CATALOG_FALLBACK_LANGUAGE_REQUIRED";
    public const string DependencyCycle = "DEPENDENCY_CYCLE";
    public const string PermissionRequired = "CATALOG_PERMISSION_REQUIRED";
    public const string EntryUnavailable = "CATALOG_ENTRY_UNAVAILABLE";
    public const string SwitchUnverified = "CATALOG_SWITCH_UNVERIFIED";
    public const string CommandStateInvalid = "CATALOG_COMMAND_STATE_INVALID";
    public const string CommandExpired = "CATALOG_COMMAND_EXPIRED";
    public const string HeadNotBlocked = "CATALOG_HEAD_NOT_BLOCKED";
    public const string JournalBodyMismatch = "CATALOG_JOURNAL_BODY_MISMATCH";
    public const string InitialDefaultsRequired = "CATALOG_INITIAL_DEFAULTS_REQUIRED";

    /// <summary>BL-LANG-01 (C-245): a language that is not permitted for the organization cannot be enabled or be its default.</summary>
    public const string LanguageNotPermitted = "LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION";

    /// <summary>BL-LANG-01 (C-245): the expected language entitlement revision is stale (the permitted set changed; reload).</summary>
    public const string LanguageEntitlementRevisionStale = "LANGUAGE_ENTITLEMENT_REVISION_STALE";
}

/// <summary>One head revision a validating write or a command checked against (a fence entry or a multi-head CAS precondition).</summary>
public sealed record CatalogPolicyFenceEntry(string CatalogTypeKey, long HeadRevision);

/// <summary>Batched head read (null keys: all twelve). The delegated user (any bound member) or the business workload alone.</summary>
public sealed record OrganizationCatalogHeadsQuery(Guid OrganizationId, IReadOnlyList<string>? CatalogTypeKeys = null);

public sealed record AuthorityPendingCatalogCommand(Guid OrganizationCatalogCommandId, string CommandStateName, long CandidateHeadRevision, string CandidatePolicyDigestHex, DateTimeOffset PreparedOn, DateTimeOffset ExpiresOn);

/// <summary>
/// One head; see the verification rule above. <c>HeadRevision</c> is the committed revision; <c>PreviousHeadRevision</c> the revision of
/// <c>PreviousPolicyDigestHex</c> (Committed only). <c>BaselineProvenanceName</c>: the sticky provenance of the head's first registration
/// (TrustOnFirstUse stays visible after later commands); <c>HeadProvenanceName</c>: of its latest registration.
/// </summary>
public sealed record AuthorityCatalogHead(string CatalogTypeKey, string HeadStateName, long HeadRevision, string? CommittedPolicyDigestHex, Guid? CommittedCommandId, string? PreviousPolicyDigestHex, string? HeadProvenanceName, DateTimeOffset? HeadModifiedOn, AuthorityPendingCatalogCommand? PendingCommand,
    long? PreviousHeadRevision = null, string? BaselineProvenanceName = null);

/// <summary>
/// BL-LANG-01 (C-245), mirrored from <c>OrganizationLanguageEntitlement</c>: the languages the platform permits for the organization and, of
/// those, the ones the organization has not yet accepted (<c>AwaitingEnablementLanguageCodes</c> ⊆ <c>PermittedLanguageCodes</c>). A language is
/// effectively available only when permitted, not awaiting and not disabled by the LANGUAGE policy. Absent (null on the heads): unrestricted.
/// </summary>
public sealed record AuthorityLanguageEntitlement(IReadOnlyList<string> PermittedLanguageCodes, IReadOnlyList<string> AwaitingEnablementLanguageCodes, long EntitlementRevision);

/// <remarks><c>LanguageEntitlement</c> (BL-LANG-01): null = no entitlement row = every supported language permitted, none awaiting.</remarks>
public sealed record AuthorityCatalogHeads(Guid OrganizationId, string DigestScheme, bool Bootstrapped, IReadOnlyList<AuthorityCatalogHead> Heads, Guid CorrelationId,
    AuthorityLanguageEntitlement? LanguageEntitlement = null);

/// <summary>BL-LANG-01 (C-245): the organization accepts permitted languages (idempotent); mirrored from <c>EnableOrganizationLanguagesRequest</c>.</summary>
public sealed record EnableOrganizationLanguagesRequest(Guid OrganizationId, IReadOnlyList<string> LanguageCodes, long ExpectedEntitlementRevision);

/// <summary>The entitlement after an enable command.</summary>
public sealed record AuthorityLanguageEntitlementResult(AuthorityLanguageEntitlement? LanguageEntitlement, Guid CorrelationId);

/// <summary>The committed body of a head (default), or the body a given command wrote for it. The business workload, or a user holding the head's manage permission.</summary>
public sealed record OrganizationCatalogHeadBodyQuery(Guid OrganizationId, string CatalogTypeKey, Guid? OrganizationCatalogCommandId = null);

public sealed record AuthorityCatalogHeadBody(string CatalogTypeKey, long HeadRevision, string PolicyDigestHex, OrganizationCatalogBodyV1 Body, Guid OrganizationCatalogCommandId, string CommandStateName, Guid CorrelationId);

/// <summary>
/// Prepare (delegated user; Idempotency-Key header bound to the canonical request): the business chooses the command id (it tags the staged
/// rows and the finalize marker); <c>ExpectedHeadRevisions</c> names EVERY head validated against and includes every moved head;
/// <c>CandidateBodies</c> the complete post-change body of each moved head. Optional reason (≤ 500 characters, journalled only).
/// </summary>
/// <remarks>
/// <c>ReferenceListDependencies</c> (review m-12): the global list dependency edges of the verified reference snapshot touching the
/// candidate's list items, so the Authority's cycle check spans organization and global edges. FIELD_OPTION bodies are built from the
/// business's own rows (form id from field_options → field_definitions, never from the client; review M-3); the Authority restricts only
/// options of a Registered published version of the named form.
/// </remarks>
public sealed record PrepareOrganizationCatalogCommandRequest(Guid OrganizationId, Guid OrganizationCatalogCommandId, string CommandKindName, IReadOnlyList<CatalogPolicyFenceEntry> ExpectedHeadRevisions, IReadOnlyList<OrganizationCatalogBodyV1> CandidateBodies, string? ChangeReason = null,
    IReadOnlyList<ReferenceListDependency>? ReferenceListDependencies = null);

public sealed record ReferenceListDependency(Guid ParentOptionListItemId, Guid ChildOptionListItemId);

public sealed record AuthorityCatalogCommandHead(string CatalogTypeKey, long PreviousHeadRevision, long CandidateHeadRevision, string PreviousPolicyDigestHex, string CandidatePolicyDigestHex);

public sealed record AuthorityCatalogCommand(Guid OrganizationCatalogCommandId, Guid OrganizationId, string CommandKindName, string CommandStateName, IReadOnlyList<AuthorityCatalogCommandHead> MovedHeads, IReadOnlyList<CatalogPolicyFenceEntry> ValidatedHeadRevisions,
    DateTimeOffset PreparedOn, DateTimeOffset ExpiresOn, DateTimeOffset? CommittedOn, DateTimeOffset? ResolvedOn, string? ResolutionReasonCode, Guid CorrelationId);

public sealed record CatalogPolicyDigestEntry(string CatalogTypeKey, string PolicyDigestHex);

/// <summary>Review m-5: <c>FinalizeMarkerCommandId</c> is the command id the business's finalize marker names (must be the committed command).</summary>
public sealed record FinalizeOrganizationCatalogCommandRequest(Guid OrganizationId, IReadOnlyList<CatalogPolicyDigestEntry> ObservedDigests, Guid FinalizeMarkerCommandId);

/// <summary>Abandon a Prepared command; reason ^[A-Z][A-Z0-9_]{0,63}$.</summary>
public sealed record AbandonOrganizationCatalogCommandRequest(Guid OrganizationId, string ReasonCode);

/// <summary>
/// A Committed command whose rows verify against neither digest: RecoveryBlocked; reason ^[A-Z][A-Z0-9_]{0,63}$; the observed digest of
/// every moved head (nothing changes when each equals the committed or previous digest).
/// </summary>
public sealed record BlockOrganizationCatalogCommandRequest(Guid OrganizationId, string ReasonCode, IReadOnlyList<CatalogPolicyDigestEntry> ObservedDigests);

/// <summary>
/// Visible rows reproduce no acceptable digest of a head: the head becomes RecoveryBlocked; incident on the Authority audit stream. The
/// observed digest is required; a digest equal to the committed (or, while Committed, the previous) digest changes nothing.
/// </summary>
public sealed record ReportOrganizationCatalogMismatchRequest(Guid OrganizationId, string CatalogTypeKey, long ObservedHeadRevision, string ObservedPolicyDigestHex, string ReasonCode);

/// <summary>
/// CM-2: the business worker's workload identity, once per existing organization, before any catalogue validation for it. The Authority
/// registers the nine policy heads as the empty set itself; ORGANIZATION_DEFAULTS (always) and LIST_DEPENDENCY / OPTION_AFFINITY (when rows
/// exist) are TrustOnFirstUse, accepted only where the Authority's deployment permits it (Development/Testing), otherwise 403
/// CATALOG_BOOTSTRAP_NOT_PERMITTED and the organization stays unbootstrapped (fail closed). Idempotent for the identical request.
/// </summary>
public sealed record BootstrapOrganizationCatalogueHeadsRequest(Guid OrganizationId, OrganizationCatalogBodyV1 OrganizationDefaultsBody, OrganizationCatalogBodyV1? ListDependencyBody = null, OrganizationCatalogBodyV1? OptionAffinityBody = null);

/// <summary>Phase C14b: the organization catalogue head port. No generic signing; every decision is the Authority's.</summary>
public interface IOrganizationCatalogAuthority
{
    /// <param name="user">null: the business workload alone.</param>
    Task<AuthorityCatalogHeads> GetHeadsAsync(DelegatedUserContext? user, OrganizationCatalogHeadsQuery query, CancellationToken cancellationToken);

    Task<AuthorityCatalogHeadBody> GetHeadBodyAsync(DelegatedUserContext? user, OrganizationCatalogHeadBodyQuery query, CancellationToken cancellationToken);

    Task<AuthorityCatalogCommand> PrepareCommandAsync(DelegatedUserContext user, PrepareOrganizationCatalogCommandRequest request, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>The commit point (the issuing user, or the workload in recovery). Idempotent.</summary>
    Task<AuthorityCatalogCommand> CommitCommandAsync(DelegatedUserContext? user, Guid organizationId, Guid organizationCatalogCommandId, CancellationToken cancellationToken);

    /// <summary>Business workload only.</summary>
    Task<AuthorityCatalogCommand> FinalizeCommandAsync(Guid organizationCatalogCommandId, FinalizeOrganizationCatalogCommandRequest request, CancellationToken cancellationToken);

    /// <summary>Business workload only.</summary>
    Task<AuthorityCatalogCommand> AbandonCommandAsync(Guid organizationCatalogCommandId, AbandonOrganizationCatalogCommandRequest request, CancellationToken cancellationToken);

    /// <summary>Business workload only.</summary>
    Task<AuthorityCatalogCommand> BlockCommandAsync(Guid organizationCatalogCommandId, BlockOrganizationCatalogCommandRequest request, CancellationToken cancellationToken);

    Task<AuthorityCatalogCommand> GetCommandAsync(DelegatedUserContext? user, Guid organizationId, Guid organizationCatalogCommandId, CancellationToken cancellationToken);

    /// <summary>Business workload only.</summary>
    Task<AuthorityCatalogHead> ReportIntegrityMismatchAsync(ReportOrganizationCatalogMismatchRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// BL-LANG-01 (C-245): clears the awaiting-enablement flag of permitted languages (delegated organization-localization manager). Refused for a
    /// language that is not permitted; idempotent for languages already accepted, so a retry after a mid-way failure is safe.
    /// </summary>
    Task<AuthorityLanguageEntitlementResult> EnableLanguagesAsync(DelegatedUserContext user, EnableOrganizationLanguagesRequest request, CancellationToken cancellationToken);

    /// <summary>Business workload only (no user).</summary>
    Task<AuthorityCatalogHeads> BootstrapHeadsAsync(BootstrapOrganizationCatalogueHeadsRequest request, CancellationToken cancellationToken);
}
