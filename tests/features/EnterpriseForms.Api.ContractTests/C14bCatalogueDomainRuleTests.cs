using EnterpriseForms.Domain.Features.Organizations;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b WP-A2 (WP-0 §3.2, §3.3, §3.7): the pure catalogue domain rules — exactly one typed reference matching the catalogue type,
/// row-version shape and transitions, effective availability (an organization overlay only narrows), mandatory non-empty catalogues,
/// <c>en</c> cannot be disabled, defaults must stay enabled, the default region contains the default country, and list dependency scope and
/// cycle rules.
/// </summary>
public sealed class C14bCatalogueDomainRuleTests
{
    private static readonly Guid English = Guid.CreateVersion7();
    private static readonly Guid French = Guid.CreateVersion7();
    private static readonly Guid Canada = Guid.CreateVersion7();
    private static readonly Guid Mexico = Guid.CreateVersion7();
    private static readonly Guid Toronto = Guid.CreateVersion7();
    private static readonly Guid Winnipeg = Guid.CreateVersion7();
    private static readonly Guid IsoDate = Guid.CreateVersion7();
    private static readonly Guid EnCa = Guid.CreateVersion7();

    [Fact]
    public void APolicyCarriesExactlyTheTypedReferenceOfItsCatalogueType()
    {
        var policy = new OrganizationCatalogOptionPolicy();
        foreach (var key in CatalogTypeKeys.All)
        {
            var id = Guid.CreateVersion7();
            CatalogTypedReferences.Write(policy, new CatalogEntryReference(key, id));
            Assert.Equal(new CatalogEntryReference(key, id), CatalogTypedReferences.Read(policy));
            Assert.Null(CatalogAvailabilityRules.ValidatePolicyRow(policy));
        }

        // A second column, a column of another type or an unknown key is refused.
        CatalogTypedReferences.Write(policy, new CatalogEntryReference(CatalogTypeKeys.Country, Canada));
        policy.TimeZoneCatalogId = Toronto;
        Assert.Null(CatalogTypedReferences.Read(policy));
        Assert.Equal(CatalogRuleCodes.PolicyReferenceInvalid, CatalogAvailabilityRules.ValidatePolicyRow(policy)!.Code);
        policy.CountryId = null;
        Assert.Null(CatalogTypedReferences.Read(policy)); // key COUNTRY, column TIME_ZONE
        policy.CatalogTypeKey = "CURRENCY";
        Assert.Null(CatalogTypedReferences.Read(policy));
        Assert.Throws<ArgumentException>(() => CatalogTypedReferences.Write(policy, new CatalogEntryReference("CURRENCY", Canada)));
        Assert.Throws<ArgumentException>(() => CatalogTypedReferences.Write(policy, new CatalogEntryReference(CatalogTypeKeys.Country, Guid.Empty)));
    }

    [Fact]
    public void TheCheckConstraintNamesOnlyTheColumnsOfTheAllowedKeys()
    {
        var all = CatalogTypedReferences.CheckConstraintSql(CatalogTypeKeys.All);
        Assert.Contains("num_nonnulls(geographic_region_id, country_id, administrative_division_id, time_zone_catalog_id, supported_language_id, date_format_preset_id, number_format_preset_id, option_list_item_id, field_option_id) = 1", all, StringComparison.Ordinal);
        Assert.Contains("(catalog_type_key = 'FIELD_OPTION') = (field_option_id IS NOT NULL)", all, StringComparison.Ordinal);
        var named = CatalogTypedReferences.CheckConstraintSql(CatalogTypeKeys.Named);
        Assert.DoesNotContain("option_list_item_id", named, StringComparison.Ordinal);
        Assert.DoesNotContain("field_option_id", named, StringComparison.Ordinal);
        Assert.Equal(CatalogTypeKeys.All.Count, CatalogTypeKeys.ReferenceColumns.Count);
        Assert.Equal(CatalogTypeKeys.All.Count + 3, CatalogHeadKeys.All.Count);
        Assert.Contains(CatalogHeadKeys.ListDependency, CatalogHeadKeys.All);
        Assert.Contains(CatalogHeadKeys.OptionAffinity, CatalogHeadKeys.All);
        Assert.Contains(CatalogHeadKeys.OrganizationDefaults, CatalogHeadKeys.All);
    }

