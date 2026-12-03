using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.FormDesigner.Catalogues;

/// <summary>
/// Phase C14b (WP-0 §3.4, §3.6, §3.9, §3.10; M9, m10, m11, m-2): the designer-side organization catalogue rules. Every rule here is a
/// business-only check: it refuses with <c>CATALOG_POLICY_PENDING</c> while a head it validates against is Committed but not Finalized and
/// fails closed with <c>CATALOG_INTEGRITY_UNVERIFIED</c> when a head is unverified (the residual race between the check and the business
/// commit is documented in WP-0 §3.6). Nothing here changes a stored value or a published version.
/// </summary>
public static class FormDesignerCatalogueRules
{
    /// <summary>The <c>ChangeType</c> of a comparison entry that only carries current-availability annotations (the element itself is unchanged).</summary>
    public const string AnnotatedChangeType = "Annotated";

    /// <summary>
    /// m11: a list the organization disabled cannot be newly bound to a field (<c>LIST_DISABLED_BY_ORGANIZATION</c>); existing bindings and
    /// explicit syncs are unaffected.
    /// </summary>
    public static void RequireListBindable(Guid optionListId, OptionAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(availability);
        availability.RequireSettled(CatalogHeadKeys.OrganizationDefaults);
        if (!availability.IsListEnabled(optionListId))
        {
            throw new BusinessException("LIST_DISABLED_BY_ORGANIZATION", 422, "your organization has disabled this list; it cannot be newly used in a form");
        }
    }

    /// <summary>
    /// M9: adding or editing a translation in an organization-disabled language is refused on every designer save; translations that already
    /// exist in that language are retained unchanged (they never block a save, and removing one is allowed); a source language cannot be SET
    /// to a disabled language (a form whose source language is already disabled keeps it). <paramref name="before"/> is the stored state
    /// (null for a new form or draft).
    /// </summary>
    public static void RequireTranslationLanguages(IReadOnlyDictionary<(string Path, string Language), string> before, IReadOnlyDictionary<(string Path, string Language), string> after,
        string? sourceLanguageBefore, string? sourceLanguageAfter, OptionAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(availability);
        var touched = after.Where(kv => !before.TryGetValue(kv.Key, out var old) || !string.Equals(old, kv.Value, StringComparison.Ordinal)).Select(kv => kv.Key.Language).ToHashSet(StringComparer.Ordinal);
        var sourceSet = sourceLanguageAfter is not null && !string.Equals(sourceLanguageAfter, sourceLanguageBefore, StringComparison.Ordinal);
        if (touched.Count == 0 && !sourceSet)
        {
            return;
        }

        availability.RequireSettled(CatalogTypeKeys.Language);
        if ((sourceSet && !availability.IsLanguageEnabled(sourceLanguageAfter!)) || touched.Any(language => !availability.IsLanguageEnabled(language)))
        {
            throw new BusinessException("LANGUAGE_DISABLED_BY_ORGANIZATION", 422, "your organization has disabled this language; translations in it are kept but cannot be added or changed");
        }
    }

    /// <summary>Every translated text of a layout, keyed by (stable text path, language): title, sections, element texts, option labels.</summary>
    public static Dictionary<(string Path, string Language), string> TranslationTexts(FormLayout? layout)
    {
        var texts = new Dictionary<(string, string), string>();
        if (layout is null)
        {
            return texts;
        }

        void Add(string path, IReadOnlyDictionary<string, LayoutText>? map)
        {
            foreach (var (language, text) in map ?? new Dictionary<string, LayoutText>())
            {
                texts[(path, language)] = text.Text;
            }
        }

        Add("form|title", layout.TitleTranslations);
        foreach (var section in layout.Sections)
        {
            foreach (var (language, translation) in section.Translations ?? new Dictionary<string, SectionTranslation>())
            {
                AddText("section|" + section.SectionKey + "|title", language, translation.Title);
                AddText("section|" + section.SectionKey + "|description", language, translation.Description);
            }

            foreach (var element in section.Elements)
            {
                var id = (element.FieldDefinitionId ?? element.FormRelationshipDefinitionId)?.ToString("D") ?? section.SectionKey;
                foreach (var (language, translation) in element.Translations ?? new Dictionary<string, ElementTranslation>())
                {
                    AddText("element|" + id + "|label", language, translation.Label);
                    AddText("element|" + id + "|helpText", language, translation.HelpText);
                    AddText("element|" + id + "|placeholder", language, translation.Placeholder);
                }

                foreach (var (optionId, map) in element.OptionTranslations ?? new Dictionary<Guid, IReadOnlyDictionary<string, LayoutText>>())
                {
                    Add("option|" + id + "|" + optionId.ToString("D"), map);
                }

                foreach (var option in element.Options ?? [])
                {
                    Add("option|" + id + "|" + option.FieldOptionId.ToString("D"), option.Translations);
                }
            }
        }

        return texts;

        void AddText(string path, string language, LayoutText? text)
        {
            if (text is not null)
            {
                texts[(path, language)] = text.Text;
            }
        }
    }

