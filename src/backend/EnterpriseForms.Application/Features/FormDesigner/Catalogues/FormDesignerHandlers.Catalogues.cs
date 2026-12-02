using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;

namespace EnterpriseForms.Application.Features.FormDesigner;

/// <summary>
/// Phase C14b (WP-0 §3.3, §3.4, §3.6, §3.9, §3.10): the designer's organization-catalogue glue — effective availability for the
/// business-only checks, global lists from the verified reference snapshot (copy-on-bind reads the snapshot, never the live rows), and the
/// seeded names copied into a draft's option translations when a field bound to a global list is first placed.
/// </summary>
public sealed partial class FormDesignerHandlers
{
    /// <summary>The organization's effective availability (designer deactivation only when no source is configured: unit fixtures).</summary>
    private Task<OptionAvailability> CatalogueAvailabilityAsync(RequestContext context, CancellationToken cancellationToken) =>
        availabilitySource is null ? Task.FromResult(OptionAvailability.DesignerOnly) : availabilitySource.GetAsync(context, cancellationToken);

    /// <summary>
    /// §3.6 "Form publication" (business-only check, m-2): defaults effectively available, required dropdowns with an available option and
    /// valid relational dependencies, against the organization's current availability (the snapshot freezes labels, never policy).
    /// </summary>
    private async Task ValidateCatalogueAvailabilityForPublicationAsync(Common.Persistence.IBusinessScope scope, RequestContext context, Guid formDefinitionId, FormLayout layout, CancellationToken cancellationToken)
    {
        var fields = (await scope.GetFieldDefinitionsAsync(formDefinitionId, cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.FieldDefinitionId);
        var optionsByField = (await scope.GetFieldOptionsAsync(formDefinitionId, cancellationToken).ConfigureAwait(false)).GroupBy(o => o.FieldDefinitionId).ToDictionary(g => g.Key, g => g.ToList());
        var availability = await CatalogueAvailabilityAsync(context, cancellationToken).ConfigureAwait(false);
        Catalogues.FormDesignerCatalogueRules.ValidateForPublication(layout, fields, optionsByField, availability, availability.HasDependencyMap);
    }

    /// <summary>
    /// A global list and its items from the verified reference snapshot, or null when <paramref name="optionListId"/> is not a global list.
    /// An unverified snapshot of the list tables fails closed (<c>CATALOG_INTEGRITY_UNVERIFIED</c>).
    /// </summary>
    private async Task<(OptionList List, List<OptionListItem> Items, ReferenceCatalogSnapshot Snapshot)?> GlobalListAsync(Guid optionListId, CancellationToken cancellationToken)
    {
        if (referenceCatalog is null)
        {
            return null;
        }

        var snapshot = await referenceCatalog.GetAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot is null || !snapshot.GlobalListsById.TryGetValue(optionListId, out var list))
        {
            return snapshot is null && ReferenceCatalogSeed.GlobalLists.Any(l => l.OptionListId == optionListId)
                ? throw new BusinessException(CatalogPolicyCodes.IntegrityUnverified, 503, "the built-in lists could not be verified; nothing was changed")
                : null;
        }

        if (snapshot.UnverifiedTables.Contains(ReferenceCatalogDigests.OptionListsTable) || snapshot.UnverifiedTables.Contains(ReferenceCatalogDigests.OptionListItemsTable))
        {
            throw new BusinessException(CatalogPolicyCodes.IntegrityUnverified, 503, "the built-in lists could not be verified; nothing was changed");
        }

        var items = snapshot.GlobalListItems.Where(i => i.OptionListId == optionListId).OrderBy(i => i.OptionSortOrder).ThenBy(i => i.OptionKey, StringComparer.Ordinal).ToList();
        return (list, items, snapshot);
    }

    /// <summary>
    /// §3.4 copy-on-bind of names: when an element of a dropdown bound to a global list appears in the draft for the first time, the seeded names
    /// of its options in the form languages other than the source language (for example the official French names) are copied into the draft's
    /// <c>optionTranslations</c> where the element has none for that option and language; the designer may edit or remove them afterwards
    /// (they are never added again for an element already in the draft). Organization-disabled languages are not copied (M9).
    /// </summary>
    private async Task<FormLayout> SeedGlobalListTranslationsAsync(FormLayout before, FormLayout after, Dictionary<Guid, FieldDefinition> fields, Dictionary<Guid, List<FieldOption>> optionsByField, OptionAvailability availability, CancellationToken cancellationToken)
    {
        var previouslyPlaced = before.Elements.Where(e => e.FieldDefinitionId is not null).Select(e => e.FieldDefinitionId!.Value).ToHashSet();
        var candidates = after.Elements.Where(e => e.Kind == LayoutElementKinds.Field && e.FieldDefinitionId is { } id && !previouslyPlaced.Contains(id)
            && fields.TryGetValue(id, out var f) && f.OptionListId is { } listId && ReferenceCatalogSeed.GlobalLists.Any(l => l.OptionListId == listId)).ToList();
        if (candidates.Count == 0 || referenceCatalog is null)
        {
            return after;
        }

        var snapshot = await referenceCatalog.GetAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot is null || snapshot.UnverifiedTables.Contains(ReferenceCatalogDigests.ReferenceCatalogNamesTable) || snapshot.UnverifiedTables.Contains(ReferenceCatalogDigests.OptionListItemsTable))
        {
            return after; // names are presentation; an unverified snapshot copies nothing (the designer can translate by hand)
        }

        var languages = FormLanguages.All.Where(l => !string.Equals(l, after.EffectiveSourceLanguage, StringComparison.Ordinal) && availability.IsLanguageEnabled(l)).ToList();
        var seeded = new Dictionary<Guid, IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, LayoutText>>>();
        foreach (var element in candidates)
        {
            var fieldId = element.FieldDefinitionId!.Value;
            var map = (element.OptionTranslations ?? new Dictionary<Guid, IReadOnlyDictionary<string, LayoutText>>()).ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var option in optionsByField.GetValueOrDefault(fieldId) ?? [])
            {
                if (option.OptionListItemId is not { } itemId || !snapshot.GlobalListItemsById.TryGetValue(itemId, out var item))
                {
                    continue;
                }

                var (type, entryId) = item.CountryId is { } country ? (CatalogTypeKeys.Country, country) : item.AdministrativeDivisionId is { } division ? (CatalogTypeKeys.AdministrativeDivision, division) : (null, Guid.Empty);
                if (type is null)
                {
                    continue;
                }

                var texts = map.TryGetValue(option.FieldOptionId, out var existing) ? existing.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal) : new Dictionary<string, LayoutText>(StringComparer.Ordinal);
                foreach (var language in languages.Where(l => !texts.ContainsKey(l)))
                {
                    var (label, labelLanguage) = snapshot.Label(type, entryId, language, item.OptionKey);
                    if (string.Equals(labelLanguage, language, StringComparison.Ordinal))
                    {
                        texts[language] = new LayoutText(FormLayoutCodec.Nfc(label));
                    }
                }

                if (texts.Count > 0)
                {
                    map[option.FieldOptionId] = texts;
                }
            }

            seeded[fieldId] = map;
        }

        return after with
        {
            Sections = after.Sections.Select(s => s with
            {
                Elements = s.Elements.Select(e => e.FieldDefinitionId is { } id && seeded.TryGetValue(id, out var translations) && translations.Count > 0 ? e with { OptionTranslations = translations } : e).ToList(),
            }).ToList(),
        };
    }
}
