using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;

// Phase C14b (WP-0 §3.2, §3.4, §3.6, §3.7.3; delta review M4, M5, m2, m3; re-review CM-1, m-2): the ONE effective-availability source for
// every write path, projection and business-only check. Implemented by lane L-BE-CAT (Application/Features/Organizations/Catalogues);
// consumed by lane L-BE-WRITE (FieldValueCodec, CandidateBuilder, SharedFieldWriteBuilder, imports, designer binding, publication,
// translations) and by the export zone check.
//
// One call = one batched Authority head read for the requested head keys (never one per option), the organization's headed rows loaded once
// and verified against the head the Authority designates (the committed digest, or while a head is Committed the digest chosen by the
// finalize marker, never both silently), plus the global reference snapshot verified against the build-compiled reference-catalog/v1
// digests. Nothing here reads a live reference table for a decision, and nothing here ever rewrites a stored value.
//
// Failure is scoped to the affected type: a head that cannot be verified (mismatch, absent after bootstrap, organization not bootstrapped,
// RecoveryBlocked, Authority unavailable) makes ONLY that head key unverified; the other heads keep working. Callers decide how to use that:
//   * a save that needs an unverified head: CATALOG_INTEGRITY_UNVERIFIED (503) via RequireVerified / Fence;
//   * a record read (m3): keep the stored values, omit availability statuses for that type and set catalogIntegrityUnverified (use the
//     IntegrityUnverified flag of the resolution, never "Available").

/// <summary>Why an option is unavailable (delta review m2: the <c>cause</c> of an <c>unavailable_options</c> entry).</summary>
public enum OptionUnavailabilityCause
{
    /// <summary>Available (no cause).</summary>
    None,

    /// <summary>Disabled by an organization policy (FIELD_OPTION overlay, LIST_OPTION policy of its list item, or the item's list globally inactive).</summary>
    DisabledByOrganization,

    /// <summary>Deactivated by the form designer (<c>FieldOption.IsActive = false</c>); wins over every other cause (an overlay can only narrow).</summary>
    DesignerDeactivated,

    /// <summary>Not a child of the parent's stored option under the effective list dependencies (global + organization).</summary>
    IncompatibleWithParent,
}

/// <summary>
/// The result of resolving one option. <see cref="IntegrityUnverified"/> is true when a head the resolution needs could not be verified:
/// then <see cref="Status"/> and <see cref="Cause"/> carry no meaning (they are never reported as Available) and
/// <see cref="UnverifiedCatalogTypeKey"/> names the head key (FIELD_OPTION, LIST_OPTION or LIST_DEPENDENCY).
/// </summary>
public sealed record OptionAvailabilityResolution(CatalogAvailabilityStatus Status, OptionUnavailabilityCause Cause, bool IntegrityUnverified = false, string? UnverifiedCatalogTypeKey = null)
{
    public bool IsAvailable => !IntegrityUnverified && Status == CatalogAvailabilityStatus.Available;

    /// <summary>The wire value of <c>unavailable_options[].cause</c> (null when available or unverified).</summary>
    public string? CauseCode => IntegrityUnverified ? null : Cause switch
    {
        OptionUnavailabilityCause.DisabledByOrganization => "DISABLED_BY_ORGANIZATION",
        OptionUnavailabilityCause.DesignerDeactivated => "DESIGNER_DEACTIVATED",
        OptionUnavailabilityCause.IncompatibleWithParent => "INCOMPATIBLE_WITH_PARENT",
        _ => null,
    };

    /// <summary>The wire value of a projection's <c>availabilityStatus</c> (null when unverified: the caller omits it, m3).</summary>
    public string? StatusCode => IntegrityUnverified ? null : Status.ToString();
}

