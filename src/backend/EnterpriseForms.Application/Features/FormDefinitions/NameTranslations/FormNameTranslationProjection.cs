using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormDefinitions.NameTranslations;

/// <summary>
/// Phase C14 (WP-0 §3.5, OD-C14-11 B): the public port of the FormDefinitions feature for showing translated form names. A read surface
/// that already returns an authorized form name adds <c>formNameSourceLanguage</c> and the <c>formNameTranslations</c> map from here
/// (texts only; no digests). It must call this only for forms whose name the caller is authorized to see: the translations are exactly as
/// sensitive as the name. Rows in the name's current source language ("same as source") are not returned.
/// </summary>
public static class FormNameTranslationProjection
{
    private static readonly IReadOnlyDictionary<string, FormNameTranslationResponse> Empty = new Dictionary<string, FormNameTranslationResponse>(StringComparer.Ordinal);

    /// <summary>The read maps of the given forms of one organization (one query), keyed by form id; forms without translations map to an empty map.</summary>
    public static async Task<Dictionary<Guid, IReadOnlyDictionary<string, FormNameTranslationResponse>>> LoadAsync(IBusinessScope scope, Guid tenantId, IReadOnlyCollection<FormDefinition> definitions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(definitions);
        var rows = definitions.Count == 0 ? [] : await scope.GetFormDefinitionTranslationsAsync(tenantId, definitions.Select(d => d.FormDefinitionId).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
        var byForm = rows.GroupBy(r => r.FormDefinitionId).ToDictionary(g => g.Key, g => g.ToList());
        return definitions.DistinctBy(d => d.FormDefinitionId).ToDictionary(d => d.FormDefinitionId, d => ToReadMap(d, byForm.GetValueOrDefault(d.FormDefinitionId) ?? []));
    }

    /// <summary>The active translations of one form other than its name source language, ordered by language code (deterministic).</summary>
    public static IReadOnlyDictionary<string, FormNameTranslationResponse> ToReadMap(FormDefinition definition, IEnumerable<FormDefinitionTranslation> rows)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(rows);
        var map = rows
            .Where(r => r.FormDefinitionId == definition.FormDefinitionId && r.TenantId == definition.TenantId && r.TranslationRemovedOn is null && r.LanguageCode != definition.NameSourceLanguageCode && FormLanguages.IsSupported(r.LanguageCode))
            .OrderBy(r => r.LanguageCode, StringComparer.Ordinal)
            .ToDictionary(r => r.LanguageCode, r => new FormNameTranslationResponse(r.TranslatedFormDefinitionName, r.TranslatedFormDefinitionDescription), StringComparer.Ordinal);
        return map.Count == 0 ? Empty : map;
    }
}
