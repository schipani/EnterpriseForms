using System.Globalization;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ordering;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Application.Features.UserPreferences;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Lookups;

/// <summary>
/// Phase C14b (WP-0 §3.1, §3.5, §5): every picker lookup. Each request reads the type's head, <c>ORGANIZATION_DEFAULTS</c> (context tiers and
/// defaults) and <c>OPTION_AFFINITY</c> (tenant affinity overrides) in one batched Authority call and verifies the organization's rows; the
/// global entries come from the verified reference snapshot only. Any of them unverified → 503 <c>CATALOG_INTEGRITY_UNVERIFIED</c> for this
/// type (other types keep working). Any bound member may look up (the Authority head read refuses non-members). Legacy response fields keep
/// their pre-C14b content; <c>EffectiveOptions</c> is the organization's server-ordered, policy-filtered list.
/// Security review m-2 (§4G): <c>includeUnavailable=true</c> (the organization-disabled group) is honoured only for a caller holding the
/// matching manage permission (LANGUAGE: <c>manage_organization_localization</c>, every other type <c>manage_organization_catalog</c>); for
/// every other member the flag is ignored. Review minor: cursors bind every head revision the ordering depends on (the type, and
/// ORGANIZATION_DEFAULTS, OPTION_AFFINITY and, for a dependent lookup, LIST_DEPENDENCY), so a change between pages invalidates the cursor.
/// </summary>
public sealed class CatalogueLookupHandlers(OrganizationCatalogStateProvider provider, TimeProvider clock, IAuthorizationAuthorityClient? authority = null) :
    IGetRegionCatalogHandler, IGetCountryCatalogHandler, IGetAdministrativeDivisionCatalogHandler, IGetTimeZoneCatalogHandler,
    IGetLanguageCatalogHandler, IGetDateFormatCatalogHandler, IGetNumberFormatCatalogHandler, IGetListOptionsHandler
{
    async Task<CatalogOptionsResponse> IGetRegionCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken) =>
        await LookupAsync(context, CatalogTypeKeys.Region, query, null, cancellationToken).ConfigureAwait(false);

    async Task<CountryCatalogResponse> IGetCountryCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken)
    {
        var page = await LookupAsync(context, CatalogTypeKeys.Country, query, null, cancellationToken).ConfigureAwait(false);
        var legacy = RegionalCatalog.Countries.Select(c => c with { TopLevelChoiceSortOrder = page.EffectiveOptions.FirstOrDefault(o => o.Key == c.CountryCode)?.TopLevelChoiceSortOrder }).ToList();
        return new CountryCatalogResponse(RegionalCatalog.Version, legacy, page.PolicyRevision, page.EffectiveOptions, page.NextCursor);
    }

    async Task<CatalogOptionsResponse> IGetAdministrativeDivisionCatalogHandler.HandleAsync(RequestContext context, string? countryCode, CatalogLookupQuery query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(countryCode) || countryCode.Length != 2 || !countryCode.All(char.IsAsciiLetterUpper))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "countryCode (ISO 3166-1 alpha-2) is required") { Reason = ErrorReason.Of("COUNTRY_CODE_REQUIRED") };
        }

        return await LookupAsync(context, CatalogTypeKeys.AdministrativeDivision, query, countryCode, cancellationToken).ConfigureAwait(false);
    }

    async Task<TimeZoneCatalogResponse> IGetTimeZoneCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken)
    {
        var page = await LookupAsync(context, CatalogTypeKeys.TimeZone, query, null, cancellationToken).ConfigureAwait(false);
        var legacy = CatalogHandlers.TimeZones(query.OrganizationContext ? page.OrganizationCountryCode : null);
        return legacy with { PolicyRevision = page.PolicyRevision, EffectiveOptions = page.EffectiveOptions, NextCursor = page.NextCursor };
    }

    async Task<LanguageCatalogResponse> IGetLanguageCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken)
    {
        var page = await LookupAsync(context, CatalogTypeKeys.Language, query, null, cancellationToken).ConfigureAwait(false);
        return CatalogHandlers.Languages() with { PolicyRevision = page.PolicyRevision, EffectiveOptions = page.EffectiveOptions, NextCursor = page.NextCursor };
    }

    async Task<DateFormatCatalogResponse> IGetDateFormatCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken)
    {
        var page = await LookupAsync(context, CatalogTypeKeys.DateFormat, query, null, cancellationToken).ConfigureAwait(false);
        return CatalogHandlers.DateFormats() with { PolicyRevision = page.PolicyRevision, EffectiveOptions = page.EffectiveOptions, NextCursor = page.NextCursor };
    }

    async Task<NumberFormatCatalogResponse> IGetNumberFormatCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken)
    {
        var page = await LookupAsync(context, CatalogTypeKeys.NumberFormat, query, null, cancellationToken).ConfigureAwait(false);
        return CatalogHandlers.NumberFormats() with { PolicyRevision = page.PolicyRevision, EffectiveOptions = page.EffectiveOptions, NextCursor = page.NextCursor };
    }

    async Task<CatalogOptionsResponse> IGetListOptionsHandler.HandleAsync(RequestContext context, Guid optionListId, Guid? parentOptionId, CatalogLookupQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);
        var language = ValidateLanguage(query.LanguageCode);
        var heads = parentOptionId is null
            ? new[] { CatalogTypeKeys.ListOption, CatalogHeadKeys.OrganizationDefaults, CatalogHeadKeys.OptionAffinity }
            : [CatalogTypeKeys.ListOption, CatalogHeadKeys.OrganizationDefaults, CatalogHeadKeys.OptionAffinity, CatalogHeadKeys.ListDependency];
        var state = await provider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        state.RequireVerified(heads);
        var list = state.FindList(optionListId) ?? throw new BusinessException("NOT_FOUND", 404, "option list not found");
        var reference = state.Reference!;
        if (!reference.IsLookupVerified(CatalogTypeKeys.ListOption))
        {
            throw CatalogueErrors.IntegrityUnverified(CatalogTypeKeys.ListOption);
        }


        var (defaults, countryId, regionId) = OrganizationContext(state);
        language ??= defaults.DefaultLanguageCode;
        var items = list.TenantId is null
            ? reference.GlobalListItems.Where(i => i.OptionListId == optionListId)
            : state.Rows.OrganizationListItems.Where(i => i.OptionListId == optionListId);
        if (parentOptionId is { } parent)
        {
            var allowed = state.AllowedChildren(parent).ToHashSet();
            items = items.Where(i => allowed.Contains(i.OptionListItemId));
        }

        var listEnabled = state.IsListEnabled(optionListId);
        var defaultItem = state.ListDefaultItemId(optionListId);
        var all = items.ToList();
        bool IsGloballyActive(OptionListItem i) => list.TenantId is not null || (i.IsActive && list.LifecycleStatus == "Active");
        var available = listEnabled ? all.Where(i => IsGloballyActive(i) && !state.IsDisabled(CatalogTypeKeys.ListOption, i.OptionListItemId)).ToList() : [];
        var includeUnavailable = await IncludeUnavailableAsync(context, CatalogTypeKeys.ListOption, query, cancellationToken).ConfigureAwait(false);
        var unavailable = includeUnavailable ? all.Except(available).ToList() : [];
        var affinities = TypeAffinities(state, CatalogTypeKeys.ListOption);
        OrderingCandidate Candidate(OptionListItem i)
        {
            var countries = new HashSet<Guid>(affinities.Countries.GetValueOrDefault(i.OptionListItemId) ?? []);
            var regions = new HashSet<Guid>(affinities.Regions.GetValueOrDefault(i.OptionListItemId) ?? []);
            if (i.CountryId is { } c)
            {
                countries.Add(c);
            }

            if (i.AdministrativeDivisionId is { } d && reference.AdministrativeDivisions.FirstOrDefault(x => x.AdministrativeDivisionId == d) is { } division)
            {
                countries.Add(division.CountryId);
            }

            return new OrderingCandidate(i.OptionListItemId, i.OptionKey, i.OptionSortOrder, countries, regions);
        }

        var byId = all.ToDictionary(i => i.OptionListItemId);
        var ordered = ContextualOrderingResolver.Order(available.Select(Candidate), countryId, regionId)
            .Concat(ContextualOrderingResolver.Order(unavailable.Select(Candidate), countryId, regionId))
            .Select((o, index) => o with { EffectiveSortOrder = index }).ToList();
        CatalogOptionResponse Map(OrderedCandidate o)
        {
            var item = byId[o.Candidate.Id];
            var (label, labelLanguage) = item.CountryId is { } c ? reference.Label(CatalogTypeKeys.Country, c, language, item.OptionDisplayText)
                : item.AdministrativeDivisionId is { } d ? reference.Label(CatalogTypeKeys.AdministrativeDivision, d, language, item.OptionDisplayText)
                : (item.OptionDisplayText, (string?)null);
            var status = available.Contains(item) ? OptionAvailabilityStatuses.Available : OptionAvailabilityStatuses.DisabledByOrganization;
            return new CatalogOptionResponse(item.OptionListItemId, item.OptionKey, label, item.OptionSortOrder, o.ContextPriority, o.ContextReason, o.EffectiveSortOrder,
                defaultItem == item.OptionListItemId, status, labelLanguage);
        }

        var revision = state.HeadRevision(CatalogTypeKeys.ListOption);
        var binding = CatalogCursor.Binding(context.LocalUserId, context.OrganizationId, CatalogTypeKeys.ListOption, revision, optionListId.ToString("N"), parentOptionId?.ToString("N"), language, includeUnavailable ? "1" : "0",
            OrderingRevisions(state, parentOptionId is not null));
        var (page, next) = Page(ordered, query, binding);
        return new CatalogOptionsResponse(CatalogTypeKeys.ListOption, state.CatalogVersion, revision, [.. page.Select(Map)], next,
            defaultItem is { } di && available.Any(i => i.OptionListItemId == di) ? di : null, defaults.DefaultCountryCode, RegionCode(reference, regionId), OptionListId: optionListId);
    }

    /// <summary>The shared lookup of a reference catalogue type.</summary>
    private async Task<CatalogOptionsResponse> LookupAsync(RequestContext context, string type, CatalogLookupQuery query, string? parentKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);
        var language = ValidateLanguage(query.LanguageCode);
        string[] heads = [type, CatalogHeadKeys.OrganizationDefaults, CatalogHeadKeys.OptionAffinity];
        var state = await provider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        state.RequireVerified(heads);
        var reference = state.Reference!;
        if (!reference.IsLookupVerified(type))
        {
            throw CatalogueErrors.IntegrityUnverified(type);
        }

        var (defaults, countryId, regionId) = OrganizationContext(state);
        language ??= defaults.DefaultLanguageCode;
        // BL-LANG-01: a language the platform has not permitted for the organization is not part of its catalogue at all (not even the
        // manager's "unavailable" group); a permitted one awaiting enablement is listed there as AwaitingEnablement.
        var entries = reference.EntriesOf(type).Where(e => parentKey is null || string.Equals(e.ParentKey, parentKey, StringComparison.Ordinal))
            .Where(e => type != CatalogTypeKeys.Language || state.IsLanguagePermitted(e.Key)).ToList();
        var available = entries.Where(e => e.IsGloballyActive && !state.IsDisabled(type, e.EntryId)).ToList();
        var includeUnavailable = await IncludeUnavailableAsync(context, type, query, cancellationToken).ConfigureAwait(false);
        var unavailable = includeUnavailable ? entries.Except(available).ToList() : [];
        var affinities = TypeAffinities(state, type);
        OrderingCandidate Candidate(ReferenceEntry e)
        {
            var countries = new HashSet<Guid>(affinities.Countries.GetValueOrDefault(e.EntryId) ?? []);
            var regions = new HashSet<Guid>(affinities.Regions.GetValueOrDefault(e.EntryId) ?? []);
            switch (type)
            {
                case CatalogTypeKeys.Country:
                    countries.Add(e.EntryId);
                    if (reference.Countries.FirstOrDefault(c => c.CountryId == e.EntryId)?.GeographicRegionId is { } r)
                    {
                        regions.Add(r);
                    }

                    break;
                case CatalogTypeKeys.Region:
                    regions.Add(e.EntryId);
                    break;
                case CatalogTypeKeys.AdministrativeDivision:
                    if (reference.AdministrativeDivisions.FirstOrDefault(d => d.AdministrativeDivisionId == e.EntryId) is { } division)
                    {
                        countries.Add(division.CountryId);
                    }

                    break;
                case CatalogTypeKeys.TimeZone:
                    countries.UnionWith(reference.AffinityCountriesOfZone(e.EntryId));
                    break;
            }

            return new OrderingCandidate(e.EntryId, e.Key, e.DatabaseSortOrder, countries, regions);
        }

        var byId = entries.ToDictionary(e => e.EntryId);
        var ordered = ContextualOrderingResolver.Order(available.Select(Candidate), countryId, regionId)
            .Concat(ContextualOrderingResolver.Order(unavailable.Select(Candidate), countryId, regionId))
            .Select((o, index) => o with { EffectiveSortOrder = index }).ToList();
        var defaultId = DefaultEntryId(reference, type, defaults);
        var referenceInstant = clock.GetUtcNow();
        var availableIds = available.Select(e => e.EntryId).ToHashSet();
        CatalogOptionResponse Map(OrderedCandidate o)
        {
            var e = byId[o.Candidate.Id];
            var (label, labelLanguage) = reference.Label(type, e.EntryId, language, e.Key);
            var status = availableIds.Contains(e.EntryId) ? OptionAvailabilityStatuses.Available
                : type == CatalogTypeKeys.Language && state.IsLanguageAwaitingEnablement(e.Key) ? OptionAvailabilityStatuses.AwaitingEnablement
                : OptionAvailabilityStatuses.DisabledByOrganization;
            var response = new CatalogOptionResponse(e.EntryId, e.Key, label, e.DatabaseSortOrder, o.ContextPriority, o.ContextReason, o.EffectiveSortOrder, e.EntryId == defaultId, status, labelLanguage,
                ParentKey: e.ParentKey, TopLevelChoiceSortOrder: e.TopLevelChoiceSortOrder);
            return type switch
            {
                CatalogTypeKeys.Language when reference.Languages.FirstOrDefault(l => l.SupportedLanguageId == e.EntryId) is { } l => response with { NativeName = l.NativeLanguageName },
                CatalogTypeKeys.DateFormat when reference.DatePresets.FirstOrDefault(p => p.DateFormatPresetId == e.EntryId) is { } p => response with { IntlLocaleTag = p.IntlLocaleTag, MonthStyle = p.DateMonthStyleName, HourCycle = p.DateHourCycleCode },
                CatalogTypeKeys.NumberFormat when reference.NumberPresets.FirstOrDefault(p => p.NumberFormatPresetId == e.EntryId) is { } p => response with { IntlLocaleTag = p.IntlLocaleTag, ExampleText = p.NumberExampleText },
                CatalogTypeKeys.TimeZone => response with { CountryCodes = [.. reference.CountryCodesOfZone(e.EntryId)], UtcOffsetText = OffsetText(e.Key, referenceInstant) },
                CatalogTypeKeys.AdministrativeDivision when reference.AdministrativeDivisions.FirstOrDefault(d => d.AdministrativeDivisionId == e.EntryId) is { } d => response with { DivisionTypeName = d.DivisionTypeName },
                _ => response,
            };
        }

        var revision = state.HeadRevision(type);
        var binding = CatalogCursor.Binding(context.LocalUserId, context.OrganizationId, type, revision, parentKey, language, includeUnavailable ? "1" : "0", query.OrganizationContext ? "1" : "0",
            OrderingRevisions(state, false));
        var (page, next) = Page(ordered, query, binding);
        return new CatalogOptionsResponse(type, state.CatalogVersion, revision, [.. page.Select(Map)], next, defaultId is { } id && availableIds.Contains(id) ? id : null,
            defaults.DefaultCountryCode, RegionCode(reference, regionId), type == CatalogTypeKeys.TimeZone ? referenceInstant : null);
    }

    /// <summary>The revisions of the heads (besides the type's own) the ordering and filtering depend on, for the cursor binding.</summary>
    private static string OrderingRevisions(OrganizationCatalogState state, bool dependent) =>
        string.Join("/", "od", state.HeadRevision(CatalogHeadKeys.OrganizationDefaults).ToString(CultureInfo.InvariantCulture), "oa", state.HeadRevision(CatalogHeadKeys.OptionAffinity).ToString(CultureInfo.InvariantCulture),
            dependent ? "ld" + state.HeadRevision(CatalogHeadKeys.ListDependency).ToString(CultureInfo.InvariantCulture) : "-",
            "le" + (state.LanguageEntitlement?.EntitlementRevision ?? 0).ToString(CultureInfo.InvariantCulture));

    /// <summary>Security review m-2: the disabled group only for a caller holding the type's manage permission (the flag is ignored otherwise).</summary>
    private async Task<bool> IncludeUnavailableAsync(RequestContext context, string type, CatalogLookupQuery query, CancellationToken cancellationToken)
    {
        if (!query.IncludeUnavailable || authority is null)
        {
            return false;
        }

        var action = type == CatalogTypeKeys.Language ? ProtectedAction.ManageOrganizationLocalization : ProtectedAction.ManageOrganizationCatalog;
        try
        {
            var decision = await authority.CheckPermissionAsync(context.ToDelegatedUser(),
                new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), action), cancellationToken).ConfigureAwait(false);
            return decision.Allowed;
        }
        catch (AuthorityClientException)
        {
            return false;
        }
    }

    /// <summary>The organization defaults (system defaults without a settings row), its country id and its region (configured, else the country's region).</summary>
    public static (CatalogDefaults Defaults, Guid? CountryId, Guid? RegionId) OrganizationContext(OrganizationCatalogState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var setting = state.Rows.Setting;
        var defaults = setting is null
            ? new CatalogDefaults(RegionalCatalog.DefaultCountryCode, null, RegionalCatalog.DefaultTimeZoneId, RegionalCatalog.DefaultLanguageCode, RegionalCatalog.DefaultDatePresetKey, RegionalCatalog.DefaultNumberPresetKey)
            : new CatalogDefaults(setting.DefaultCountryCode, setting.DefaultRegionId, setting.DefaultIanaTimeZoneId, setting.DefaultLanguageCode, setting.DefaultDateFormatPresetKey, setting.DefaultNumberFormatPresetKey);
        var country = state.Reference?.FindByKey(CatalogTypeKeys.Country, defaults.DefaultCountryCode);
        var region = defaults.DefaultRegionId ?? state.Reference?.Countries.FirstOrDefault(c => c.CountryId == country?.EntryId)?.GeographicRegionId;
        return (defaults, country?.EntryId, region);
    }

    private static Guid? DefaultEntryId(ReferenceCatalogSnapshot reference, string type, CatalogDefaults defaults) => type switch
    {
        CatalogTypeKeys.Region => defaults.DefaultRegionId,
        CatalogTypeKeys.Country => reference.FindByKey(type, defaults.DefaultCountryCode)?.EntryId,
        CatalogTypeKeys.TimeZone => reference.FindByKey(type, defaults.DefaultIanaTimeZoneId)?.EntryId,
        CatalogTypeKeys.Language => reference.FindByKey(type, defaults.DefaultLanguageCode)?.EntryId,
        CatalogTypeKeys.DateFormat => reference.FindByKey(type, defaults.DefaultDateFormatPresetKey)?.EntryId,
        CatalogTypeKeys.NumberFormat => reference.FindByKey(type, defaults.DefaultNumberFormatPresetKey)?.EntryId,
        _ => null,
    };

    /// <summary>Global affinities plus the organization's verified overrides of one type (entry id → countries / regions).</summary>
    private static (Dictionary<Guid, List<Guid>> Countries, Dictionary<Guid, List<Guid>> Regions) TypeAffinities(OrganizationCatalogState state, string type)
    {
        var countries = new Dictionary<Guid, List<Guid>>();
        var regions = new Dictionary<Guid, List<Guid>>();
        foreach (var a in (state.Reference?.GlobalAffinities ?? []).Concat(state.Rows.Affinities).Where(a => a.CatalogTypeKey == type))
        {
            if (CatalogTypedReferences.Read(a) is not { } reference)
            {
                continue;
            }

            if (a.AffinityCountryId is { } c)
            {
                (countries.TryGetValue(reference.EntryId, out var list) ? list : countries[reference.EntryId] = []).Add(c);
            }

            if (a.AffinityGeographicRegionId is { } r)
            {
                (regions.TryGetValue(reference.EntryId, out var list) ? list : regions[reference.EntryId] = []).Add(r);
            }
        }

        return (countries, regions);
    }

    private static string? RegionCode(ReferenceCatalogSnapshot reference, Guid? regionId) => regionId is { } id ? reference.Find(CatalogTypeKeys.Region, id)?.Key : null;

    private static (List<OrderedCandidate> Page, string? Next) Page(List<OrderedCandidate> ordered, CatalogLookupQuery query, string binding)
    {
        var size = CatalogCursor.PageSize(query.PageSize);
        var offset = CatalogCursor.Decode(query.Cursor, binding);
        var page = ordered.Skip(offset).Take(size).ToList();
        return (page, offset + size < ordered.Count ? CatalogCursor.Encode(offset + size, binding) : null);
    }

    /// <summary>The label language: one of the ten form languages (or a regional variant of one), else 422; null = the organization's default.</summary>
    public static string? ValidateLanguage(string? languageCode)
    {
        if (languageCode is null)
        {
            return null;
        }

        var primary = languageCode.Split('-')[0];
        return languageCode.Length <= 16 && (RegionalCatalog.IsLanguage(languageCode) || RegionalCatalog.IsLanguage(primary) || languageCode == "zh-Hans")
            ? languageCode
            : throw new BusinessException("INVALID_LANGUAGE", 422, "languageCode is not a supported language");
    }

    /// <summary>The display-only UTC offset of a zone at the reference instant (null when the platform does not know the zone).</summary>
    public static string? OffsetText(string ianaTimeZoneId, DateTimeOffset instant)
    {
        try
        {
            var offset = TimeZoneInfo.FindSystemTimeZoneById(ianaTimeZoneId).GetUtcOffset(instant);
            var sign = offset < TimeSpan.Zero ? "−" : "+";
            var absolute = offset.Duration();
            return "UTC" + sign + absolute.Hours.ToString("00", CultureInfo.InvariantCulture) + ":" + absolute.Minutes.ToString("00", CultureInfo.InvariantCulture);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }
}

/// <summary>An organization's defaults as the catalogue handlers use them.</summary>
public sealed record CatalogDefaults(string DefaultCountryCode, Guid? DefaultRegionId, string DefaultIanaTimeZoneId, string DefaultLanguageCode, string DefaultDateFormatPresetKey, string DefaultNumberFormatPresetKey);