/// <summary>
/// One field option to resolve: its id (FIELD_OPTION overlay key), the designer's activity flag and the list item it was copied from (null
/// for an unbound option). <see cref="ParentOptionListItemId"/> is the list item of the PARENT field's stored option when the field declares an
/// <c>optionDependency</c> and the parent is resolved (same or ancestor occurrence; M4: pass it only when the parent field is inside the
/// caller's projection, otherwise leave it null and no incompatibility is reported).
/// </summary>
public sealed record FieldOptionAvailabilityRequest(Guid FieldOptionId, bool IsDesignerActive, Guid? OptionListItemId, Guid? ParentOptionListItemId = null);

/// <summary>
/// A verified, immutable view of one organization's catalogue state for one request. Obtain it once per request from
/// <see cref="IOrganizationCatalogAvailabilityProvider"/> and reuse it for every option of that request (the per-request cache is keyed by
/// head revision; a later call re-reads the heads).
/// </summary>
public interface IOrganizationCatalogState
{
    Guid OrganizationId { get; }

    /// <summary>The verified reference snapshot version (<c>ReferenceCatalogSeed.CatalogVersion</c>).</summary>
    string CatalogVersion { get; }

    /// <summary>The head keys that were requested and verified (Finalized, or Committed with the marker-selected digest reproduced).</summary>
    IReadOnlyCollection<string> VerifiedHeadKeys { get; }

    /// <summary>The head keys that were requested but could not be verified (fail closed for that type only).</summary>
    IReadOnlyCollection<string> UnverifiedHeadKeys { get; }

    bool IsVerified(string headKey);

    /// <summary>The Authority's committed revision of a verified head (what a fence names); throws for an unverified head.</summary>
    long HeadRevision(string headKey);

    /// <summary>
    /// True while the head is <c>Committed</c> but not <c>Finalized</c> at the Authority (re-review m-2: business-only checks refuse with
    /// <c>CATALOG_POLICY_PENDING</c>). Independent of which digest the rows reproduced.
    /// </summary>
    bool IsCommittedNotFinalized(string headKey);

    /// <summary>Throws <c>CATALOG_INTEGRITY_UNVERIFIED</c> (503) when any of the heads is unverified.</summary>
    void RequireVerified(params string[] headKeys);

    /// <summary>
    /// For the five business-only checks (preferences, designer translations and source language, list binding, publication defaults and
    /// required checks, export zone): <c>CATALOG_INTEGRITY_UNVERIFIED</c> (503) when a head is unverified, else <c>CATALOG_POLICY_PENDING</c>
    /// (409, retryable) while a head is Committed but not Finalized. The residual race after this check is documented (§3.6, m-2).
    /// </summary>
    void RequireSettledForBusinessOnlyCheck(params string[] headKeys);

    /// <summary>
    /// The commit fence (OD-C14b-4 A) for <c>PrepareContentChangeRequest.CatalogPolicyFence</c> or the import registration: one entry per
    /// head key with its committed revision. Throws <c>CATALOG_INTEGRITY_UNVERIFIED</c> for an unverified head and
    /// <c>CATALOG_POLICY_PENDING</c> when the validation used the previous state of a Committed head (rows not yet switched): such a commit
    /// would be refused by the Authority anyway. Never accepts <c>OPTION_AFFINITY</c>.
    /// </summary>
    IReadOnlyList<CatalogPolicyFenceEntry> Fence(IEnumerable<string> headKeys);

    /// <summary>
    /// Effective availability of one field option (§3.2): designer-active AND not disabled by a FIELD_OPTION overlay AND (list-bound) its
    /// list item globally active AND not disabled by a LIST_OPTION policy AND (when a parent item is given) a child of the parent under the
    /// effective dependencies. Needs FIELD_OPTION, plus LIST_OPTION for a list-bound option, plus LIST_DEPENDENCY when a parent is given.
    /// </summary>
    OptionAvailabilityResolution ResolveFieldOption(FieldOptionAvailabilityRequest request);

    /// <summary>
    /// Effective availability of a list item (globally active, organization list item active, not disabled by LIST_OPTION). Needs LIST_OPTION.
    /// Unknown items (another organization's or nonexistent) resolve as DisabledByOrganization, never Available.
    /// </summary>
    OptionAvailabilityResolution ResolveListItem(Guid optionListItemId);

