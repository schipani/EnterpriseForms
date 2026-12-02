using System.Globalization;
using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormDesigner;

/// <summary>
/// Phase C14 (WP-0 §3.5, OD-C14-11 B, AC-C14-19): the form-name translation map. One authoritative source per text: the catalog name and
/// description (<c>form_definitions</c>, in <c>name_source_language_code</c>) and their per-language translations
/// (<c>form_definition_translations</c>). Edited under the form's design authority (OD-C14-7 A; 404 without it, like every designer read
/// and write); one aggregate token (<c>name_translations_revision</c>, the ETag) guards the whole map: <c>If-Match</c> is required (428
/// when missing, 412 when stale or when a concurrent write won). A PUT replaces the active map in one transaction — inserts, updates and
/// soft removals — audited as FORM_DEFINITION_TRANSLATIONS_UPDATED with language codes only. Changing the name source language keeps
/// every row; a row in the source language is reported <c>SameAsSource</c> and is not shown on read surfaces. These rows are unsigned
/// (G21 obligation; no integrity claim).
/// </summary>
public sealed partial class FormDesignerHandlers
{
    /// <summary>The longest translated description (the source description's limit).</summary>
    public const int MaximumDescriptionLength = 2000;

    /// <summary>The map's ETag value for a revision (a quoted decimal, as the export and record ETags).</summary>
    public static string NameTranslationsETag(long revision) => "\"" + revision.ToString(CultureInfo.InvariantCulture) + "\"";

    public async Task<FormNameTranslationsResponse> GetNameTranslationsAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await RequireDesignAsync(context, formDefinitionId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var definition = await FindActiveDefinitionAsync(scope, context, formDefinitionId, cancellationToken).ConfigureAwait(false);
        var rows = await scope.GetFormDefinitionTranslationsAsync(context.OrganizationId, [formDefinitionId], cancellationToken).ConfigureAwait(false);
        return NameTranslationsResponse(definition, rows);
    }

