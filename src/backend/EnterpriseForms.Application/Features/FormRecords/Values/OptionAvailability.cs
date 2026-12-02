using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.FormRecords.Values;

/// <summary>How a catalogue head was observed (fixtures of <see cref="OptionAvailability.ForOrganization"/>; WP-0 §3.7.3).</summary>
public enum CatalogHeadVerification
{
    /// <summary>The organization's headed rows reproduce the digest the Authority designates; the head is finalized.</summary>
    Verified,

    /// <summary>
    /// The head is <c>Committed</c> but not <c>Finalized</c> and the rows still reproduce the previous digest (the last finalized state):
    /// readable, but a fence or a business-only check refuses with <c>CATALOG_POLICY_PENDING</c> (§3.7.2).
    /// </summary>
    Pending,

    /// <summary>Mismatch, unknown or absent head, not bootstrapped, or Authority unavailable: fails closed for this type (§3.7.3, m3).</summary>
    Unverified,
}

/// <summary>One head of a fixture state: its key, the committed revision a fence names, and how it verified.</summary>
public sealed record CatalogHeadObservation(string HeadKey, long HeadRevision, CatalogHeadVerification Verification);

/// <summary>
/// Phase C14b (WP-0 §3.2, §3.4, §3.6, §3.7.3): the effective option availability of one organization, as the one OPT-4G1 validator
/// (<see cref="FieldValueCodec"/>, <c>CandidateBuilder</c>, <c>SharedFieldWriteBuilder</c>), the import validation, the designer checks and
/// the record projections consume it. A thin adapter over the verified <see cref="IOrganizationCatalogState"/> of lane L-BE-CAT's
/// effective-availability provider (one batched head read per request): effective availability of a field option = designer-active AND not
/// disabled by a <c>FIELD_OPTION</c> overlay AND (list-bound) its list item available AND, for a dependent field, a child of the parent's
/// list item under the effective dependencies. An overlay only narrows (OD-C14b-9 (c)); stored values are never changed by anything here.
/// </summary>
public sealed class OptionAvailability
{
    /// <summary>Every head a write path, designer check or import of this lane consults (one batched read; never OPTION_AFFINITY).</summary>
    public static readonly IReadOnlyList<string> ConsultedHeads =
        [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption, CatalogHeadKeys.ListDependency, CatalogHeadKeys.OrganizationDefaults, CatalogTypeKeys.Language, CatalogTypeKeys.TimeZone];

    private readonly IOrganizationCatalogState? state;

    private OptionAvailability(IOrganizationCatalogState? state) => this.state = state;

    /// <summary>
    /// Designer deactivation only (the pre-C14b OPT-4G1 behaviour): no organization policy, no relational dependency, no fence. Used by unit
    /// fixtures and when no availability source is configured; every user write path in the composed application receives the
    /// organization's availability (the composition registers the source; a source scan test pins that every write call site passes it).
    /// </summary>
    public static OptionAvailability DesignerOnly { get; } = new(null);

    /// <summary>Whether this availability is an organization's (false only for <see cref="DesignerOnly"/>).</summary>
    public bool IsOrganizationScoped => state is not null;

    /// <summary>The adapter over a verified organization state (production path).</summary>
    public static OptionAvailability FromState(IOrganizationCatalogState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new OptionAvailability(state);
    }

    /// <summary>A fixture state (tests): the same semantics as the provider's state, from explicit sets.</summary>
    /// <param name="disabledFieldOptionIds"><c>FIELD_OPTION</c> overlay rows with <c>is_option_enabled = false</c>.</param>
    /// <param name="unavailableListItemIds">List items globally inactive or disabled by a <c>LIST_OPTION</c> policy.</param>
    /// <param name="dependencyEdges">Every effective dependency edge (global plus the organization's own), parent list item → child list item.</param>
    /// <param name="disabledOptionListIds">Lists the organization disabled (<c>is_list_enabled = false</c>).</param>
    /// <param name="disabledLanguageCodes">Languages disabled by a <c>LANGUAGE</c> policy.</param>
    /// <param name="disabledTimeZoneIds">IANA zones disabled by a <c>TIME_ZONE</c> policy.</param>
    /// <param name="heads">The heads, one per head key; a key not listed is unverified.</param>
    public static OptionAvailability ForOrganization(
        IEnumerable<Guid> disabledFieldOptionIds,
        IEnumerable<Guid> unavailableListItemIds,
        IEnumerable<(Guid ParentOptionListItemId, Guid ChildOptionListItemId)> dependencyEdges,
        IEnumerable<Guid> disabledOptionListIds,
        IEnumerable<string> disabledLanguageCodes,
        IEnumerable<string> disabledTimeZoneIds,
        IEnumerable<CatalogHeadObservation> heads) =>
        new(new FixtureCatalogState(disabledFieldOptionIds, unavailableListItemIds, dependencyEdges, disabledOptionListIds, disabledLanguageCodes, disabledTimeZoneIds, heads));

