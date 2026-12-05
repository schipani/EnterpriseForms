namespace EnterpriseForms.Contracts.Features;

// Phase C14b (WP-0 §3.1–§3.10, §5): organization catalogues and availability policies. Built-in reference catalogues (regions,
// countries, administrative divisions, time zones, languages, date and number presets) are global facts; organization availability
// policies, defaults, list dependencies and affinity overrides are per organization and only ever NARROW the choices. Availability is
// organizational policy, never an access right. Stable identifiers (ids, ISO/IANA/BCP 47 codes, preset and option keys) are never
// translated; labels are localized display text only. Contracts only: the use cases are implemented behind the handler interfaces in
// Application/Features/Organizations/Catalogues/Abstractions.

/// <summary>
/// The closed set of organization-governed catalogue types (<c>catalog_type_key</c>, WP-0 §3.2). <see cref="FieldOption"/> is the
/// separately authorized overlay on field-bound dropdown options of forms the caller may already read (OD-C14b-9 C): it can only narrow.
/// </summary>
public static class OrganizationCatalogTypeKeys
{
    public const string Region = "REGION";
    public const string Country = "COUNTRY";
    public const string AdministrativeDivision = "ADMINISTRATIVE_DIVISION";
    public const string TimeZone = "TIME_ZONE";
    public const string Language = "LANGUAGE";
    public const string DateFormat = "DATE_FORMAT";
    public const string NumberFormat = "NUMBER_FORMAT";
    public const string ListOption = "LIST_OPTION";
    public const string FieldOption = "FIELD_OPTION";

    /// <summary>Every type, in the order the management screen (PG-044) presents them.</summary>
    public static IReadOnlyList<string> All { get; } = [Region, Country, AdministrativeDivision, TimeZone, Language, DateFormat, NumberFormat, ListOption, FieldOption];

    public static bool IsKnown(string? catalogTypeKey) => catalogTypeKey is not null && All.Contains(catalogTypeKey, StringComparer.Ordinal);
}

/// <summary>
/// The Authority catalogue heads of an organization (delta review M5): one per policy type of <see cref="OrganizationCatalogTypeKeys"/>, plus
/// <see cref="OrganizationDefaults"/> (organization settings defaults and list configurations: default item, list enablement),
/// <see cref="ListDependency"/> (organization-scoped list dependencies) and <see cref="OptionAffinity"/> (organization affinity overrides).
/// Every catalogue command carries the expected revision of EVERY head it validated against (M6, multi-head compare-and-set).
/// </summary>
public static class OrganizationCatalogHeadKeys
{
    public const string OrganizationDefaults = "ORGANIZATION_DEFAULTS";
    public const string ListDependency = "LIST_DEPENDENCY";
    public const string OptionAffinity = "OPTION_AFFINITY";

    /// <summary>Every head key: the nine policy types, then the three configuration heads.</summary>
    public static IReadOnlyList<string> All { get; } = [.. OrganizationCatalogTypeKeys.All, OrganizationDefaults, ListDependency, OptionAffinity];

    public static bool IsKnown(string? headKey) => headKey is not null && All.Contains(headKey, StringComparer.Ordinal);
}

/// <summary>Why an option sits in its context tier (WP-0 §3.5): affinity to the organization's country, to its region, or neither.</summary>
public static class CatalogContextReasons
{
    public const string OrganizationCountry = "ORGANIZATION_COUNTRY";
    public const string OrganizationRegion = "ORGANIZATION_REGION";
    public const string Other = "OTHER";

    public static IReadOnlyList<string> All { get; } = [OrganizationCountry, OrganizationRegion, Other];
}

/// <summary>
/// Availability of a catalogue entry or of a stored option value (§4G "explicit disabled/invalid status"). A lookup serves only
/// <see cref="Available"/> entries unless it explicitly asks for the "No longer available" group (OD-C14b-5, record search pickers).
/// </summary>
public static class OptionAvailabilityStatuses
{
    public const string Available = "Available";
    public const string DisabledByOrganization = "DisabledByOrganization";
    public const string DeactivatedByDesigner = "DeactivatedByDesigner";
    public const string IncompatibleWithParent = "IncompatibleWithParent";