    [Theory]
    [InlineData("Staged", "Effective", true)]
    [InlineData("Staged", "Abandoned", true)]
    [InlineData("Effective", "Superseded", true)]
    [InlineData("Effective", "Abandoned", false)]
    [InlineData("Superseded", "Effective", false)]
    [InlineData("Abandoned", "Staged", false)]
    [InlineData("Abandoned", "Effective", false)]
    [InlineData("Staged", "Superseded", false)]
    public void RowVersionsMoveOnlyForward(string from, string to, bool allowed) => Assert.Equal(allowed, CatalogRowVersionStates.CanTransition(from, to));

    [Fact]
    public void ChangesAndCandidatesMoveOnlyFromStaged()
    {
        Assert.True(CatalogChangeStates.CanTransition("Staged", "Registered"));
        Assert.True(CatalogChangeStates.CanTransition("Staged", "RecoveryBlocked"));
        Assert.False(CatalogChangeStates.CanTransition("RecoveryBlocked", "Registered"));
        Assert.False(CatalogChangeStates.CanTransition("Registered", "Abandoned"));
        Assert.True(OrganizationSettingCandidateStates.CanTransition("Staged", "Abandoned"));
        Assert.False(OrganizationSettingCandidateStates.CanTransition("Abandoned", "Registered"));
    }

    [Fact]
    public void RowVersionShapeAndAsIfRegisteredFollowTheStagingProtocol()
    {
        var tenant = Guid.CreateVersion7();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var current = Dependency(tenant, CatalogRowVersionStates.Effective, staged: first);
        var replaced = Dependency(tenant, CatalogRowVersionStates.Effective, staged: first, retired: second);
        var candidate = Dependency(tenant, CatalogRowVersionStates.Staged, staged: second);
        var unrelated = Dependency(tenant, CatalogRowVersionStates.Staged, staged: Guid.CreateVersion7());
        var history = Dependency(tenant, CatalogRowVersionStates.Superseded, staged: Guid.CreateVersion7(), retired: first);
        var global = new ListOptionDependency { TenantId = null, RowVersionStateName = CatalogRowVersionStates.Effective };
        Assert.All(new[] { current, replaced, candidate, unrelated, history, global }, r => Assert.True(CatalogRowVersions.IsWellFormed(r)));

        Assert.False(CatalogRowVersions.IsWellFormed(Dependency(tenant, CatalogRowVersionStates.Superseded, staged: first)));
        Assert.False(CatalogRowVersions.IsWellFormed(Dependency(tenant, CatalogRowVersionStates.Staged, staged: first, retired: second)));
        Assert.False(CatalogRowVersions.IsWellFormed(Dependency(tenant, CatalogRowVersionStates.Effective, staged: first, retired: first)));
        Assert.False(CatalogRowVersions.IsWellFormed(new ListOptionDependency { TenantId = tenant, RowVersionStateName = CatalogRowVersionStates.Effective }));
        Assert.False(CatalogRowVersions.IsWellFormed(new ListOptionDependency { TenantId = null, RowVersionStateName = CatalogRowVersionStates.Staged }));
        Assert.False(CatalogRowVersions.IsWellFormed(Dependency(tenant, "Deleted", staged: first)));

        var rows = new[] { current, replaced, candidate, unrelated, history, global };
        Assert.Equal([current, replaced, global], CatalogRowVersions.EffectiveOnly(rows));
        Assert.Equal([current, candidate, global], CatalogRowVersions.AsIfRegistered(rows, second));
    }

