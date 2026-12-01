namespace EnterpriseForms.Application.Features.FormDefinitions.NameTranslations;

/// <summary>
/// Phase C14 audit actions of the FormDefinitions feature (WP-0 §3.4, §3.5, §5).
/// <para>
/// INTEGRATION POINT (orchestrator, C14 phase 2): the canonical constants belong in <c>Domain.Features.Audit.AuditActions</c> with their
/// catalog entries in <c>AuditEventCatalog</c>, both owned by lane L-BE-TEXT (requested in
/// <c>docs/architecture/c14-handoff/requests-l-be-forms.md</c>). The events are recorded through the existing audit path now, so no audit
/// evidence is lost; until the catalog entries exist the audit explorer shows them as unrecognized actions. When L-BE-TEXT's constants
/// are merged, replace these two constants by <c>AuditActions.FormTranslationsPublished</c> and
/// <c>AuditActions.FormDefinitionTranslationsUpdated</c> (identical values) and delete this class.
/// </para>
/// </summary>
public static class FormTranslationAuditActions
{
    /// <summary>
    /// Published with a version whose translations or source language differ from the previous version's. Metadata (codes and counts
    /// only, never text): versionNumber, sourceLanguage, previousSourceLanguage, translationLanguages (comma-separated codes),
    /// translationLanguageCount, translatedTextCount, translatableTextCount, changedTranslationCount.
    /// </summary>
    public const string FormTranslationsPublished = "FORM_TRANSLATIONS_PUBLISHED";

    /// <summary>
    /// The form-name translation map changed. Metadata (codes and counts only, never text): languagesAdded, languagesChanged,
    /// languagesRemoved (comma-separated codes), previousNameSourceLanguage and nameSourceLanguage (when it changed), nameTranslationsRevision.
    /// </summary>
    public const string FormDefinitionTranslationsUpdated = "FORM_DEFINITION_TRANSLATIONS_UPDATED";
}