    /// <summary>
    /// BL-LANG-01 (C-245): a language the platform permitted for the organization that the organization has not yet enabled. It is not available
    /// to users; only the PG-044 LANGUAGE listing and the manager's "unavailable" lookup group carry this status.
    /// </summary>
    public const string AwaitingEnablement = "AwaitingEnablement";

    public static IReadOnlyList<string> All { get; } = [Available, DisabledByOrganization, DeactivatedByDesigner, IncompatibleWithParent, AwaitingEnablement];
}

/// <summary>
/// The <c>cause</c> of each <c>unavailable_options</c> entry of an <c>ORGANIZATION_OPTION_DISABLED</c> refusal (delta review m2): the entry's
/// <c>reason</c> stays literally <c>ORGANIZATION_OPTION_DISABLED</c> (§4G) and the new additive <c>cause</c> distinguishes why. The same values
/// may refine the problem itself as its <c>reason</c> sub-code when one cause applies. Entries name only fields in the caller's effective
/// editable scope; <see cref="IncompatibleWithParent"/> only when the parent field is inside the caller's projection (M4).
/// </summary>
public static class OptionUnavailableCauses
{
    public const string DisabledByOrganization = "DISABLED_BY_ORGANIZATION";
    public const string DesignerDeactivated = "DESIGNER_DEACTIVATED";
    public const string IncompatibleWithParent = "INCOMPATIBLE_WITH_PARENT";

    public static IReadOnlyList<string> All { get; } = [DisabledByOrganization, DesignerDeactivated, IncompatibleWithParent];
}

/// <summary>Whether a dependency or affinity row is a seeded global fact (read-only to organizations) or the organization's own.</summary>
public static class CatalogRowScopes
{
    public const string Global = "Global";
    public const string Organization = "Organization";
}

/// <summary>
/// D9-9b (WP-0 §3.9): the comparison aspect and publish-impact notice codes that annotate the CURRENT organization availability of the
/// compared versions' options. Organization availability is not versioned with a form; snapshots are never changed.
/// </summary>
public static class OrganizationCatalogComparisonCodes
{
    /// <summary>Comparison aspect (<c>LayoutChangeDetailResponse.Aspect</c>, value kind AVAILABILITY): an option of the compared versions is now disabled by the organization.</summary>
    public const string OptionDisabledByOrganizationAspect = "OptionDisabledByOrganization";

    /// <summary>Publish-impact notice: options of the version are currently disabled by the organization (Attention).</summary>
    public const string OptionsDisabledByOrganizationNotice = "OPTIONS_DISABLED_BY_ORGANIZATION";

    /// <summary>Publish-impact notice: a default option of the version is not effectively available (Attention).</summary>
    public const string DefaultOptionUnavailableNotice = "DEFAULT_OPTION_UNAVAILABLE";

    /// <summary>Publish-impact notice: a required dropdown would have no effectively available option (Attention).</summary>
    public const string RequiredWithoutAvailableOptionNotice = "REQUIRED_WITHOUT_AVAILABLE_OPTION";
}

/// <summary>Presentation statement codes of the catalogue management screens (rendered by the client from its catalogues).</summary>
public static class OrganizationCatalogStatementCodes
{
    /// <summary><c>CatalogOptionPoliciesResponse.ImpactStatementCode</c>: counts over discoverable records only, approximate, no Confidential/Restricted value counts (D9-4).</summary>
    public const string ImpactDiscoverableRecordsApproximate = "CATALOG_IMPACT_DISCOVERABLE_RECORDS_APPROXIMATE";

    /// <summary>Guidance shown with <c>UnreadableFormRestrictionCount</c> (delta review M3).</summary>
    public const string FieldOptionRestrictionsOnUnreadableForms = "FIELD_OPTION_RESTRICTIONS_ON_UNREADABLE_FORMS";
}