    /// <summary>
    /// True when <paramref name="childOptionListItemId"/> is an allowed child of <paramref name="parentOptionListItemId"/> under the effective
    /// dependencies (global plus the organization's own; a disabled child is still a dependency fact — availability is separate). Needs
    /// LIST_DEPENDENCY.
    /// </summary>
    bool IsDependencyAllowed(Guid parentOptionListItemId, Guid childOptionListItemId);

    /// <summary>Allowed children of a parent item (global plus organization dependencies, in dependency order). Needs LIST_DEPENDENCY.</summary>
    IReadOnlyList<Guid> AllowedChildren(Guid parentOptionListItemId);

    /// <summary>True when any effective dependency links an item of <paramref name="parentOptionListId"/> to an item of <paramref name="childOptionListId"/> (publish-time binding check). Needs LIST_DEPENDENCY.</summary>
    bool HasDependencyMap(Guid parentOptionListId, Guid childOptionListId);

    /// <summary>
    /// List-level enablement (<c>organization_list_configurations.is_list_enabled</c>; absent row = enabled). Needs ORGANIZATION_DEFAULTS.
    /// A disabled list cannot be newly bound (<c>LIST_DISABLED_BY_ORGANIZATION</c>); existing bindings are unaffected.
    /// </summary>
    bool IsListEnabled(Guid optionListId);

    /// <summary>The organization's default item of a list (§4F precedence), or null. Needs ORGANIZATION_DEFAULTS.</summary>
    Guid? ListDefaultItemId(Guid optionListId);

    /// <summary>
    /// Availability of a global reference entry by its stable natural key (region code, ISO 3166-1/3166-2 code, IANA zone id, BCP 47 tag,
    /// date or number preset key): globally active in the verified snapshot AND not disabled by the organization's policy of that type.
    /// Unknown keys resolve as DisabledByOrganization (never Available). Needs the head of <paramref name="catalogTypeKey"/>.
    /// </summary>
    OptionAvailabilityResolution ResolveReferenceEntry(string catalogTypeKey, string naturalKey);

    /// <summary>Whether the natural key names an entry of the verified reference snapshot (known, whatever its availability).</summary>
    bool IsKnownReferenceKey(string catalogTypeKey, string naturalKey) => false;
}

/// <summary>Phase C14b: the effective availability provider (see the file header).</summary>
public interface IOrganizationCatalogAvailabilityProvider
{
    /// <summary>
    /// Reads the requested heads in ONE batched Authority call and verifies the organization's headed rows of those types. The reference
    /// snapshot is always included. <paramref name="user"/> is the delegated caller (null: the business workload, for example an import
    /// worker). Never throws for an unverified head (the state reports it); throws only for invalid arguments or cancellation.
    /// </summary>
    Task<IOrganizationCatalogState> GetStateAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyCollection<string> headKeys, CancellationToken cancellationToken);

    /// <summary>As above; <paramref name="observerUserId"/> labels any incident the verification raises (the caller, for triage).</summary>
    Task<IOrganizationCatalogState> GetStateAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyCollection<string> headKeys, Guid? observerUserId, CancellationToken cancellationToken) =>
        GetStateAsync(user, organizationId, headKeys, cancellationToken);
}

/// <summary>The head-key sets the write paths consult (delta review M5; never OPTION_AFFINITY).</summary>
public static class CatalogFenceSets
{
    /// <summary>Every option field validation: FIELD_OPTION and LIST_OPTION.</summary>
    public static readonly IReadOnlyList<string> OptionFields = [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption];

    /// <summary>Option fields with a dependent field: plus LIST_DEPENDENCY.</summary>
    public static readonly IReadOnlyList<string> DependentOptionFields = [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption, CatalogHeadKeys.ListDependency];

    /// <summary>Import execution additionally fences the interpretation time zone.</summary>
    public static readonly IReadOnlyList<string> ImportExecution = [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption, CatalogHeadKeys.ListDependency, CatalogTypeKeys.TimeZone];
}
