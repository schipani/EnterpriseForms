using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.FormRecords.Values;

/// <summary>How a catalogue head was observed for one validation (Phase C14b, WP-0 §3.7.3).</summary>
public enum CatalogHeadVerification
{
    /// <summary>The organization's headed rows reproduce the Authority's committed digest: the state the fence names.</summary>
    Verified,

    /// <summary>
    /// The head is <c>Committed</c> but not <c>Finalized</c> and the rows still reproduce the previous digest (the last finalized state):
    /// readable (reads serve the last finalized state), but a validating write refuses with <c>CATALOG_POLICY_PENDING</c> (§3.7.2).
    /// </summary>
    Pending,

    /// <summary>Mismatch, unknown or absent head, not bootstrapped, or Authority unavailable: fails closed for this type (§3.7.3, m3).</summary>
    Unverified,
}

/// <summary>One head observed by a validation: its key, the committed revision a fence would name, and how it verified.</summary>
public sealed record CatalogHeadObservation(string HeadKey, long HeadRevision, CatalogHeadVerification Verification);

/// <summary>
/// Phase C14b (WP-0 §3.2, §3.4, §3.6, §3.7.3): the effective option availability of one organization, as the one OPT-4G1 validator
/// (<see cref="FieldValueCodec"/>, <c>CandidateBuilder</c>, <c>SharedFieldWriteBuilder</c>) and the record projections consume it.
/// Immutable; built once per request (or import step) from the verified catalogue state. Effective availability of a field option =
/// designer-active AND not disabled by a <c>FIELD_OPTION</c> overlay AND (list-bound) its list item available (globally active and not
/// disabled by a <c>LIST_OPTION</c> policy) AND, for a dependent field, compatible with its parent through the relational list
/// dependencies (global plus the organization's own, minus disabled items). An overlay only narrows: nothing here can make a
/// designer-deactivated option available (OD-C14b-9 (c)). Stored values are never changed by anything here.
/// </summary>
public sealed class OptionAvailability
{
    private static readonly IReadOnlySet<Guid> NoIds = new HashSet<Guid>();

    private readonly IReadOnlySet<Guid> disabledFieldOptionIds;
    private readonly IReadOnlySet<Guid> unavailableListItemIds;
    private readonly IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> childItemsByParentItem;
    private readonly IReadOnlySet<Guid> disabledOptionListIds;
    private readonly IReadOnlySet<string> disabledLanguageCodes;
    private readonly IReadOnlySet<string> disabledTimeZoneIds;
    private readonly IReadOnlyDictionary<string, CatalogHeadObservation> heads;

    private OptionAvailability(
        IReadOnlySet<Guid> disabledFieldOptionIds,
        IReadOnlySet<Guid> unavailableListItemIds,
        IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> childItemsByParentItem,
        IReadOnlySet<Guid> disabledOptionListIds,
        IReadOnlySet<string> disabledLanguageCodes,
        IReadOnlySet<string> disabledTimeZoneIds,
        IReadOnlyDictionary<string, CatalogHeadObservation> heads,
        bool organizationScoped)
    {
        this.disabledFieldOptionIds = disabledFieldOptionIds;
        this.unavailableListItemIds = unavailableListItemIds;
        this.childItemsByParentItem = childItemsByParentItem;
        this.disabledOptionListIds = disabledOptionListIds;
        this.disabledLanguageCodes = disabledLanguageCodes;
        this.disabledTimeZoneIds = disabledTimeZoneIds;
        this.heads = heads;
        IsOrganizationScoped = organizationScoped;
    }

    /// <summary>
    /// Designer deactivation only (the pre-C14b OPT-4G1 behaviour): no organization policy, no relational dependency, no fence. Used by
    /// unit fixtures and by the paths that copy rows verbatim; every user write path passes the organization's availability (a source
    /// scan test pins that), so this is never the effective availability of a user write.
    /// </summary>
    public static OptionAvailability DesignerOnly { get; } = new(NoIds, NoIds, new Dictionary<Guid, IReadOnlySet<Guid>>(), NoIds,
        new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, CatalogHeadObservation>(StringComparer.Ordinal), organizationScoped: false);

    /// <summary>Whether this availability was built for an organization (false only for <see cref="DesignerOnly"/>).</summary>
    public bool IsOrganizationScoped { get; }

    /// <summary>The heads observed (one per head key).</summary>
    public IReadOnlyCollection<CatalogHeadObservation> Heads => heads.Values.ToList();