/// <summary>
/// One effective option of a picker (§4F API shape, WP-0 §3.5). Order of the list is <c>(ContextPriority, DatabaseSortOrder, Key)</c>;
/// <see cref="EffectiveSortOrder"/> is the 0-based position in that order across all pages; the client never re-sorts.
/// <see cref="Label"/> is the localized display name in <see cref="LabelLanguageCode"/> (§4F fallback chain); identifiers never change.
/// Type-specific details are present only for their type: <see cref="ParentKey"/> (country → region code, administrative division → country
/// code, dependent list item → parent option key), <see cref="NativeName"/> (languages), <see cref="IntlLocaleTag"/>, <see cref="MonthStyle"/>,
/// <see cref="HourCycle"/> and <see cref="ExampleText"/> (date and number presets), <see cref="CountryCodes"/> and <see cref="UtcOffsetText"/>
/// (time zones; the offset is display-only, computed for the response's reference instant, never an identity), <see cref="DivisionTypeName"/>
/// (Province, Territory, State, …) and <see cref="TopLevelChoiceSortOrder"/> (countries and regions: the persisted order of the §4F top-level
/// geography choices Canada, Europe, Mexico, United States; null for entries that are not top-level choices; delta review m8).
/// </summary>
public sealed record CatalogOptionResponse(
    Guid Id,
    string Key,
    string Label,
    int DatabaseSortOrder,
    int ContextPriority,
    string ContextReason,
    int EffectiveSortOrder,
    bool IsDefault,
    string AvailabilityStatus,
    string? LabelLanguageCode = null,
    string? ParentKey = null,
    string? NativeName = null,
    string? IntlLocaleTag = null,
    string? MonthStyle = null,
    string? HourCycle = null,
    string? ExampleText = null,
    IReadOnlyList<string>? CountryCodes = null,
    string? UtcOffsetText = null,
    string? DivisionTypeName = null,
    int? TopLevelChoiceSortOrder = null);

/// <summary>
/// A page of effective options (§4F, §4G "effectiveOptions"). <see cref="PolicyRevision"/> is the organization's catalogue head revision
/// for <see cref="CatalogTypeKey"/> (part of client cache keys; advisory only — every write revalidates); <see cref="CatalogVersion"/> the
/// verified reference snapshot version. <see cref="NextCursor"/> is opaque and bound to the caller, organization, type, filters and
/// revision; paging preserves the order and exposes every authorized option. <see cref="DefaultOptionId"/> is the organization default
/// when it is in this list (preselected, never moved above its tier).
/// </summary>
public sealed record CatalogOptionsResponse(
    string CatalogTypeKey,
    string CatalogVersion,
    long PolicyRevision,
    IReadOnlyList<CatalogOptionResponse> EffectiveOptions,
    string? NextCursor,
    Guid? DefaultOptionId = null,
    string? OrganizationCountryCode = null,
    string? OrganizationRegionCode = null,
    DateTimeOffset? ReferenceInstant = null,
    Guid? OptionListId = null);