    public async Task<FormNameTranslationsResponse> ReplaceNameTranslationsAsync(RequestContext context, Guid formDefinitionId, ReplaceFormNameTranslationsRequest request, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var expectedRevision = ParseIfMatch(ifMatch);
        var requested = ValidateNameTranslationRequest(request);
        await RequireDesignAsync(context, formDefinitionId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        // Review M-1: the map's token is compared under the definition's row lock (first read of the transaction, so it is the latest
        // committed row): a concurrent map write either committed before (its revision is seen here: 412) or waits for this one (and then
        // sees this revision: 412). The token is not an EF concurrency token, so other updates of the definition row are never refused.
        var definition = await LockActiveDefinitionAsync(scope, context, formDefinitionId, cancellationToken).ConfigureAwait(false);
        if (definition.NameTranslationsRevision != expectedRevision)
        {
            throw new BusinessException("PRECONDITION_FAILED", 412, "the form's name translations changed; reload them and try again") { Reason = ErrorReason.Of("NAME_TRANSLATIONS_STALE") };
        }

        var rows = await scope.GetFormDefinitionTranslationsAsync(context.OrganizationId, [formDefinitionId], cancellationToken).ConfigureAwait(false);
        var active = rows.ToDictionary(r => r.LanguageCode, StringComparer.Ordinal);
        var now = clock.GetUtcNow();
        var sourceDigest = FormLanguages.NameSourceDigestHex(definition.FormDefinitionName, definition.FormDefinitionDescription);
        var newSource = request.NameSourceLanguage;
        // Phase C14b (M9): no new or changed name translation in an organization-disabled language, and the name's source language cannot be
        // set to one; retained translations in such a language are kept unchanged (and may be removed).
        Catalogues.FormDesignerCatalogueRules.RequireTranslationLanguages(
            rows.ToDictionary(r => ("name", r.LanguageCode), r => r.TranslatedFormDefinitionName + "\u0000" + r.TranslatedFormDefinitionDescription),
            requested.ToDictionary(e => ("name", e.LanguageCode), e => e.Name + "\u0000" + e.Description),
            definition.NameSourceLanguageCode, newSource, await CatalogueAvailabilityAsync(context, cancellationToken).ConfigureAwait(false));
        List<string> added = [], changed = [], removed = [];
        List<FormDefinitionTranslation> inserted = [];
        foreach (var entry in requested)
        {
            if (active.TryGetValue(entry.LanguageCode, out var row))
            {
                var textChanged = !string.Equals(row.TranslatedFormDefinitionName, entry.Name, StringComparison.Ordinal) || !string.Equals(row.TranslatedFormDefinitionDescription, entry.Description, StringComparison.Ordinal);
                if (textChanged && entry.LanguageCode == newSource)
                {
                    throw SourceLanguageEntry(entry.LanguageCode);
                }

                if (textChanged || (entry.RefreshSourceDigest && row.TranslationSourceDigest != sourceDigest))
                {
                    row.TranslatedFormDefinitionName = entry.Name;
                    row.TranslatedFormDefinitionDescription = entry.Description;
                    row.TranslationSourceDigest = sourceDigest;
                    row.ModifiedOn = now;
                    row.ModifiedByUserId = context.LocalUserId;
                    changed.Add(entry.LanguageCode);
                }

                continue;
            }

            if (entry.LanguageCode == newSource)
            {
                throw SourceLanguageEntry(entry.LanguageCode);
            }

            var translation = new FormDefinitionTranslation
            {
                FormDefinitionTranslationId = Guid.CreateVersion7(),
                TenantId = context.OrganizationId,
                FormDefinitionId = formDefinitionId,
                LanguageCode = entry.LanguageCode,
                TranslatedFormDefinitionName = entry.Name,
                TranslatedFormDefinitionDescription = entry.Description,
                TranslationSourceDigest = sourceDigest,
                CreatedOn = now,
                CreatedByUserId = context.LocalUserId,
                ModifiedOn = now,
                ModifiedByUserId = context.LocalUserId,
            };
            scope.AddFormDefinitionTranslation(translation);
            inserted.Add(translation);
            added.Add(entry.LanguageCode);
        }

        var listed = requested.Select(e => e.LanguageCode).ToHashSet(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => !listed.Contains(r.LanguageCode)))
        {
            row.TranslationRemovedOn = now; // soft removal: the row stays, unchanged, beside any later translation in the language
            row.TranslationRemovedByUserId = context.LocalUserId;
            removed.Add(row.LanguageCode);
        }

        var previousSource = definition.NameSourceLanguageCode;
        if (added.Count + changed.Count + removed.Count == 0 && previousSource == newSource)
        {
            return NameTranslationsResponse(definition, rows); // re-sending the current map changes nothing
        }

        definition.NameSourceLanguageCode = newSource;
        definition.NameTranslationsRevision++;
        definition.ModifiedOn = now;
        definition.ModifiedByUserId = context.LocalUserId;
        AuditRecorder.Record(scope, context, clock, AuditCategories.Form, AuditActions.FormDefinitionTranslationsUpdated, "form name translations updated (languages only)", formDefinitionId: formDefinitionId,
            metadata: new
            {
                languagesAdded = Codes(added),
                languagesChanged = Codes(changed),
                languagesRemoved = Codes(removed),
                previousNameSourceLanguage = previousSource != newSource ? previousSource : null,
                nameSourceLanguage = previousSource != newSource ? newSource : null,
                nameTranslationsRevision = definition.NameTranslationsRevision,
            });
        try
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsStoreUpdateFailure(ex))
        {
            // Defence in depth (the row lock serializes map writes): if the one-active-row-per-language index still refused this commit
            // because another write of the map won, that is a lost race: 412. Any other refusal is rethrown unchanged.
            if (await RevisionMovedAsync(context, formDefinitionId, expectedRevision, cancellationToken).ConfigureAwait(false))
            {
                throw new BusinessException("PRECONDITION_FAILED", 412, "the form's name translations changed; reload them and try again") { Reason = ErrorReason.Of("NAME_TRANSLATIONS_STALE") };
            }

            throw;
        }