    /// <summary>The availability of a field option without the parent check (designer deactivation wins as the reported reason).</summary>
    public CatalogAvailabilityStatus StatusOf(FieldOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (state is null)
        {
            return option.IsActive ? CatalogAvailabilityStatus.Available : CatalogAvailabilityStatus.DeactivatedByDesigner;
        }

        var resolution = state.ResolveFieldOption(new FieldOptionAvailabilityRequest(option.FieldOptionId, option.IsActive, option.OptionListItemId));
        if (resolution.IntegrityUnverified)
        {
            // A write never gets here (it required the heads first); a read omits the status of an unverified type (m3).
            throw new BusinessException(CatalogPolicyCodes.IntegrityUnverified, 503, "this organization catalogue could not be verified; nothing that depends on it was changed");
        }

        return resolution.Status;
    }

    /// <summary>Whether a new selection of <paramref name="option"/> is allowed (parent compatibility is checked separately).</summary>
    public bool IsSelectable(FieldOption option) => StatusOf(option) == CatalogAvailabilityStatus.Available;

    /// <summary>
    /// Relational dependent selection (§3.4): the child option is allowed for the parent's stored option when both are list-bound and the
    /// effective dependencies (global plus the organization's) contain the edge. A missing parent selection or an unbound option allows
    /// nothing (fail closed). Without an organization (designer only) nothing is relationally constrained.
    /// </summary>
    public bool IsCompatibleWithParent(FieldOption child, FieldOption? parent)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (state is null)
        {
            return true;
        }