/// <summary>
/// One entry of an organization's availability policy (PG-044, OrganizationOwner only). <see cref="IsGloballyActive"/> is the global fact
/// (or, for <c>FIELD_OPTION</c>, the designer's activity); <see cref="IsOptionEnabled"/> the organization's choice (no policy row = enabled);
/// <see cref="AvailabilityStatus"/> the combination. Impact counts are null when not counted for the caller (D9-4: only records the caller may
/// discover, never value counts of Confidential or Restricted fields; <see cref="CatalogOptionPoliciesResponse.ImpactCountsAreApproximate"/>).
/// <see cref="FormDefinitionId"/>/<see cref="FieldDefinitionId"/> only for <c>FIELD_OPTION</c> entries of forms the caller may already read;
/// <see cref="OptionListId"/> only for <c>LIST_OPTION</c>.
/// Phase C14b additive (PG-044 needs): <see cref="OptionListName"/> (LIST_OPTION: the list's name); <see cref="FormName"/>,
/// <see cref="FieldKey"/> and <see cref="FieldLabel"/> (FIELD_OPTION only, forms the caller may already read; the label is the current
/// published version's source-language label). Form name translations are not served here.
/// </summary>
public sealed record CatalogOptionPolicyResponse(
    Guid CatalogOptionId,
    string OptionKey,
    string Label,
    int DatabaseSortOrder,
    bool IsGloballyActive,
    bool IsOptionEnabled,
    bool IsDefault,
    string AvailabilityStatus,
    string? ParentKey = null,
    Guid? OptionListId = null,
    Guid? FormDefinitionId = null,
    Guid? FieldDefinitionId = null,
    int? RecordReferenceCount = null,
    int? PreferenceReferenceCount = null,
    int? FormBindingCount = null,
    DateTimeOffset? PolicyModifiedOn = null,
    string? OptionListName = null,
    string? FormName = null,
    string? FieldKey = null,
    string? FieldLabel = null);

/// <summary>
/// A page of an organization's policy entries for one catalogue type. <see cref="PolicyRevision"/> is the head revision, also served as
/// the <c>ETag</c> for <c>PUT …/policies</c> (If-Match, 428 missing, 412 stale). <see cref="ImpactStatementCode"/> names how the counts were
/// computed (presentation code, rendered by the client). <see cref="UnreadableFormRestrictionCount"/> (FIELD_OPTION only, delta review M3): the
/// number of the organization's own field-option restrictions on forms the caller cannot read — a count of policy rows only, never ids,
/// labels or form names; they stay effective (narrowing is fail-safe) and can be lifted only after read access is obtained.
/// </summary>
public sealed record CatalogOptionPoliciesResponse(
    string CatalogTypeKey,
    string CatalogVersion,
    long PolicyRevision,
    IReadOnlyList<CatalogOptionPolicyResponse> Policies,
    string? NextCursor,
    int EnabledCount,
    int DisabledCount,
    bool ImpactCountsAreApproximate,
    string? ImpactStatementCode = null,
    int? UnreadableFormRestrictionCount = null);

/// <summary>Enable (true) or disable (false) one entry of the route's type. Disabling is never deleting: stored values, snapshots and ids are untouched.</summary>
public sealed record CatalogOptionPolicyChange(Guid EntryId, bool IsOptionEnabled);

/// <summary>One change of a bulk update (delta review m11): the entry of a catalogue type to enable (true) or disable (false).</summary>
public sealed record CatalogPolicyEntryChange(string CatalogTypeKey, Guid EntryId, bool IsOptionEnabled);

/// <summary>
/// Replaces an organization default in the same atomic command (a configured default can never be disabled without its replacement,
/// <c>ORGANIZATION_DEFAULT_DISABLED</c>). <see cref="OptionListId"/> names the list for a <c>LIST_OPTION</c> default.
/// </summary>
public sealed record CatalogDefaultReplacement(string CatalogTypeKey, Guid DefaultOptionId, Guid? OptionListId = null);

/// <summary>
/// <c>PUT /organization/catalog-options/{catalogTypeKey}/policies</c>: changes of one type (If-Match: the type's head revision;
/// Idempotency-Key required). <see cref="ReasonText"/> is required, plain text (NFC, no markup, length-bounded), audited as Internal.
/// <see cref="ExpectedHeadRevisions"/> carries the expected revision of every OTHER head the change validates against (head key →
/// revision, <see cref="OrganizationCatalogHeadKeys"/>; for example <c>ORGANIZATION_DEFAULTS</c> when a default is replaced; M6).
/// </summary>
public sealed record UpdateCatalogOptionPoliciesRequest(IReadOnlyList<CatalogOptionPolicyChange> Changes, string ReasonText, CatalogDefaultReplacement? DefaultReplacement = null, IReadOnlyDictionary<string, long>? ExpectedHeadRevisions = null);

