using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormDefinitions.NameTranslations;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormRecords.Ports;

/// <summary>The language of a form name and its active translations (C14, WP-0 §3.5; texts only).</summary>
public sealed record LocalizedFormName(string SourceLanguage, IReadOnlyDictionary<string, FormNameTranslationResponse> Translations);

/// <summary>A record's form name with its language and translations (C14), for surfaces that name the form of a record.</summary>
public sealed record RecordFormName(string Name, string SourceLanguage, IReadOnlyDictionary<string, FormNameTranslationResponse> Translations);

/// <summary>
/// C14 (WP-0 §3.5, AC-C14-19, R-BF-4): adds <c>formNameSourceLanguage</c> and <c>formNameTranslations</c> to read surfaces outside the
/// form catalog, through the FormDefinitions port <see cref="FormNameTranslationProjection"/>. Translations are exactly as sensitive as
/// the name, so a caller passes only the ids of forms whose name it already returns to this caller (the same authorization decision);
/// an id it does not pass gets nothing. One translation query per call.
/// </summary>
public static class FormNameLocalization
{
    private static readonly IReadOnlyDictionary<string, FormNameTranslationResponse> EmptyTranslations = new Dictionary<string, FormNameTranslationResponse>(StringComparer.Ordinal);

    /// <summary>Source language and translations of the visible forms, from definitions the caller already loaded.</summary>
    public static async Task<IReadOnlyDictionary<Guid, LocalizedFormName>> LoadAsync(IBusinessScope scope, Guid organizationId, IEnumerable<FormDefinition> definitions, IEnumerable<Guid> visibleFormDefinitionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(visibleFormDefinitionIds);
        var visibleIds = visibleFormDefinitionIds.ToHashSet();
        var visible = definitions.Where(d => visibleIds.Contains(d.FormDefinitionId)).DistinctBy(d => d.FormDefinitionId).ToList(); // definitions come from tenant-scoped reads
        if (visible.Count == 0)
        {
            return new Dictionary<Guid, LocalizedFormName>();
        }

        var maps = await FormNameTranslationProjection.LoadAsync(scope, organizationId, visible, cancellationToken).ConfigureAwait(false);
        return visible.ToDictionary(d => d.FormDefinitionId, d => new LocalizedFormName(d.NameSourceLanguageCode, maps[d.FormDefinitionId]));
    }

    /// <summary>
    /// The form name of each given record (null when the record or its form is not in the business directory), with its language and
    /// translations. The caller passes only records whose form name it may show to this caller.
    /// </summary>
    public static async Task<Dictionary<Guid, RecordFormName?>> ForRecordsAsync(IBusinessScope scope, Guid organizationId, IEnumerable<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        var definitionsByRecord = new Dictionary<Guid, FormDefinition?>();
        foreach (var recordId in formRecordIds.Distinct())
        {
            var record = await scope.FindFormRecordAsync(organizationId, recordId, cancellationToken).ConfigureAwait(false);
            definitionsByRecord[recordId] = record is null ? null : await scope.FindFormDefinitionAsync(organizationId, record.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        }

        var definitions = definitionsByRecord.Values.OfType<FormDefinition>().ToList();
        var localized = await LoadAsync(scope, organizationId, definitions, definitions.Select(d => d.FormDefinitionId), cancellationToken).ConfigureAwait(false);
        return definitionsByRecord.ToDictionary(
            e => e.Key,
            e => e.Value is not { } d ? null
                : localized.TryGetValue(d.FormDefinitionId, out var l) ? new RecordFormName(d.FormDefinitionName, l.SourceLanguage, l.Translations)
                : new RecordFormName(d.FormDefinitionName, d.NameSourceLanguageCode, EmptyTranslations));
    }

    /// <summary>As <see cref="LoadAsync(IBusinessScope, Guid, IEnumerable{FormDefinition}, IEnumerable{Guid}, CancellationToken)"/>, reading the organization's definitions.</summary>
    public static async Task<IReadOnlyDictionary<Guid, LocalizedFormName>> LoadAsync(IBusinessScope scope, Guid organizationId, IEnumerable<Guid> visibleFormDefinitionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var ids = visibleFormDefinitionIds.ToHashSet();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, LocalizedFormName>();
        }

        var definitions = await scope.GetFormDefinitionsAsync(organizationId, cancellationToken).ConfigureAwait(false);
        return await LoadAsync(scope, organizationId, definitions, ids, cancellationToken).ConfigureAwait(false);
    }
}