        return NameTranslationsResponse(definition, rows.Concat(inserted).ToList());
    }

    /// <summary>After a refused commit: whether another write advanced the map's revision (then the refusal is a lost race, 412).</summary>
    private async Task<bool> RevisionMovedAsync(RequestContext context, Guid formDefinitionId, long expectedRevision, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var current = await scope.FindFormDefinitionAsync(context.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false);
        return current is null || current.NameTranslationsRevision != expectedRevision;
    }

    private static async Task<FormDefinition> FindActiveDefinitionAsync(Common.Persistence.IBusinessScope scope, RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        var definition = await scope.FindFormDefinitionAsync(context.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false);
        return definition is null || definition.LifecycleStatus == "Deleted" ? throw new BusinessException("NOT_FOUND", 404, "form definition not found") : definition;
    }

    private static async Task<FormDefinition> LockActiveDefinitionAsync(Common.Persistence.IBusinessScope scope, RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        var definition = await scope.LockFormDefinitionAsync(context.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false);
        return definition is null || definition.LifecycleStatus == "Deleted" ? throw new BusinessException("NOT_FOUND", 404, "form definition not found") : definition;
    }

    private static FormNameTranslationsResponse NameTranslationsResponse(FormDefinition definition, IReadOnlyCollection<FormDefinitionTranslation> rows)
    {
        var sourceDigest = FormLanguages.NameSourceDigestHex(definition.FormDefinitionName, definition.FormDefinitionDescription);
        var entries = rows
            .Where(r => r.TranslationRemovedOn is null)
            .OrderBy(r => FormLanguages.All.ToList().IndexOf(r.LanguageCode))
            .Select(r => new FormNameTranslationEntryResponse(r.LanguageCode, r.TranslatedFormDefinitionName, r.TranslatedFormDefinitionDescription, r.TranslationSourceDigest.Trim(),
                !string.Equals(r.TranslationSourceDigest.Trim(), sourceDigest, StringComparison.Ordinal), r.LanguageCode == definition.NameSourceLanguageCode, r.ModifiedOn, r.ModifiedByUserId))
            .ToList();
        return new FormNameTranslationsResponse(definition.FormDefinitionId, definition.NameSourceLanguageCode, definition.FormDefinitionName, definition.FormDefinitionDescription, sourceDigest, definition.NameTranslationsRevision, entries);
    }

    private static long ParseIfMatch(string? ifMatch)
    {
        var value = (ifMatch ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            throw new BusinessException("PRECONDITION_REQUIRED", 428, "If-Match with the name translations ETag is required") { Reason = ErrorReason.Of("NAME_TRANSLATIONS_ETAG_REQUIRED") };
        }

        if (value.StartsWith("W/", StringComparison.Ordinal) || !long.TryParse(value.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
        {
            throw new BusinessException("PRECONDITION_FAILED", 412, "If-Match does not carry the name translations ETag; reload them and try again") { Reason = ErrorReason.Of("NAME_TRANSLATIONS_STALE") };
        }

        return revision;
    }

    private sealed record NameTranslationEntry(string LanguageCode, string Name, string? Description, bool RefreshSourceDigest);

    /// <summary>
    /// Validation before any Authority or store access: the ten languages, each listed once; the name follows the form-name rule (trimmed,
    /// 1-200 characters, no control characters) and the description the description limit (2 000; line breaks and tabs allowed); both
    /// NFC, without bidirectional controls or other format characters except ZWNJ/ZWJ (WP-0 §3.4 rules). Like the source name and
    /// description, a translation may contain <c>&lt;</c> and <c>&gt;</c> (R-BF-10, owner disposition 2026-12-01: preserve and escape;
    /// rendered as text on every surface).
    /// </summary>
    private static List<NameTranslationEntry> ValidateNameTranslationRequest(ReplaceFormNameTranslationsRequest request)
    {
        if (!FormLanguages.IsSupported(request.NameSourceLanguage))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "nameSourceLanguage must be one of the ten form languages") { Reason = ErrorReason.Of("NAME_SOURCE_LANGUAGE_UNSUPPORTED"), FieldKeys = ["nameSourceLanguage"] };
        }

        var entries = request.Translations ?? [];
        if (entries.Count > FormLanguages.All.Count)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "at most one translation per form language") { Reason = ErrorReason.Of("TRANSLATION_TOO_MANY").Number("maxCount", FormLanguages.All.Count) };
        }

        var result = new List<NameTranslationEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null || !FormLanguages.IsSupported(entry.LanguageCode))
            {
                throw new BusinessException("INVALID_REQUEST", 422, "a translation language must be one of the ten form languages") { Reason = ErrorReason.Of("TRANSLATION_LANGUAGE_UNSUPPORTED"), FieldKeys = ["languageCode"] };
            }

            if (!seen.Add(entry.LanguageCode))
            {
                throw new BusinessException("INVALID_REQUEST", 422, "a language may appear only once") { Reason = ErrorReason.Of("TRANSLATION_LANGUAGE_DUPLICATE").Code("languageCode", entry.LanguageCode), FieldKeys = [entry.LanguageCode] };
            }

            var name = TranslatedNameText(entry.FormDefinitionName, entry.LanguageCode);
            var description = TranslatedDescriptionText(entry.FormDefinitionDescription, entry.LanguageCode);
            result.Add(new NameTranslationEntry(entry.LanguageCode, name, description, entry.RefreshSourceDigest));
        }

        return result;
    }

    private static string TranslatedNameText(string? text, string languageCode)
    {
        var name = FormDefinitionNameRules.Normalize(Nfc(text, languageCode));
        if (name is null || !PlainText(name, allowLineBreaks: false))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a translated form name is required (max 200, no control, bidirectional or other format characters except ZWNJ/ZWJ)") { Reason = ErrorReason.Of("TRANSLATED_NAME_INVALID").Code("languageCode", languageCode).Number("maxLength", FormDefinitionNameRules.MaximumLength), FieldKeys = [languageCode] };
        }

        return name;
    }

    private static string? TranslatedDescriptionText(string? text, string languageCode)
    {
        var description = Nfc(text, languageCode)?.Trim();
        if (string.IsNullOrEmpty(description))
        {
            return null;
        }

        if (description.Length > MaximumDescriptionLength || !PlainText(description, allowLineBreaks: true))
        {
            throw new BusinessException("INVALID_REQUEST", 422, $"a translated form description has at most {MaximumDescriptionLength} characters and no control, bidirectional or other format characters except ZWNJ/ZWJ") { Reason = ErrorReason.Of("TRANSLATED_DESCRIPTION_INVALID").Code("languageCode", languageCode).Number("maxLength", MaximumDescriptionLength), FieldKeys = [languageCode] };
        }

        return description;
    }

    private static string? Nfc(string? text, string languageCode)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            return text.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a translated text is not valid Unicode") { Reason = ErrorReason.Of("TRANSLATION_INVALID_UNICODE").Code("languageCode", languageCode), FieldKeys = [languageCode] };
        }
    }

    /// <summary>
    /// The character rules of a translated name or description: valid Unicode, no control character (line breaks and tabs only where
    /// <paramref name="allowLineBreaks"/>), no format character except ZWNJ/ZWJ. <c>&lt;</c> and <c>&gt;</c> are allowed, as in the source
    /// name and description (R-BF-10).
    /// </summary>
    private static bool PlainText(string text, bool allowLineBreaks)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune))
            {
                return false;
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Control && !(allowLineBreaks && rune.Value is '\n' or '\r' or '\t'))
            {
                return false;
            }

            if (category == UnicodeCategory.Format && rune.Value is not (0x200C or 0x200D))
            {
                return false;
            }

            if (!rune.IsBmp)
            {
                i++;
            }
        }

        return true;
    }

    private static BusinessException SourceLanguageEntry(string languageCode) =>
        new("INVALID_REQUEST", 422, "the name is already in this language; a translation cannot be added or changed in the name source language") { FieldKeys = [languageCode], Reason = ErrorReason.Of("TRANSLATION_IN_SOURCE_LANGUAGE").Code("languageCode", languageCode) };

    private static string? Codes(List<string> codes) => codes.Count == 0 ? null : string.Join(",", codes.OrderBy(c => FormLanguages.All.ToList().IndexOf(c)));

    /// <summary>A store refusal of the commit (EF Core's <c>DbUpdateException</c>, incl. the concurrency variant), recognised by type name as elsewhere in Application.</summary>
    private static bool IsStoreUpdateFailure(Exception ex)
    {
        for (var type = ex.GetType(); type is not null; type = type.BaseType)
        {
            if (type.Name is "DbUpdateException")
            {
                return true;
            }
        }

        return false;
    }
}