/// <summary>
/// <c>POST /organization/catalog-options/bulk-update</c> (delta review m11): one atomic command over several types and defaults (for example
/// disabling a default and replacing it). <see cref="ExpectedHeadRevisions"/> maps every head the command moves or validates against to its
/// expected revision (head key → revision; M6). Idempotency-Key header required. All or nothing.
/// </summary>
public sealed record CatalogPolicyBulkUpdateRequest(
    IReadOnlyList<CatalogPolicyEntryChange> Changes,
    string ReasonText,
    IReadOnlyDictionary<string, long> ExpectedHeadRevisions,
    IReadOnlyList<CatalogDefaultReplacement>? DefaultReplacements = null);

/// <summary>The committed result for one type: its new head revision and counts.</summary>
public sealed record CatalogPolicyTypeResult(string CatalogTypeKey, long PolicyRevision, int ChangedCount, int EnabledCount, int DisabledCount, Guid? DefaultOptionId = null);

/// <summary>
/// Result of a policy update (single type or bulk); returned only once the Authority heads moved (Registered). <see cref="HeadRevisions"/>
/// holds the new revision of every head the command moved (head key → revision).
/// </summary>
public sealed record CatalogPolicyUpdateResponse(IReadOnlyList<CatalogPolicyTypeResult> Results, IReadOnlyDictionary<string, long> HeadRevisions);

/// <summary>A parent list → child list dependency map (PG-045), global (seeded, read-only except availability) or the organization's own.</summary>
public sealed record ListDependencyMapResponse(
    Guid ParentOptionListId,
    string ParentListName,
    string ParentListScope,
    Guid ChildOptionListId,
    string ChildListName,
    string ChildListScope,
    int GlobalDependencyCount,
    int OrganizationDependencyCount);

/// <summary>One parent item → child item association. <see cref="DependencyScope"/>: Global or Organization; only Organization rows are editable.</summary>
public sealed record ListOptionDependencyResponse(
    Guid ListOptionDependencyId,
    Guid ParentOptionListItemId,
    string ParentOptionKey,
    string ParentLabel,
    Guid ChildOptionListItemId,
    string ChildOptionKey,
    string ChildLabel,
    int DependencySortOrder,
    string DependencyScope,
    string ChildAvailabilityStatus);

/// <summary>
/// <c>GET /organization/list-dependencies</c>: without both list ids, the maps the caller may manage; with <c>parentOptionListId</c> and
/// <c>childOptionListId</c>, that map's dependencies (paged). <see cref="PolicyRevision"/> is the <c>LIST_DEPENDENCY</c> head revision (ETag).
/// </summary>
public sealed record ListDependenciesResponse(long PolicyRevision, IReadOnlyList<ListDependencyMapResponse> Maps, IReadOnlyList<ListOptionDependencyResponse> Dependencies, string? NextCursor);

/// <summary>One organization-scoped association to keep (full replacement of the map's organization rows; global rows are unaffected).</summary>
public sealed record ListDependencyEntryRequest(Guid ParentOptionListItemId, Guid ChildOptionListItemId, int DependencySortOrder);

/// <summary>
/// <c>PUT /organization/list-dependencies</c> (If-Match: <c>LIST_DEPENDENCY</c> head revision; Idempotency-Key required): replaces the
/// organization's own associations of one map. Cycles (<c>DEPENDENCY_CYCLE</c>), items of other lists or scopes
/// (<c>DEPENDENCY_SCOPE_INVALID</c>) and unknown ids are refused; stored record values are never changed. <see cref="ExpectedHeadRevisions"/>:
/// the other heads validated against (for example <c>LIST_OPTION</c>; M6).
/// </summary>
public sealed record UpdateListDependenciesRequest(Guid ParentOptionListId, Guid ChildOptionListId, IReadOnlyList<ListDependencyEntryRequest> Dependencies, string ReasonText, IReadOnlyDictionary<string, long>? ExpectedHeadRevisions = null);