    [Theory]
    [InlineData(true, true, true, true, true, CatalogAvailabilityStatus.Available)]
    [InlineData(true, false, true, true, true, CatalogAvailabilityStatus.DisabledByOrganization)]
    [InlineData(false, true, true, true, true, CatalogAvailabilityStatus.DisabledByOrganization)]
    [InlineData(true, true, true, false, true, CatalogAvailabilityStatus.DisabledByOrganization)]
    [InlineData(true, true, true, true, false, CatalogAvailabilityStatus.IncompatibleWithParent)]
    [InlineData(true, true, false, true, true, CatalogAvailabilityStatus.DeactivatedByDesigner)]
    [InlineData(true, false, false, true, true, CatalogAvailabilityStatus.DeactivatedByDesigner)]
    public void AvailabilityOnlyNarrowsAndReportsTheCause(bool globallyActive, bool organizationEnabled, bool designerActive, bool listItemAvailable, bool parentCompatible, CatalogAvailabilityStatus expected)
    {
        var status = CatalogAvailabilityRules.Resolve(globallyActive, organizationEnabled, designerActive, listItemAvailable, parentCompatible);
        Assert.Equal(expected, status);
        Assert.Equal(status == CatalogAvailabilityStatus.Available, CatalogAvailabilityRules.RefusalReason(status) is null);
    }

    [Fact]
    public void AnOrganizationOverlayCanNeverEnableADesignerDeactivatedOption() =>
        Assert.Equal(CatalogAvailabilityStatus.DeactivatedByDesigner, CatalogAvailabilityRules.Resolve(globallyActive: true, organizationEnabled: true, designerActive: false));

    [Fact]
    public void AValidStateHasNoViolations() => Assert.Empty(Validate(disabled: [Ref(CatalogTypeKeys.TimeZone, Winnipeg)]));

    [Fact]
    public void DisablingTheLastEntryOfAMandatoryCatalogueIsRefused()
    {
        var violations = Validate(disabled: [Ref(CatalogTypeKeys.TimeZone, Toronto), Ref(CatalogTypeKeys.TimeZone, Winnipeg)]);
        Assert.Contains(violations, v => v.Code == CatalogRuleCodes.CatalogWouldBeEmpty && v.CatalogTypeKey == CatalogTypeKeys.TimeZone);
        Assert.Contains(violations, v => v.Code == CatalogRuleCodes.OrganizationDefaultDisabled && v.EntryId == Toronto);
    }

    [Fact]
    public void EnglishCannotBeDisabledEvenWhenAnotherLanguageRemains()
    {
        var violations = Validate(disabled: [Ref(CatalogTypeKeys.Language, English)], defaults: [Ref(CatalogTypeKeys.Language, French)]);
        Assert.Equal([CatalogRuleCodes.FallbackLanguageRequired], violations.Select(v => v.Code));
    }

    [Fact]
    public void ADefaultMustStayEnabledUnlessReplacedInTheSameChange()
    {
        Assert.Contains(Validate(disabled: [Ref(CatalogTypeKeys.Country, Canada)]), v => v.Code == CatalogRuleCodes.OrganizationDefaultDisabled && v.EntryId == Canada);

        // The same change replaces the default: accepted.
        Assert.Empty(Validate(disabled: [Ref(CatalogTypeKeys.Country, Canada)], defaults: [Ref(CatalogTypeKeys.Country, Mexico), Ref(CatalogTypeKeys.TimeZone, Toronto)]));

        // A default that is not globally active is refused too.
        Assert.Contains(Validate(disabled: [], defaults: [Ref(CatalogTypeKeys.Country, Guid.CreateVersion7())]), v => v.Code == CatalogRuleCodes.OrganizationDefaultDisabled);
    }

