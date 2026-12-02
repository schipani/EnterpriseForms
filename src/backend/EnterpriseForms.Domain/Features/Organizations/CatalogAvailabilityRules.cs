namespace EnterpriseForms.Domain.Features.Organizations;

/// <summary>Violation codes of the organization catalogue rules (code-keyed problems; no label, value or other organization's data).</summary>
public static class CatalogRuleCodes
{
    /// <summary>A mandatory catalogue would have no enabled, globally active entry.</summary>
    public const string CatalogWouldBeEmpty = "CATALOG_WOULD_BE_EMPTY";

    /// <summary>A configured organization default would be disabled (or is not globally active) without being replaced in the same change.</summary>
    public const string OrganizationDefaultDisabled = "ORGANIZATION_DEFAULT_DISABLED";

    /// <summary><c>en</c> is the translation fallback and cannot be disabled (§4G, WP-0 §3.10).</summary>
    public const string FallbackLanguageRequired = "FALLBACK_LANGUAGE_REQUIRED";

    /// <summary>The default region does not contain the default country.</summary>
    public const string DefaultRegionMismatch = "DEFAULT_REGION_MISMATCH";

    /// <summary>A policy row does not carry exactly the typed reference its catalogue type selects.</summary>
    public const string PolicyReferenceInvalid = "POLICY_REFERENCE_INVALID";

    public const string DependencyCycle = "DEPENDENCY_CYCLE";

    public const string DependencyScopeInvalid = "DEPENDENCY_SCOPE_INVALID";
}

/// <summary>One rule violation; <see cref="EntryId"/> names the offending entry when there is one.</summary>
public sealed record CatalogRuleViolation(string Code, string? CatalogTypeKey = null, Guid? EntryId = null);

/// <summary>The effective availability status of one catalogue entry or stored option value (§3.6 projections).</summary>
public enum CatalogAvailabilityStatus
{
    Available,
    DisabledByOrganization,
    DeactivatedByDesigner,
    IncompatibleWithParent,
}

/// <summary>
/// Pure §3.2/§4G rules: effective availability and the organization-level invariants a policy, default or localization change must keep.
/// The callers (L-BE-CAT command handlers and the Authority) apply them to the candidate state, never to a partially applied batch.
/// </summary>
public static class CatalogAvailabilityRules
{
    /// <summary>
    /// Effective availability = globally active AND not disabled by the organization AND (field option) not deactivated by the designer AND
    /// (list-bound field option) its list item available AND parent-compatible. An organization overlay can only narrow: it never makes a
    /// designer-deactivated or globally inactive entry available (OD-C14b-9 (c)). Designer deactivation wins as the reported reason.
    /// </summary>
    public static CatalogAvailabilityStatus Resolve(bool globallyActive, bool organizationEnabled, bool designerActive = true, bool listItemAvailable = true, bool parentCompatible = true)
    {
        if (!designerActive)
        {
            return CatalogAvailabilityStatus.DeactivatedByDesigner;
        }

        if (!globallyActive || !organizationEnabled || !listItemAvailable)
        {
            return CatalogAvailabilityStatus.DisabledByOrganization;
        }

        return parentCompatible ? CatalogAvailabilityStatus.Available : CatalogAvailabilityStatus.IncompatibleWithParent;
    }

    /// <summary>The <c>reason</c> parameter of <c>ORGANIZATION_OPTION_DISABLED</c> for an unavailable status (null when available).</summary>
    public static string? RefusalReason(CatalogAvailabilityStatus status) => status switch
    {
        CatalogAvailabilityStatus.DeactivatedByDesigner => "DESIGNER_DEACTIVATED",
        CatalogAvailabilityStatus.DisabledByOrganization => "DISABLED_BY_ORGANIZATION",
        CatalogAvailabilityStatus.IncompatibleWithParent => "INCOMPATIBLE_WITH_PARENT",
        _ => null,
    };