    /// <summary>
    /// Publication (§3.6 "Form publication"): every default option must be effectively available (<c>DEFAULT_OPTION_INACTIVE</c>, with the
    /// cause), a required dropdown must keep at least one effectively available option (<c>REQUIRED_WITHOUT_ACTIVE_OPTION</c>), and every
    /// relational <c>optionDependency</c> must be valid (<see cref="ValidateOptionDependencies"/>). The snapshot freezes labels, never policy.
    /// </summary>
    public static void ValidateForPublication(FormLayout layout, IReadOnlyDictionary<Guid, FieldDefinition> fields, IReadOnlyDictionary<Guid, List<FieldOption>> optionsByField, OptionAvailability availability, Func<Guid, Guid, bool> hasDependencyMap)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(optionsByField);
        ArgumentNullException.ThrowIfNull(availability);
        var dropdowns = layout.Elements.Where(e => e.Kind == LayoutElementKinds.Field && e.FieldDefinitionId is { } id && fields.TryGetValue(id, out var f) && f.FieldDataType == FieldDataTypes.Option).ToList();
        if (dropdowns.Count == 0)
        {
            return;
        }

        var dependent = layout.Elements.Any(e => e.OptionDependency is not null);
        availability.RequireSettled(dependent ? [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption, CatalogHeadKeys.ListDependency] : [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption]);
        foreach (var element in dropdowns)
        {
            var field = fields[element.FieldDefinitionId!.Value];
            var options = optionsByField.GetValueOrDefault(field.FieldDefinitionId) ?? [];
            foreach (var key in element.DefaultOptionKeys ?? [])
            {
                if (options.FirstOrDefault(o => o.OptionKey == key) is { } option && availability.StatusOf(option) is var status && status != CatalogAvailabilityStatus.Available)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, $"'{field.FieldKey}': the default '{key}' is not available ({OptionUnavailableCauseCodes.Of(status)}); choose an available option")
                    {
                        Reason = ErrorReason.Of("DEFAULT_OPTION_INACTIVE").Key("fieldKey", field.FieldKey).Key("optionKey", key).Code("cause", OptionUnavailableCauseCodes.Of(status)),
                    };
                }
            }

            if (element.Validation.Required && !options.Any(availability.IsSelectable))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, $"'{field.FieldKey}' is required but has no available option to choose") { Reason = ErrorReason.Of("REQUIRED_WITHOUT_ACTIVE_OPTION").Key("fieldKey", field.FieldKey) };
            }
        }

        if (dependent)
        {
            ValidateOptionDependencies(layout, fields, hasDependencyMap);
        }
    }

    /// <summary>
    /// §3.4 publish validation of relational dependent selectors (OD-C14b-3 A, m10): the child is a list-bound dropdown; its parent is another
    /// placed, single-select, list-bound dropdown of a different list; the effective dependencies map the parent's list to the child's; the
    /// parent is at the top level or in the same repeating section as the child (a child in a descendant entry of the parent's group); and the
    /// dependencies form no cycle. Every other placement is refused (<c>LAYOUT_INVALID</c>, <c>OPTION_DEPENDENCY_INVALID</c>).
    /// </summary>
    public static void ValidateOptionDependencies(FormLayout layout, IReadOnlyDictionary<Guid, FieldDefinition> fields, Func<Guid, Guid, bool> hasDependencyMap)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(hasDependencyMap);
        var placed = layout.Elements.Where(e => e.Kind == LayoutElementKinds.Field && e.FieldDefinitionId is not null).GroupBy(e => e.FieldDefinitionId!.Value).ToDictionary(g => g.Key, g => g.First());
        var parentOf = new Dictionary<Guid, Guid>();
        foreach (var (childId, element) in placed.Where(p => p.Value.OptionDependency is not null))
        {
            var parentId = element.OptionDependency!.ParentFieldDefinitionId;
            if (!fields.TryGetValue(childId, out var child) || !fields.TryGetValue(parentId, out var parent) || !placed.ContainsKey(parentId)
                || child.FieldDataType != FieldDataTypes.Option || parent.FieldDataType != FieldDataTypes.Option || parent.OptionSelectionMode != OptionSelectionModes.Single
                || child.OptionListId is not { } childList || parent.OptionListId is not { } parentList || childList == parentList
                || (parent.GroupDefinitionId is not null && parent.GroupDefinitionId != child.GroupDefinitionId)
                || !hasDependencyMap(parentList, childList))
            {
                throw Invalid(child?.FieldKey);
            }

            parentOf[childId] = parentId;
        }

        foreach (var start in parentOf.Keys)
        {
            var seen = new HashSet<Guid> { start };
            for (var node = start; parentOf.TryGetValue(node, out var next); node = next)
            {
                if (!seen.Add(next))
                {
                    throw Invalid(fields[start].FieldKey);
                }
            }
        }
    }

    /// <summary>
    /// D9-9b (WP-0 §3.9): current-availability annotations of the options of the compared versions that the organization disables now. The
    /// comparison is design metadata (callers hold <c>design</c> on the form). Annotations are added to the element's existing change, or as
    /// an <see cref="AnnotatedChangeType"/> entry for an unchanged element; counts are unchanged. Unreadable (unverified) availability adds
    /// nothing. Published snapshots are not changed.
    /// </summary>
    public static LayoutComparisonResponse Annotate(LayoutComparisonResponse comparison, IEnumerable<FormLayout?> layouts, IReadOnlyDictionary<Guid, FieldOption> currentOptions, OptionAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(layouts);
        ArgumentNullException.ThrowIfNull(currentOptions);
        ArgumentNullException.ThrowIfNull(availability);
        var disabled = DisabledOptions(layouts, currentOptions, availability);
        if (disabled.Count == 0)
        {
            return comparison;
        }

        var changes = comparison.Changes.ToList();
        foreach (var group in disabled.GroupBy(d => d.Element.FieldDefinitionId!.Value))
        {
            var elementId = group.Key.ToString("D");
            var details = group.DistinctBy(d => d.Option.FieldOptionId).Select(d => new LayoutChangeDetailResponse(OrganizationCatalogComparisonCodes.OptionDisabledByOrganizationAspect, LayoutChangeSignificance.Behaviour,
                null, null, d.Option.Label, false, null, LayoutChangeValueKinds.Availability, null,
                new Dictionary<string, object>(StringComparer.Ordinal) { ["available"] = false, ["reason"] = OptionUnavailableCauses.DisabledByOrganization })).ToList();
            var index = changes.FindIndex(c => c.Target != LayoutChangeTargets.Form && c.Target != LayoutChangeTargets.Section && string.Equals(c.ElementId, elementId, StringComparison.Ordinal));
            if (index >= 0)
            {
                changes[index] = changes[index] with { Details = changes[index].Details.Concat(details.Where(d => !changes[index].Details.Any(x => x.Aspect == d.Aspect && x.Subject == d.Subject))).ToList() };
            }
            else
            {
                var element = group.First().Element;
                changes.Add(new LayoutChangeResponse(LayoutChangeTargets.Field, elementId, AnnotatedChangeType, LayoutChangeSignificance.Behaviour, element.Label ?? string.Empty, null, details, string.IsNullOrWhiteSpace(element.Label)));
            }
        }

        return comparison with { Changes = changes };
    }

    /// <summary>
    /// D9-9b publish-impact notices from the current availability of the draft as it would be published: options disabled by the organization,
    /// defaults that are not available, and required dropdowns without an available option. Information about the caller's own form only.
    /// </summary>
    public static IReadOnlyList<PublishImpactNoticeResponse> Notices(FormLayout published, IReadOnlyDictionary<Guid, FieldOption> currentOptions, OptionAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(published);
        ArgumentNullException.ThrowIfNull(currentOptions);
        ArgumentNullException.ThrowIfNull(availability);
        if (!availability.IsReadable(CatalogTypeKeys.FieldOption) || !availability.IsReadable(CatalogTypeKeys.ListOption))
        {
            return [];
        }

        var notices = new List<PublishImpactNoticeResponse>();
        var disabled = DisabledOptions([published], currentOptions, availability);
        if (disabled.Count > 0)
        {
            notices.Add(Notice(OrganizationCatalogComparisonCodes.OptionsDisabledByOrganizationNotice, disabled.Select(d => (d.Element, (string?)d.Option.Label))));
        }

        var dropdowns = published.Elements.Where(e => e.Kind == LayoutElementKinds.Field && e.FieldDefinitionId is not null && e.Options is not null).ToList();
        var defaults = dropdowns.SelectMany(e => (e.DefaultOptionKeys ?? []).Select(k => (Element: e, Option: e.Options!.FirstOrDefault(o => o.OptionKey == k))))
            .Where(d => d.Option is not null && currentOptions.TryGetValue(d.Option.FieldOptionId, out var current) && !availability.IsSelectable(current)).ToList();
        if (defaults.Count > 0)
        {
            notices.Add(Notice(OrganizationCatalogComparisonCodes.DefaultOptionUnavailableNotice, defaults.Select(d => (d.Element, (string?)d.Option!.Label))));
        }

        var required = dropdowns.Where(e => e.Validation.Required && !e.Options!.Any(o => currentOptions.TryGetValue(o.FieldOptionId, out var current) && availability.IsSelectable(current))).ToList();
        if (required.Count > 0)
        {
            notices.Add(Notice(OrganizationCatalogComparisonCodes.RequiredWithoutAvailableOptionNotice, required.Select(e => (e, (string?)null))));
        }

        return notices;
    }

    private static PublishImpactNoticeResponse Notice(string code, IEnumerable<(LayoutElement Element, string? Option)> items)
    {
        var list = items.ToList();
        return new PublishImpactNoticeResponse(code, "Attention", list.Select(i => i.Option is null ? i.Element.Label ?? string.Empty : (i.Element.Label ?? string.Empty) + ": " + i.Option).Distinct(StringComparer.Ordinal).ToList(),
            list.Select(i => new PublishImpactNoticeItemResponse(LayoutChangeTargets.Field, i.Element.FieldDefinitionId!.Value.ToString("D"), i.Element.Label ?? string.Empty, string.IsNullOrWhiteSpace(i.Element.Label), i.Option)).DistinctBy(i => (i.ElementId, i.OptionLabel)).ToList());
    }

    private static List<(LayoutElement Element, LayoutOption Option)> DisabledOptions(IEnumerable<FormLayout?> layouts, IReadOnlyDictionary<Guid, FieldOption> currentOptions, OptionAvailability availability)
    {
        var result = new List<(LayoutElement, LayoutOption)>();
        if (!availability.IsOrganizationScoped || !availability.IsReadable(CatalogTypeKeys.FieldOption) || !availability.IsReadable(CatalogTypeKeys.ListOption))
        {
            return result;
        }

        foreach (var layout in layouts.Where(l => l is not null))
        {
            foreach (var element in layout!.Elements.Where(e => e.Kind == LayoutElementKinds.Field && e.FieldDefinitionId is not null))
            {
                foreach (var option in element.Options ?? [])
                {
                    // Designer deactivation has its own aspect (OptionDeactivated); this annotates the organization's narrowing only.
                    if (currentOptions.TryGetValue(option.FieldOptionId, out var current) && availability.StatusOf(current) == CatalogAvailabilityStatus.DisabledByOrganization
                        && !result.Any(r => r.Item1.FieldDefinitionId == element.FieldDefinitionId && r.Item2.FieldOptionId == option.FieldOptionId))
                    {
                        result.Add((element, option));
                    }
                }
            }
        }

        return result;
    }

    private static BusinessException Invalid(string? fieldKey) =>
        new("LAYOUT_INVALID", 422, $"'{fieldKey}': dependent choices need a placed single-select parent dropdown bound to a different list that the organization's list dependencies map to this field's list, at the top level or in the same repeating section") { Reason = ErrorReason.Of("OPTION_DEPENDENCY_INVALID") };
}