    [Fact]
    public void TheDefaultRegionMustContainTheDefaultCountry()
    {
        var europe = Guid.CreateVersion7();
        var northAmerica = Guid.CreateVersion7();
        Assert.Null(CatalogAvailabilityRules.ValidateDefaultRegion(null, northAmerica));
        Assert.Null(CatalogAvailabilityRules.ValidateDefaultRegion(europe, europe));
        Assert.Equal(CatalogRuleCodes.DefaultRegionMismatch, CatalogAvailabilityRules.ValidateDefaultRegion(europe, northAmerica)!.Code);
        Assert.NotNull(CatalogAvailabilityRules.ValidateDefaultRegion(europe, null));
    }

    [Fact]
    public void DependencyScopeRulesRefuseSelfSameListCrossTenantAndGlobalToOrganizationEdges()
    {
        var tenant = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var (globalCountries, globalProvinces, ownList, otherList) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (ca, on, qc, mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var items = new Dictionary<Guid, Guid> { [ca] = globalCountries, [on] = globalProvinces, [qc] = globalProvinces, [mine] = ownList, [theirs] = otherList };
        var lists = new Dictionary<Guid, DependencyListScope>
        {
            [globalCountries] = new(globalCountries, null), [globalProvinces] = new(globalProvinces, null), [ownList] = new(ownList, tenant), [otherList] = new(otherList, other),
        };

        Assert.Empty(ListDependencyRules.Validate([new(ca, on, null), new(ca, qc, null), new(on, mine, tenant)], items, lists));

        DependencyEdge[] refused = [new(ca, ca, tenant), new(on, qc, tenant), new(ca, theirs, tenant), new(ca, mine, null), new(ca, Guid.CreateVersion7(), tenant)];
        foreach (var edge in refused)
        {
            Assert.Equal([CatalogRuleCodes.DependencyScopeInvalid], ListDependencyRules.Validate([edge], items, lists).Select(v => v.Code));
        }
    }

    [Fact]
    public void ADependencyCycleBetweenListsIsRefused()
    {
        var tenant = Guid.CreateVersion7();
        var (listA, listB, listC) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (a, b, c) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var items = new Dictionary<Guid, Guid> { [a] = listA, [b] = listB, [c] = listC };
        var lists = new[] { listA, listB, listC }.ToDictionary(l => l, l => new DependencyListScope(l, tenant));

        Assert.Empty(ListDependencyRules.Validate([new(a, b, tenant), new(b, c, tenant)], items, lists));
        var violations = ListDependencyRules.Validate([new(a, b, tenant), new(b, c, tenant), new(c, a, tenant)], items, lists);
        Assert.All(violations, v => Assert.Equal(CatalogRuleCodes.DependencyCycle, v.Code));
        Assert.Equal(new[] { listA, listB, listC }.Order(), violations.Select(v => v.EntryId!.Value));
    }

    private static CatalogEntryReference Ref(string key, Guid id) => new(key, id);

    private static IReadOnlyList<CatalogRuleViolation> Validate(CatalogEntryReference[] disabled, CatalogEntryReference[]? defaults = null)
    {
        var active = new Dictionary<string, IReadOnlyCollection<Guid>>
        {
            [CatalogTypeKeys.Country] = [Canada, Mexico],
            [CatalogTypeKeys.TimeZone] = [Toronto, Winnipeg],
            [CatalogTypeKeys.Language] = [English, French],
            [CatalogTypeKeys.DateFormat] = [IsoDate],
            [CatalogTypeKeys.NumberFormat] = [EnCa],
        };
        defaults ??= [Ref(CatalogTypeKeys.Country, Canada), Ref(CatalogTypeKeys.TimeZone, Toronto), Ref(CatalogTypeKeys.Language, English)];
        return CatalogAvailabilityRules.ValidateOrganizationState(active, disabled.ToHashSet(), defaults, English);
    }

    private static ListOptionDependency Dependency(Guid tenant, string state, Guid staged, Guid? retired = null) =>
        new() { ListOptionDependencyId = Guid.CreateVersion7(), TenantId = tenant, RowVersionStateName = state, StagedByOrganizationCatalogChangeId = staged, RetiredByOrganizationCatalogChangeId = retired };
}
