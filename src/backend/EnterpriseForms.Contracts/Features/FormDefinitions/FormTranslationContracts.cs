namespace EnterpriseForms.Contracts.Features;

// Phase C14 (WP-0 §3.4, §3.5, §5): multilingual forms. Translations are designer-authored presentation metadata; they are never
// identifiers, never used for authorization, search or approvals, and user-entered values are never translated.

/// <summary>
/// One translation of a form's catalog name and description as shown on read surfaces (texts only; no digests). Present only where the
/// caller is authorized to see the form's name. The client selects a language by the CLAUDE.md §4F chain and marks the text shown with
/// that language's <c>lang</c>/<c>dir</c>.
/// </summary>
public sealed record FormNameTranslationResponse(string FormDefinitionName, string? FormDefinitionDescription);

/// <summary>
/// One active entry of the form-name translation map, for the designer's editor. <c>TranslationSourceDigest</c> is the digest of the
/// source name and description when the entry was written; <c>SourceChanged</c> is true when the source changed since.
/// <c>SameAsSource</c> marks an entry in the current name source language (kept, not shown on read surfaces).
/// </summary>
public sealed record FormNameTranslationEntryResponse(
    string LanguageCode,
    string FormDefinitionName,
    string? FormDefinitionDescription,
    string TranslationSourceDigest,
    bool SourceChanged,
    bool SameAsSource,
    DateTimeOffset ModifiedOn,
    Guid ModifiedByUserId);

/// <summary>
/// The form-name translation map (GET/PUT <c>/api/v1/form-definitions/{id}/name-translations</c>; design authority only). The ETag is
/// <c>"{NameTranslationsRevision}"</c>; a PUT requires it in <c>If-Match</c> (428 when missing, 412 when stale).
/// <c>SourceDigest</c> is the current digest of the source name and description.
/// </summary>
public sealed record FormNameTranslationsResponse(
    Guid FormDefinitionId,
    string NameSourceLanguage,
    string FormDefinitionName,
    string FormDefinitionDescription,
    string SourceDigest,
    long NameTranslationsRevision,
    IReadOnlyList<FormNameTranslationEntryResponse> Translations);

/// <summary>
/// One requested entry. A new or changed text records the current source digest; an unchanged text keeps its recorded digest unless
/// <c>RefreshSourceDigest</c> confirms it against the current source.
/// </summary>
public sealed record FormNameTranslationEntryRequest(string LanguageCode, string FormDefinitionName, string? FormDefinitionDescription, bool RefreshSourceDigest = false);

/// <summary>
/// Replaces the whole active map in one transaction (inserts, updates, soft removals of languages not listed) and may change the name
/// source language (existing rows are kept). Requires <c>If-Match</c> with the map's ETag.
/// </summary>
public sealed record ReplaceFormNameTranslationsRequest(string NameSourceLanguage, IReadOnlyList<FormNameTranslationEntryRequest> Translations);

/// <summary>
/// Publish impact (Phase C14, OD-C14-6 A): per language, how many of the version's translatable texts carry a translation. Publishing
/// with missing translations is allowed.
/// </summary>
public sealed record TranslationCompletenessResponse(string LanguageCode, int TranslatedTextCount, int TranslatableTextCount);