/// <summary>A geographic affinity of a catalogue entry (exactly one of country or region). Global rows are seeded and read-only.</summary>
public sealed record OptionAffinityResponse(
    Guid OptionGeographicAffinityId,
    string CatalogTypeKey,
    Guid CatalogOptionId,
    string OptionKey,
    string? CountryCode,
    string? RegionCode,
    int AffinityPriority,
    string AffinityScope);

/// <summary><c>GET /organization/option-affinities?catalogTypeKey=</c>. <see cref="PolicyRevision"/> is the <c>OPTION_AFFINITY</c> head revision (ETag). Affinities affect ordering only and are never fenced.</summary>
public sealed record OptionAffinitiesResponse(string CatalogTypeKey, long PolicyRevision, IReadOnlyList<OptionAffinityResponse> Affinities, string? NextCursor);

/// <summary>One organization affinity override (exactly one of <see cref="CountryCode"/> or <see cref="RegionCode"/>).</summary>
public sealed record OptionAffinityEntryRequest(Guid CatalogOptionId, string? CountryCode, string? RegionCode, int AffinityPriority);

/// <summary>
/// <c>PUT /organization/option-affinities</c> (If-Match: <c>OPTION_AFFINITY</c> head revision; Idempotency-Key required): replaces the
/// organization's own overrides for one type. Canonical codes and global rows are never changed. <see cref="ExpectedHeadRevisions"/>: the
/// other heads validated against (M6).
/// </summary>
public sealed record UpdateOptionAffinitiesRequest(string CatalogTypeKey, IReadOnlyList<OptionAffinityEntryRequest> Affinities, string ReasonText, IReadOnlyDictionary<string, long>? ExpectedHeadRevisions = null);

/// <summary>
/// One list the OrganizationOwner governs (PG-044 "organization lists"): a global (seeded) list or one of the organization's own lists, with
/// the organization's configuration (<c>organization_list_configurations</c>: list-level enablement and default item; no row = enabled, no
/// default). <see cref="BoundFieldCount"/> counts fields of forms with a current published version whose options were copied from this list.
/// </summary>
public sealed record CatalogListResponse(
    Guid OptionListId,
    string OptionListName,
    string ListScope,
    string? GlobalListKey,
    int ItemCount,
    bool IsListEnabled,
    Guid? DefaultOptionListItemId,
    int BoundFieldCount);

/// <summary>
/// <c>GET /organization/catalog-lists</c>: every list the organization governs. <see cref="PolicyRevision"/> is the
/// <c>ORGANIZATION_DEFAULTS</c> head revision (the ETag and the If-Match of <c>PUT /organization/list-configurations</c>);
/// <see cref="ListOptionPolicyRevision"/> the <c>LIST_OPTION</c> head revision (item availability, <c>…/catalog-options/LIST_OPTION/policies</c>).
/// </summary>
public sealed record CatalogListsResponse(long PolicyRevision, long ListOptionPolicyRevision, IReadOnlyList<CatalogListResponse> Lists);

/// <summary>
/// <c>PUT /organization/list-configurations</c> (If-Match: <c>ORGANIZATION_DEFAULTS</c> head revision; Idempotency-Key required): sets one list's
/// enablement and default item. <see cref="DefaultOptionListItemId"/> null keeps no default; it must be an available item of the list (a disabled
/// list or item cannot be the default). Disabling a list hides it from pickers and new bindings but never erases per-item policies or changes
/// fields already bound. <see cref="ReasonText"/> optional plain text; <see cref="ExpectedHeadRevisions"/> the other validated heads (LIST_OPTION; M6).
/// </summary>
public sealed record UpdateListConfigurationRequest(Guid OptionListId, bool IsListEnabled, Guid? DefaultOptionListItemId, string? ReasonText = null, IReadOnlyDictionary<string, long>? ExpectedHeadRevisions = null);
