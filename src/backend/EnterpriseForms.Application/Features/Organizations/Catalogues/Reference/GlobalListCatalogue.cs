using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;

/// <summary>Phase C14b: <see cref="IGlobalListCatalogue"/> over the verified reference snapshot (ADR-ARCH-001: the feature's public port).</summary>
public sealed class GlobalListCatalogue(IReferenceCatalogSnapshotProvider provider) : IGlobalListCatalogue
{
    public async Task<IReadOnlyList<GlobalCatalogueList>?> GetVerifiedListsAsync(CancellationToken cancellationToken)
    {
        var snapshot = await provider.GetAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot is null || !ListsVerified(snapshot))
        {
            return null;
        }

        return [.. snapshot.GlobalLists.Where(l => l.LifecycleStatus == "Active").OrderBy(l => l.OptionListName, StringComparer.Ordinal)
            .Select(l => new GlobalCatalogueList(l, Items(snapshot, l.OptionListId)))];
    }

    public async Task<GlobalCatalogueList?> FindVerifiedListAsync(Guid optionListId, CancellationToken cancellationToken)
    {
        var snapshot = await provider.GetAsync(cancellationToken).ConfigureAwait(false);
        var seeded = ReferenceCatalogSeed.GlobalLists.Any(l => l.OptionListId == optionListId);
        if (snapshot is null || (seeded && !ListsVerified(snapshot)))
        {
            return seeded ? throw Unverified() : null;
        }

        return snapshot.GlobalListsById.TryGetValue(optionListId, out var list) ? new GlobalCatalogueList(list, Items(snapshot, optionListId)) : null;
    }

    public async Task<IReadOnlyDictionary<(Guid OptionListItemId, string LanguageCode), string>?> GetItemNamesAsync(IReadOnlyCollection<Guid> optionListItemIds, IReadOnlyCollection<string> languageCodes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(optionListItemIds);
        ArgumentNullException.ThrowIfNull(languageCodes);
        var snapshot = await provider.GetAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot is null || snapshot.UnverifiedTables.Contains(ReferenceCatalogDigests.ReferenceCatalogNamesTable) || snapshot.UnverifiedTables.Contains(ReferenceCatalogDigests.OptionListItemsTable))
        {
            return null;
        }

        var names = new Dictionary<(Guid, string), string>();
        foreach (var itemId in optionListItemIds.Distinct())
        {
            if (!snapshot.GlobalListItemsById.TryGetValue(itemId, out var item))
            {
                continue;
            }

            var (type, entryId) = item.CountryId is { } country ? (CatalogTypeKeys.Country, country) : item.AdministrativeDivisionId is { } division ? (CatalogTypeKeys.AdministrativeDivision, division) : (null, Guid.Empty);
            if (type is null)
            {
                continue;
            }

            foreach (var language in languageCodes)
            {
                var (label, labelLanguage) = snapshot.Label(type, entryId, language, item.OptionKey);
                if (string.Equals(labelLanguage, language, StringComparison.Ordinal))
                {
                    names[(itemId, language)] = label;
                }
            }
        }

        return names;
    }

    private static bool ListsVerified(ReferenceCatalogSnapshot snapshot) =>
        !snapshot.UnverifiedTables.Contains(ReferenceCatalogDigests.OptionListsTable) && !snapshot.UnverifiedTables.Contains(ReferenceCatalogDigests.OptionListItemsTable);

    private static List<Domain.Features.FormDefinitions.OptionListItem> Items(ReferenceCatalogSnapshot snapshot, Guid optionListId) =>
        [.. snapshot.GlobalListItems.Where(i => i.OptionListId == optionListId).OrderBy(i => i.OptionSortOrder).ThenBy(i => i.OptionKey, StringComparer.Ordinal)];

    private static BusinessException Unverified() =>
        new(Abstractions.OrganizationCatalogErrorCodes.CatalogIntegrityUnverified, 503, "the built-in lists could not be verified; nothing was changed");
}