    /// <param name="disabledFieldOptionIds"><c>FIELD_OPTION</c> overlay rows with <c>is_option_enabled = false</c>.</param>
    /// <param name="unavailableListItemIds">List items not available to the organization: globally inactive (global lists) or disabled by a <c>LIST_OPTION</c> policy.</param>
    /// <param name="dependencyEdges">Every effective dependency edge (global plus the organization's own), parent list item → child list item.</param>
    /// <param name="disabledOptionListIds">Lists the organization disabled (<c>organization_list_configurations.is_list_enabled = false</c>).</param>
    /// <param name="disabledLanguageCodes">Languages disabled by a <c>LANGUAGE</c> policy (BCP 47 codes).</param>
    /// <param name="disabledTimeZoneIds">IANA zones disabled by a <c>TIME_ZONE</c> policy, or not in the verified reference catalogue.</param>
    /// <param name="heads">The heads observed, one per head key.</param>
    public static OptionAvailability ForOrganization(
        IEnumerable<Guid> disabledFieldOptionIds,
        IEnumerable<Guid> unavailableListItemIds,
        IEnumerable<(Guid ParentOptionListItemId, Guid ChildOptionListItemId)> dependencyEdges,
        IEnumerable<Guid> disabledOptionListIds,
        IEnumerable<string> disabledLanguageCodes,
        IEnumerable<string> disabledTimeZoneIds,
        IEnumerable<CatalogHeadObservation> heads)
    {
        ArgumentNullException.ThrowIfNull(disabledFieldOptionIds);
        ArgumentNullException.ThrowIfNull(unavailableListItemIds);
        ArgumentNullException.ThrowIfNull(dependencyEdges);
        ArgumentNullException.ThrowIfNull(disabledOptionListIds);
        ArgumentNullException.ThrowIfNull(disabledLanguageCodes);
        ArgumentNullException.ThrowIfNull(disabledTimeZoneIds);
        ArgumentNullException.ThrowIfNull(heads);
        var unavailable = unavailableListItemIds.ToHashSet();
        // "minus disabled ones" (§3.4): an edge whose parent or child item is unavailable allows nothing.
        var children = dependencyEdges
            .Where(e => !unavailable.Contains(e.ParentOptionListItemId) && !unavailable.Contains(e.ChildOptionListItemId))
            .GroupBy(e => e.ParentOptionListItemId)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(e => e.ChildOptionListItemId).ToHashSet());
        var observed = new Dictionary<string, CatalogHeadObservation>(StringComparer.Ordinal);
        foreach (var head in heads)
        {
            if (!CatalogHeadKeys.IsKnown(head.HeadKey) || !observed.TryAdd(head.HeadKey, head))
            {
                throw new ArgumentException("each head is observed once and must be a known head key", nameof(heads));
            }
        }

