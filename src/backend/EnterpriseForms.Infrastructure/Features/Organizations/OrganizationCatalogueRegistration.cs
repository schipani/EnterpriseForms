using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Lookups;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using Microsoft.Extensions.DependencyInjection;

namespace EnterpriseForms.Infrastructure.Features.Organizations;

/// <summary>
/// Phase C14b: composition of the Organizations catalogue feature (registered for the Api and the Worker through
/// <c>AddBusinessInfrastructure</c>): the business adapter, the verified reference snapshot, the organization state / effective availability
/// provider (the one consumed by every write path), the command executor and recovery service, and the use-case handlers behind the
/// <c>Application/Features/Organizations/Catalogues/Abstractions</c> interfaces.
/// </summary>
public static class OrganizationCatalogueRegistration
{
    public static IServiceCollection AddOrganizationCatalogues(this IServiceCollection services)
    {
        services.AddSingleton<IOrganizationCatalogueStore, OrganizationCatalogueStore>();
        services.AddSingleton<IReferenceCatalogSnapshotProvider, ReferenceCatalogSnapshotProvider>();
        services.AddSingleton<IGlobalListCatalogue, GlobalListCatalogue>();
        services.AddSingleton<OrganizationCatalogStateProvider>();
        services.AddSingleton<IOrganizationCatalogAvailabilityProvider>(sp => sp.GetRequiredService<OrganizationCatalogStateProvider>());
        services.AddSingleton<CatalogueCommandExecutor>();
        services.AddSingleton<FormReadability>();
        services.AddSingleton<CatalogueRecoveryService>();
        services.AddSingleton<ExportTimeZoneGuard>();

        services.AddSingleton<CatalogueLookupHandlers>();
        services.AddSingleton<IGetRegionCatalogHandler>(sp => sp.GetRequiredService<CatalogueLookupHandlers>());
        services.AddSingleton<IGetCountryCatalogHandler>(sp => sp.GetRequiredService<CatalogueLookupHandlers>());
        services.AddSingleton<IGetAdministrativeDivisionCatalogHandler>(sp => sp.GetRequiredService<CatalogueLookupHandlers>());
        services.AddSingleton<IGetTimeZoneCatalogHandler>(sp => sp.GetRequiredService<CatalogueLookupHandlers>());
        services.AddSingleton<IGetLanguageCatalogHandler>(sp => sp.GetRequiredService<CatalogueLookupHandlers>());
        services.AddSingleton<IGetDateFormatCatalogHandler>(sp => sp.GetRequiredService<CatalogueLookupHandlers>());
        services.AddSingleton<IGetNumberFormatCatalogHandler>(sp => sp.GetRequiredService<CatalogueLookupHandlers>());
        services.AddSingleton<IGetListOptionsHandler>(sp => sp.GetRequiredService<CatalogueLookupHandlers>());

        services.AddSingleton<CataloguePolicyHandlers>();
        services.AddSingleton<IGetCatalogOptionPoliciesHandler>(sp => sp.GetRequiredService<CataloguePolicyHandlers>());
        services.AddSingleton<IUpdateCatalogOptionPoliciesHandler>(sp => sp.GetRequiredService<CataloguePolicyHandlers>());
        services.AddSingleton<IBulkUpdateCatalogOptionPoliciesHandler>(sp => sp.GetRequiredService<CataloguePolicyHandlers>());

        services.AddSingleton<ListConfigurationHandlers>();
        services.AddSingleton<IGetCatalogListsHandler>(sp => sp.GetRequiredService<ListConfigurationHandlers>());
        services.AddSingleton<IUpdateListConfigurationHandler>(sp => sp.GetRequiredService<ListConfigurationHandlers>());

        services.AddSingleton<ListDependencyAndAffinityHandlers>();
        services.AddSingleton<IGetListDependenciesHandler>(sp => sp.GetRequiredService<ListDependencyAndAffinityHandlers>());
        services.AddSingleton<IUpdateListDependenciesHandler>(sp => sp.GetRequiredService<ListDependencyAndAffinityHandlers>());
        services.AddSingleton<IGetOptionAffinitiesHandler>(sp => sp.GetRequiredService<ListDependencyAndAffinityHandlers>());
        services.AddSingleton<IUpdateOptionAffinitiesHandler>(sp => sp.GetRequiredService<ListDependencyAndAffinityHandlers>());
        return services;
    }
}
