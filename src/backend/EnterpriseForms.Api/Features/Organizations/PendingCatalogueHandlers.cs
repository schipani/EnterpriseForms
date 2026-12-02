using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Organizations;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.UserPreferences;
using EnterpriseForms.Contracts.Features;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EnterpriseForms.Api.Features.Organizations;

/// <summary>
/// TEMPORARY (Phase C14b lane WP-A1; to be DELETED by lane L-BE-CAT together with its one registration line in <c>Program.cs</c>). This is
/// NOT an implementation of C14b and must never be presented as one. It only lets the C14b HTTP surface exist early:
/// <list type="bullet">
/// <item>the five pre-C14b lookups (<c>/catalog/countries</c>, <c>time-zones</c>, <c>languages</c>, <c>date-formats</c>, <c>number-formats</c>)
/// keep their exact pre-C14b behaviour (the C8 M3 code catalogue, no organization policy, no <c>EffectiveOptions</c>, no head verification), so
/// existing pages keep working;</item>
/// <item>every new C14b use case answers 501 <c>CATALOG_FEATURE_NOT_IMPLEMENTED</c>.</item>
/// </list>
/// Registered with TryAdd: a real implementation registered earlier wins.
/// </summary>
public static class PendingCatalogueHandlers
{
    public static IServiceCollection AddPendingCatalogueHandlers(this IServiceCollection services)
    {
        services.TryAddSingleton<IGetCountryCatalogHandler, LegacyCatalogBridge>();
        services.TryAddSingleton<IGetTimeZoneCatalogHandler, LegacyCatalogBridge>();
        services.TryAddSingleton<IGetLanguageCatalogHandler, LegacyCatalogBridge>();
        services.TryAddSingleton<IGetDateFormatCatalogHandler, LegacyCatalogBridge>();
        services.TryAddSingleton<IGetNumberFormatCatalogHandler, LegacyCatalogBridge>();
        services.TryAddSingleton<IGetRegionCatalogHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IGetAdministrativeDivisionCatalogHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IGetListOptionsHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IGetCatalogOptionPoliciesHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IUpdateCatalogOptionPoliciesHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IBulkUpdateCatalogOptionPoliciesHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IGetListDependenciesHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IUpdateListDependenciesHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IGetOptionAffinitiesHandler, NotImplementedCatalogueHandlers>();
        services.TryAddSingleton<IUpdateOptionAffinitiesHandler, NotImplementedCatalogueHandlers>();
        return services;
    }

    /// <summary>The pre-C14b behaviour of the five legacy lookups, unchanged (no organization policy applied).</summary>
    private sealed class LegacyCatalogBridge(RegionalSettingsHandlers settings) :
        IGetCountryCatalogHandler, IGetTimeZoneCatalogHandler, IGetLanguageCatalogHandler, IGetDateFormatCatalogHandler, IGetNumberFormatCatalogHandler
    {
        Task<CountryCatalogResponse> IGetCountryCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(CatalogHandlers.Countries());

        async Task<TimeZoneCatalogResponse> IGetTimeZoneCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(query);
            string? country = null;
            if (query.OrganizationContext)
            {
                country = (await settings.GetAsync(context, cancellationToken).ConfigureAwait(false)).DefaultCountryCode;
            }

            return CatalogHandlers.TimeZones(country);
        }

        Task<LanguageCatalogResponse> IGetLanguageCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(CatalogHandlers.Languages());

        Task<DateFormatCatalogResponse> IGetDateFormatCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(CatalogHandlers.DateFormats());

        Task<NumberFormatCatalogResponse> IGetNumberFormatCatalogHandler.HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(CatalogHandlers.NumberFormats());
    }

    /// <summary>Every new C14b use case: 501 until lane L-BE-CAT registers its implementation.</summary>
    private sealed class NotImplementedCatalogueHandlers :
        IGetRegionCatalogHandler, IGetAdministrativeDivisionCatalogHandler, IGetListOptionsHandler,
        IGetCatalogOptionPoliciesHandler, IUpdateCatalogOptionPoliciesHandler, IBulkUpdateCatalogOptionPoliciesHandler,
        IGetListDependenciesHandler, IUpdateListDependenciesHandler, IGetOptionAffinitiesHandler, IUpdateOptionAffinitiesHandler
    {
        private static BusinessException Pending() => new("CATALOG_FEATURE_NOT_IMPLEMENTED", 501, "this organization catalogue operation is not implemented yet");

        public Task<CatalogOptionsResponse> HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken) => throw Pending();

        public Task<CatalogOptionsResponse> HandleAsync(RequestContext context, string? countryCode, CatalogLookupQuery query, CancellationToken cancellationToken) => throw Pending();

        public Task<CatalogOptionsResponse> HandleAsync(RequestContext context, Guid optionListId, Guid? parentOptionId, CatalogLookupQuery query, CancellationToken cancellationToken) => throw Pending();

        public Task<CatalogOptionPoliciesResponse> HandleAsync(RequestContext context, string catalogTypeKey, CatalogPolicyQuery query, CancellationToken cancellationToken) => throw Pending();

        public Task<CatalogPolicyUpdateResponse> HandleAsync(RequestContext context, string catalogTypeKey, UpdateCatalogOptionPoliciesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken) => throw Pending();

        public Task<CatalogPolicyUpdateResponse> HandleAsync(RequestContext context, CatalogPolicyBulkUpdateRequest request, string idempotencyKey, CancellationToken cancellationToken) => throw Pending();

        public Task<ListDependenciesResponse> HandleAsync(RequestContext context, ListDependencyQuery query, CancellationToken cancellationToken) => throw Pending();

        public Task<ListDependenciesResponse> HandleAsync(RequestContext context, UpdateListDependenciesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken) => throw Pending();

        public Task<OptionAffinitiesResponse> HandleAsync(RequestContext context, OptionAffinityQuery query, CancellationToken cancellationToken) => throw Pending();

        public Task<OptionAffinitiesResponse> HandleAsync(RequestContext context, UpdateOptionAffinitiesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken) => throw Pending();
    }
}