        return new OptionAvailability(disabledFieldOptionIds.ToHashSet(), unavailable, children, disabledOptionListIds.ToHashSet(),
            disabledLanguageCodes.ToHashSet(StringComparer.Ordinal), disabledTimeZoneIds.ToHashSet(StringComparer.Ordinal), observed, organizationScoped: true);
    }

    /// <summary>
    /// The availability of a field option without the parent check (designer deactivation wins as the reported reason, then the
    /// organization's narrowing).
    /// </summary>
    public CatalogAvailabilityStatus StatusOf(FieldOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        var listItemAvailable = option.OptionListItemId is not { } item || !unavailableListItemIds.Contains(item);
        return CatalogAvailabilityRules.Resolve(globallyActive: true, organizationEnabled: !disabledFieldOptionIds.Contains(option.FieldOptionId), designerActive: option.IsActive, listItemAvailable: listItemAvailable);
    }

    /// <summary>Whether a new selection of <paramref name="option"/> is allowed (parent compatibility is checked separately).</summary>
    public bool IsSelectable(FieldOption option) => StatusOf(option) == CatalogAvailabilityStatus.Available;

    /// <summary>
    /// Relational dependent selection (§3.4): the child option is allowed for the parent's stored option when both are list-bound and the
    /// effective dependencies (global plus the organization's, minus unavailable items) contain the edge. A missing parent selection or an
    /// unbound option allows nothing (fail closed).
    /// </summary>
    public bool IsCompatibleWithParent(FieldOption child, FieldOption? parent)
    {
        ArgumentNullException.ThrowIfNull(child);
        return parent?.OptionListItemId is { } parentItem && child.OptionListItemId is { } childItem
               && childItemsByParentItem.TryGetValue(parentItem, out var allowed) && allowed.Contains(childItem);
    }

    /// <summary>Whether the organization keeps the list enabled for new bindings (§3.2, m11).</summary>
    public bool IsListEnabled(Guid optionListId) => !disabledOptionListIds.Contains(optionListId);

    /// <summary>Whether the language may be newly used (translations, source language; M9). <c>en</c> is always enabled.</summary>
    public bool IsLanguageEnabled(string languageCode) => string.Equals(languageCode, "en", StringComparison.Ordinal) || !disabledLanguageCodes.Contains(languageCode);

    /// <summary>Whether the IANA zone may be used for a new interpretation (imports, m5).</summary>
    public bool IsTimeZoneEnabled(string ianaTimeZoneId) => !disabledTimeZoneIds.Contains(ianaTimeZoneId);

    /// <summary>Whether a read may report availability statuses of this head's type (m3: verified or pending, never unverified).</summary>
    public bool IsReadable(string headKey) => !IsOrganizationScoped || (heads.TryGetValue(headKey, out var head) && head.Verification != CatalogHeadVerification.Unverified);

    /// <summary>Head keys whose availability could not be verified for a read (m3: statuses of these types are omitted).</summary>
    public IReadOnlyList<string> UnverifiedTypes(params string[] headKeys) =>
        IsOrganizationScoped ? headKeys.Where(k => !IsReadable(k)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() : [];

    /// <summary>
    /// Fails a validating save closed unless every named head verified at its committed revision: an unverified head refuses with
    /// <c>CATALOG_INTEGRITY_UNVERIFIED</c> (503), a head committed but not finalized with <c>CATALOG_POLICY_PENDING</c> (409, retryable).
    /// Business-only checks (m-2) call this as well, so they refuse while a head they validate against is pending.
    /// </summary>
    public void RequireCurrent(params string[] headKeys)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        if (!IsOrganizationScoped)
        {
            return;
        }

        foreach (var key in headKeys)
        {
            if (!heads.TryGetValue(key, out var head) || head.Verification == CatalogHeadVerification.Unverified)
            {
                throw new BusinessException(CatalogPolicyCodes.IntegrityUnverified, 503, "this organization catalogue could not be verified; nothing that depends on it was changed");
            }
        }

        if (headKeys.Any(k => heads[k].Verification == CatalogHeadVerification.Pending))
        {
            throw new BusinessException(CatalogPolicyCodes.PolicyPending, 409, "another change to these available options is still being applied; try again shortly");
        }
    }

    /// <summary>
    /// The commit fence of a record content commit or an import execution commit (OD-C14b-4 A; §3.7.3): the committed revisions of the
    /// named heads, each required current (<see cref="RequireCurrent"/>). Empty for <see cref="DesignerOnly"/>.
    /// </summary>
    public IReadOnlyList<CatalogPolicyFenceEntry> Fence(params string[] headKeys)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        if (!IsOrganizationScoped || headKeys.Length == 0)
        {
            return [];
        }

        var keys = headKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        RequireCurrent(keys);
        return keys.Select(k => new CatalogPolicyFenceEntry(k, heads[k].HeadRevision)).ToList();
    }

    /// <summary>
    /// The fence set of a record write over this form (§3.7.3, M5): <c>FIELD_OPTION</c> and <c>LIST_OPTION</c> when the form has a
    /// dropdown field, plus <c>LIST_DEPENDENCY</c> when a field declares a relational <c>optionDependency</c>. Never <c>OPTION_AFFINITY</c>.
    /// </summary>
    public static string[] RecordFenceHeads(bool hasOptionField, bool hasDependentField) =>
        !hasOptionField ? [] : hasDependentField ? [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption, CatalogHeadKeys.ListDependency] : [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption];

    /// <summary>The record fence heads of a write over <paramref name="fields"/> with <paramref name="layout"/> (any dropdown field of the form, placed or carried).</summary>
    public static string[] RecordFenceHeads(FormLayout layout, IEnumerable<FieldDefinition> fields)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fields);
        return RecordFenceHeads(fields.Any(f => f.FieldDataType == FieldDataTypes.Option), layout.Elements.Any(e => e.OptionDependency is not null));
    }

    /// <summary>The commit fence of a record write over <paramref name="fields"/> with <paramref name="layout"/> (§3.7.3).</summary>
    public IReadOnlyList<CatalogPolicyFenceEntry> RecordFence(FormLayout layout, IEnumerable<FieldDefinition> fields) => Fence(RecordFenceHeads(layout, fields));
}

/// <summary>
/// Phase C14b catalogue refusal codes raised by the record and designer write paths. <see cref="PolicyPending"/> (a validated head is
/// committed but not finalized) and <see cref="PolicyChanged"/> (a fenced head advanced before the commit; revalidate and retry) are
/// retryable 409s — the host adds <c>retryable: true</c>; <see cref="IntegrityUnverified"/> is a 503 that fails the affected type closed.
/// </summary>
public static class CatalogPolicyCodes
{
    public const string PolicyChanged = "CATALOG_POLICY_CHANGED";
    public const string PolicyPending = "CATALOG_POLICY_PENDING";
    public const string IntegrityUnverified = "CATALOG_INTEGRITY_UNVERIFIED";

    /// <summary>Whether a business refusal code is a retryable catalogue conflict.</summary>
    public static bool IsRetryable(string errorCode) => errorCode is PolicyChanged or PolicyPending;
}
