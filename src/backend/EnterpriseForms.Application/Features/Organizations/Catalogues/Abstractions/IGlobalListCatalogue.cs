using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;

// Phase C14b (ADR-ARCH-001; AI backend review minor 3, M-5): the public surface through which other features (FormDesigner) read the built-in
// global lists. Everything served here comes from the VERIFIED reference snapshot (build-compiled reference-catalog/v1 digests); no consumer
// reads the live global rows, and none depends on the Organizations feature's Reference/State internals.

/// <summary>A built-in global list and its items, both from the verified reference snapshot.</summary>
public sealed record GlobalCatalogueList(OptionList List, IReadOnlyList<OptionListItem> Items);

/// <summary>The verified built-in global lists (Organizations feature public port).</summary>
public interface IGlobalListCatalogue
{
    /// <summary>Every active global list with its items, or null when the list tables did not verify (callers then list none).</summary>
    Task<IReadOnlyList<GlobalCatalogueList>?> GetVerifiedListsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The global list <paramref name="optionListId"/> with its items in database order, or null when it is not a global list. A seeded global
    /// list whose tables did not verify fails closed (503 <c>CATALOG_INTEGRITY_UNVERIFIED</c>).
    /// </summary>
    Task<GlobalCatalogueList?> FindVerifiedListAsync(Guid optionListId, CancellationToken cancellationToken);

    /// <summary>
    /// The seeded names (country and administrative-division items) of the given global list items in exactly the given languages (no
    /// fallback), or null when the names or items did not verify (presentation only: callers then copy nothing).
    /// </summary>
    Task<IReadOnlyDictionary<(Guid OptionListItemId, string LanguageCode), string>?> GetItemNamesAsync(IReadOnlyCollection<Guid> optionListItemIds, IReadOnlyCollection<string> languageCodes, CancellationToken cancellationToken);
}