    /// <summary>
    /// Validates the organization's candidate availability state as a whole (after the change is applied):
    /// <list type="bullet">
    /// <item>every mandatory catalogue keeps at least one globally active, enabled entry (<see cref="CatalogRuleCodes.CatalogWouldBeEmpty"/>);</item>
    /// <item><c>en</c> stays enabled (<see cref="CatalogRuleCodes.FallbackLanguageRequired"/>);</item>
    /// <item>every configured default is globally active and enabled (<see cref="CatalogRuleCodes.OrganizationDefaultDisabled"/>), so disabling
    /// a default is accepted only when the same change replaces it.</item>
    /// </list>
    /// </summary>
    /// <param name="globallyActiveEntries">Per catalogue type key, the ids of its globally active entries (the verified reference snapshot).</param>
    /// <param name="disabledEntries">The organization's disabled entries after the change.</param>
    /// <param name="defaults">The organization's defaults after the change (catalogue type key → entry id), including list defaults as <c>LIST_OPTION</c> references.</param>
    /// <param name="englishLanguageId">The id of the <c>en</c> supported language.</param>
    public static IReadOnlyList<CatalogRuleViolation> ValidateOrganizationState(
        IReadOnlyDictionary<string, IReadOnlyCollection<Guid>> globallyActiveEntries,
        IReadOnlySet<CatalogEntryReference> disabledEntries,
        IReadOnlyCollection<CatalogEntryReference> defaults,
        Guid englishLanguageId)
    {
        ArgumentNullException.ThrowIfNull(globallyActiveEntries);
        ArgumentNullException.ThrowIfNull(disabledEntries);
        ArgumentNullException.ThrowIfNull(defaults);
        var violations = new List<CatalogRuleViolation>();
        foreach (var type in CatalogTypeKeys.Mandatory)
        {
            var active = globallyActiveEntries.TryGetValue(type, out var ids) ? ids : [];
            if (!active.Any(id => !disabledEntries.Contains(new CatalogEntryReference(type, id))))
            {
                violations.Add(new CatalogRuleViolation(CatalogRuleCodes.CatalogWouldBeEmpty, type));
            }
        }

        if (disabledEntries.Contains(new CatalogEntryReference(CatalogTypeKeys.Language, englishLanguageId)))
        {
            violations.Add(new CatalogRuleViolation(CatalogRuleCodes.FallbackLanguageRequired, CatalogTypeKeys.Language, englishLanguageId));
        }

        foreach (var reference in defaults.OrderBy(d => d.CatalogTypeKey, StringComparer.Ordinal).ThenBy(d => d.EntryId))
        {
            var globallyActive = !globallyActiveEntries.TryGetValue(reference.CatalogTypeKey, out var ids) || ids.Contains(reference.EntryId);
            if (!reference.IsValid || !globallyActive || disabledEntries.Contains(reference))
            {
                violations.Add(new CatalogRuleViolation(CatalogRuleCodes.OrganizationDefaultDisabled, reference.CatalogTypeKey, reference.EntryId));
            }
        }

        return violations;
    }

    /// <summary>
    /// The organization defaults' parent consistency: when a default region is chosen, the default country belongs to it (§4F "a concrete
    /// country is still required for country-specific rules").
    /// </summary>
    public static CatalogRuleViolation? ValidateDefaultRegion(Guid? defaultRegionId, Guid? defaultCountryRegionId) =>
        defaultRegionId is { } region && defaultCountryRegionId != region
            ? new CatalogRuleViolation(CatalogRuleCodes.DefaultRegionMismatch, CatalogTypeKeys.Region, region)
            : null;

    /// <summary>The shape rule of a policy row: a known key and exactly the matching typed reference.</summary>
    public static CatalogRuleViolation? ValidatePolicyRow(OrganizationCatalogOptionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return CatalogTypedReferences.HasExactlyOneMatchingReference(policy) ? null : new CatalogRuleViolation(CatalogRuleCodes.PolicyReferenceInvalid, policy.CatalogTypeKey);
    }
}