        return parent?.OptionListItemId is { } parentItem && child.OptionListItemId is { } childItem && state.IsDependencyAllowed(parentItem, childItem);
    }

    /// <summary>Whether any effective dependency maps an item of the parent list to an item of the child list (publish-time binding check, §3.4).</summary>
    public bool HasDependencyMap(Guid parentOptionListId, Guid childOptionListId) => state is null || state.HasDependencyMap(parentOptionListId, childOptionListId);

    /// <summary>Whether the organization keeps the list enabled for new bindings (§3.2, m11).</summary>
    public bool IsListEnabled(Guid optionListId) => state is null || state.IsListEnabled(optionListId);

    /// <summary>Whether the language may be newly used (translations, source language; M9). <c>en</c> is always enabled.</summary>
    public bool IsLanguageEnabled(string languageCode) =>
        state is null || string.Equals(languageCode, "en", StringComparison.Ordinal) || state.ResolveReferenceEntry(CatalogTypeKeys.Language, languageCode).IsAvailable;

    /// <summary>Whether the IANA zone may be used for a new interpretation (imports, m5).</summary>
    public bool IsTimeZoneEnabled(string ianaTimeZoneId) => state is null || state.ResolveReferenceEntry(CatalogTypeKeys.TimeZone, ianaTimeZoneId).IsAvailable;

    /// <summary>Whether a read may report availability statuses of this head's type (m3: verified, never unverified).</summary>
    public bool IsReadable(string headKey) => state is null || state.IsVerified(headKey);

    /// <summary>Head keys whose availability could not be verified for a read (m3: statuses of these types are omitted).</summary>
    public IReadOnlyList<string> UnverifiedTypes(params string[] headKeys) =>
        state is null ? [] : headKeys.Where(k => !state.IsVerified(k)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// A validating write (record content, import) needs these heads verified and its validation current: <c>CATALOG_INTEGRITY_UNVERIFIED</c>
    /// (503) for an unverified head, <c>CATALOG_POLICY_PENDING</c> (409, retryable) when the rows are still the previous state of a head the
    /// Authority already committed (such a commit would be fenced out anyway).
    /// </summary>
    public void RequireCurrent(params string[] headKeys)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        if (state is not null && headKeys.Length > 0)
        {
            _ = state.Fence(headKeys);
        }
    }

    /// <summary>
    /// The business-only checks (re-review m-2: designer translations and source language, list binding, publication defaults): unverified
    /// fails closed (503); a head Committed but not Finalized refuses with <c>CATALOG_POLICY_PENDING</c> (409, retryable).
    /// </summary>
    public void RequireSettled(params string[] headKeys)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        if (state is not null && headKeys.Length > 0)
        {
            state.RequireSettledForBusinessOnlyCheck(headKeys);
        }
    }

    /// <summary>
    /// The commit fence of a record content commit or an import execution commit (OD-C14b-4 A; §3.7.3): the committed revisions of the named
    /// heads (each required current, as <see cref="RequireCurrent"/>). Empty for <see cref="DesignerOnly"/>. Never OPTION_AFFINITY.
    /// </summary>
    public IReadOnlyList<CatalogPolicyFenceEntry> Fence(params string[] headKeys)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        return state is null || headKeys.Length == 0 ? [] : state.Fence(headKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The fence set of a record write over a form (§3.7.3, M5): <c>FIELD_OPTION</c> and <c>LIST_OPTION</c> when the form has a dropdown
    /// field, plus <c>LIST_DEPENDENCY</c> when a field declares a relational <c>optionDependency</c>. Never <c>OPTION_AFFINITY</c>.
    /// </summary>
    public static string[] RecordFenceHeads(bool hasOptionField, bool hasDependentField) =>
        !hasOptionField ? [] : hasDependentField ? [.. CatalogFenceSets.DependentOptionFields] : [.. CatalogFenceSets.OptionFields];

    /// <summary>The record fence heads of a write over <paramref name="fields"/> with <paramref name="layout"/> (any dropdown field of the form, placed or carried).</summary>
    public static string[] RecordFenceHeads(FormLayout layout, IEnumerable<FieldDefinition> fields)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fields);
        return RecordFenceHeads(fields.Any(f => f.FieldDataType == FieldDataTypes.Option), layout.Elements.Any(e => e.OptionDependency is not null));
    }

    /// <summary>The commit fence of a record write over <paramref name="fields"/> with <paramref name="layout"/> (§3.7.3).</summary>
    public IReadOnlyList<CatalogPolicyFenceEntry> RecordFence(FormLayout layout, IEnumerable<FieldDefinition> fields) => Fence(RecordFenceHeads(layout, fields));

    /// <summary>A fixture <see cref="IOrganizationCatalogState"/> with the provider's semantics (tests of the write paths).</summary>
    private sealed class FixtureCatalogState : IOrganizationCatalogState
    {
        private readonly HashSet<Guid> disabledFieldOptionIds;
        private readonly HashSet<Guid> unavailableListItemIds;
        private readonly HashSet<(Guid, Guid)> edges;
        private readonly HashSet<Guid> disabledOptionListIds;
        private readonly HashSet<string> disabledLanguageCodes;
        private readonly HashSet<string> disabledTimeZoneIds;
        private readonly Dictionary<string, CatalogHeadObservation> heads;

        public FixtureCatalogState(IEnumerable<Guid> disabledFieldOptionIds, IEnumerable<Guid> unavailableListItemIds, IEnumerable<(Guid, Guid)> dependencyEdges, IEnumerable<Guid> disabledOptionListIds,
            IEnumerable<string> disabledLanguageCodes, IEnumerable<string> disabledTimeZoneIds, IEnumerable<CatalogHeadObservation> heads)
        {
            this.disabledFieldOptionIds = [.. disabledFieldOptionIds];
            this.unavailableListItemIds = [.. unavailableListItemIds];
            edges = [.. dependencyEdges];
            this.disabledOptionListIds = [.. disabledOptionListIds];
            this.disabledLanguageCodes = new HashSet<string>(disabledLanguageCodes, StringComparer.Ordinal);
            this.disabledTimeZoneIds = new HashSet<string>(disabledTimeZoneIds, StringComparer.Ordinal);
            this.heads = heads.ToDictionary(h => h.HeadKey, StringComparer.Ordinal);
        }

        public Guid OrganizationId => Guid.Empty;

        public string CatalogVersion => "fixture";

        public IReadOnlyCollection<string> VerifiedHeadKeys => heads.Values.Where(h => h.Verification != CatalogHeadVerification.Unverified).Select(h => h.HeadKey).ToList();

        public IReadOnlyCollection<string> UnverifiedHeadKeys => CatalogHeadKeys.All.Where(k => !IsVerified(k)).ToList();

        public bool IsVerified(string headKey) => heads.TryGetValue(headKey, out var head) && head.Verification != CatalogHeadVerification.Unverified;

        public long HeadRevision(string headKey) => IsVerified(headKey) ? heads[headKey].HeadRevision : throw Unverified();

        public bool IsCommittedNotFinalized(string headKey) => heads.TryGetValue(headKey, out var head) && head.Verification == CatalogHeadVerification.Pending;

        public void RequireVerified(params string[] headKeys)
        {
            if (headKeys.Any(k => !IsVerified(k)))
            {
                throw Unverified();
            }
        }

        public void RequireSettledForBusinessOnlyCheck(params string[] headKeys)
        {
            RequireVerified(headKeys);
            if (headKeys.Any(IsCommittedNotFinalized))
            {
                throw Pending();
            }
        }

        public IReadOnlyList<CatalogPolicyFenceEntry> Fence(IEnumerable<string> headKeys)
        {
            var keys = headKeys.ToArray();
            RequireSettledForBusinessOnlyCheck(keys); // fixture heads are pending only while their rows are the previous state
            return keys.Select(k => new CatalogPolicyFenceEntry(k, heads[k].HeadRevision)).ToList();
        }

        public OptionAvailabilityResolution ResolveFieldOption(FieldOptionAvailabilityRequest request)
        {
            if (!IsVerified(CatalogTypeKeys.FieldOption) || (request.OptionListItemId is not null && !IsVerified(CatalogTypeKeys.ListOption)))
            {
                return new OptionAvailabilityResolution(CatalogAvailabilityStatus.DisabledByOrganization, OptionUnavailabilityCause.None, true, CatalogTypeKeys.FieldOption);
            }

            if (!request.IsDesignerActive)
            {
                return new OptionAvailabilityResolution(CatalogAvailabilityStatus.DeactivatedByDesigner, OptionUnavailabilityCause.DesignerDeactivated);
            }

            if (disabledFieldOptionIds.Contains(request.FieldOptionId) || (request.OptionListItemId is { } item && unavailableListItemIds.Contains(item)))
            {
                return new OptionAvailabilityResolution(CatalogAvailabilityStatus.DisabledByOrganization, OptionUnavailabilityCause.DisabledByOrganization);
            }

            return request.ParentOptionListItemId is { } parent && (request.OptionListItemId is not { } child || !edges.Contains((parent, child)))
                ? new OptionAvailabilityResolution(CatalogAvailabilityStatus.IncompatibleWithParent, OptionUnavailabilityCause.IncompatibleWithParent)
                : new OptionAvailabilityResolution(CatalogAvailabilityStatus.Available, OptionUnavailabilityCause.None);
        }

        public OptionAvailabilityResolution ResolveListItem(Guid optionListItemId) => unavailableListItemIds.Contains(optionListItemId)
            ? new OptionAvailabilityResolution(CatalogAvailabilityStatus.DisabledByOrganization, OptionUnavailabilityCause.DisabledByOrganization)
            : new OptionAvailabilityResolution(CatalogAvailabilityStatus.Available, OptionUnavailabilityCause.None);

        public bool IsDependencyAllowed(Guid parentOptionListItemId, Guid childOptionListItemId) => edges.Contains((parentOptionListItemId, childOptionListItemId));

        public IReadOnlyList<Guid> AllowedChildren(Guid parentOptionListItemId) => edges.Where(e => e.Item1 == parentOptionListItemId).Select(e => e.Item2).ToList();

        public bool HasDependencyMap(Guid parentOptionListId, Guid childOptionListId) => false;

        public bool IsListEnabled(Guid optionListId) => !disabledOptionListIds.Contains(optionListId);

        public Guid? ListDefaultItemId(Guid optionListId) => null;

        public OptionAvailabilityResolution ResolveReferenceEntry(string catalogTypeKey, string naturalKey)
        {
            var disabled = catalogTypeKey switch
            {
                CatalogTypeKeys.Language => disabledLanguageCodes.Contains(naturalKey),
                CatalogTypeKeys.TimeZone => disabledTimeZoneIds.Contains(naturalKey),
                _ => false,
            };
            return disabled
                ? new OptionAvailabilityResolution(CatalogAvailabilityStatus.DisabledByOrganization, OptionUnavailabilityCause.DisabledByOrganization)
                : new OptionAvailabilityResolution(CatalogAvailabilityStatus.Available, OptionUnavailabilityCause.None);
        }

        private static BusinessException Unverified() => new(CatalogPolicyCodes.IntegrityUnverified, 503, "this organization catalogue could not be verified");

        private static BusinessException Pending() => new(CatalogPolicyCodes.PolicyPending, 409, "another change to these available options is still being applied; try again shortly");
    }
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
