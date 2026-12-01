# C14 handoff — L-BE-FORMS error codes, intended reasons and audit actions

Lane L-BE-FORMS, phase 1 (branch `c14/lane-be-forms`). Every error below is raised today with the **existing** `BusinessException` code
(no new top-level codes except where marked); the `reason` sub-code infrastructure comes from L-BE-TEXT, and the orchestrator wires the
reasons listed here in phase 2 (OD-C14-12 B). Parameters are safe, allowlisted values (codes, limits, keys); never user-authored text.
English meanings are for the `en` catalog; L-I18N writes `en` and `fr`.

Existing FormDefinitions / FormDesigner `BusinessException` sites (pre-C14) still need their reason sub-codes in phase 2; they are not
listed here.

## 1. Layout v3 (`LAYOUT_INVALID`, 422) — draft save, publish, publish impact

| Code | Reason | Parameters | English meaning |
|---|---|---|---|
| LAYOUT_INVALID | LAYOUT_SCHEMA_VERSION_UNSUPPORTED | — | The layout schema version must be 1, 2 or 3. |
| LAYOUT_INVALID | SOURCE_LANGUAGE_UNSUPPORTED | — | The form's source language must be one of the ten form languages. |
| LAYOUT_INVALID | TRANSLATIONS_REQUIRE_SCHEMA_3 | `property` (string: sourceLanguage, titleTranslations, translations, optionTranslations) | Translations can only be saved in a version 3 layout. |
| LAYOUT_INVALID | TEXT_NOT_NFC | `property` (string) | A stored layout text is not in Unicode normalization form C (the stored layout was altered). |
| LAYOUT_INVALID | TEXT_INVALID_UNICODE | — | A layout text is not valid Unicode. |
| LAYOUT_INVALID | TITLE_TOO_LONG | `maxLength` (int, 200) | The form title can have at most {maxLength} characters. |
| LAYOUT_INVALID | TRANSLATION_LANGUAGE_UNSUPPORTED | `property` (string) | A translation language must be one of the ten form languages. |
| LAYOUT_INVALID | TRANSLATION_SAME_AS_SOURCE | `property` (string), `languageCode` (string) | A translation cannot be in the form's source language ({languageCode}). |
| LAYOUT_INVALID | TRANSLATION_LANGUAGE_DUPLICATE | `property` (string) | A language appears twice. |
| LAYOUT_INVALID | TRANSLATION_SHAPE_INVALID | `property` (string) | A translation must be an object with a text and an optional source digest. |
| LAYOUT_INVALID | TRANSLATION_TEXT_NOT_ALLOWED | `property` (string), `allowed` (string list) | This text cannot be translated here (allowed: {allowed}). |
| LAYOUT_INVALID | TRANSLATION_LANGUAGE_EMPTY | `property` (string) | Each language needs at least one text; remove the language instead. |
| LAYOUT_INVALID | TRANSLATION_EMPTY | `property` (string) | A translation cannot be empty; remove it instead. |
| LAYOUT_INVALID | TRANSLATION_TOO_LONG | `property` (string), `maxLength` (int: 200 or 1000) | A translation can have at most {maxLength} characters. |
| LAYOUT_INVALID | TRANSLATION_MARKUP | `property` (string) | A translation cannot contain markup ("<"). |
| LAYOUT_INVALID | TRANSLATION_FORMAT_CHARACTER | `property` (string), `codePoint` (string, "U+XXXX") | A translation cannot contain control, bidirectional or other invisible format characters ({codePoint}); text direction comes from the language. |
| LAYOUT_INVALID | TRANSLATION_SOURCE_DIGEST_INVALID | `property` (string) | A source digest must be 64 lowercase hexadecimal characters. |
| LAYOUT_INVALID | OPTION_TRANSLATION_KEY_INVALID | — | Option translations must be keyed by option ids. |
| LAYOUT_INVALID | OPTION_TRANSLATION_DUPLICATE | — | Option translations name an option twice. |
| LAYOUT_INVALID | OPTION_TRANSLATIONS_TOO_MANY | `maxCount` (int, 500) | Option translations can cover at most {maxCount} options. |
| LAYOUT_INVALID | OPTION_TRANSLATIONS_NOT_DROPDOWN | `fieldKey` (string) | Option translations apply to dropdown fields only ({fieldKey}). |
| LAYOUT_INVALID | OPTION_TRANSLATION_UNKNOWN_OPTION | `fieldKey` (string) | Option translations name an option that the field {fieldKey} does not have. |
| LAYOUT_INVALID | OPTION_TRANSLATIONS_ON_SNAPSHOT | `fieldKey` (string) | A draft keeps option translations in optionTranslations, not on option snapshot entries ({fieldKey}). |
| LAYOUT_INVALID | LAYOUT_NOT_DETERMINISTIC | — | The layout could not be stored in its canonical form (internal consistency check). |

Source sites: `Application/Features/FormDefinitions/Layout/FormLayout.cs` (`FormLayoutCodec`), `LayoutReader.cs`,
`Application/Features/FormDesigner/Translations/FormDesignerHandlers.Translations.cs`.

## 2. Form creation (`CreateFormDefinitionV2Request.sourceLanguage`)

| Code | Reason | Parameters | English meaning |
|---|---|---|---|
| INVALID_REQUEST (422) | SOURCE_LANGUAGE_UNSUPPORTED | — (`field_keys`: `sourceLanguage`) | The form's source language must be one of the ten form languages. |

## 3. Form-name translation map (`GET/PUT /api/v1/form-definitions/{id}/name-translations`)

| Code | Reason | Parameters | English meaning |
|---|---|---|---|
| NOT_FOUND (404) | FORM_NOT_FOUND | — | The form was not found (also without the design permission). |
| PRECONDITION_REQUIRED (428) | NAME_TRANSLATIONS_ETAG_REQUIRED | — | Send If-Match with the name translations' ETag. |
| PRECONDITION_FAILED (412) | NAME_TRANSLATIONS_STALE | — | The form's name translations changed; reload them and try again. |
| INVALID_REQUEST (422) | NAME_SOURCE_LANGUAGE_UNSUPPORTED | — | The name source language must be one of the ten form languages. |
| INVALID_REQUEST (422) | TRANSLATION_LANGUAGE_UNSUPPORTED | — | A translation language must be one of the ten form languages. |
| INVALID_REQUEST (422) | TRANSLATION_LANGUAGE_DUPLICATE | `languageCode` (string) | A language may appear only once ({languageCode}). |
| INVALID_REQUEST (422) | TRANSLATION_TOO_MANY | `maxCount` (int, 10) | At most one translation per form language. |
| INVALID_REQUEST (422) | TRANSLATED_NAME_INVALID | `languageCode` (string), `maxLength` (int, 200) | A translated form name is required: at most {maxLength} characters, without markup, control, bidirectional or other format characters (ZWNJ/ZWJ allowed). |
| INVALID_REQUEST (422) | TRANSLATED_DESCRIPTION_INVALID | `languageCode` (string), `maxLength` (int, 2000) | A translated description can have at most {maxLength} characters, without markup, control (line breaks and tabs allowed), bidirectional or other format characters. |
| INVALID_REQUEST (422) | TRANSLATION_INVALID_UNICODE | `languageCode` (string) | A translated text is not valid Unicode. |
| INVALID_REQUEST (422) | TRANSLATION_IN_SOURCE_LANGUAGE | `languageCode` (string) | The name is already in this language; a translation cannot be added or changed in the name source language. |

`field_keys` today carries the language code for the per-entry refusals.

## 4. Audit actions (requested from L-BE-TEXT: `AuditActions` constants + `AuditEventCatalog` entries)

Both are recorded now through `AuditRecorder` with the feature-local constants in
`Application/Features/FormDefinitions/NameTranslations/FormTranslationAuditActions.cs` (marked integration point).

| Action | Category | English name | English description | Metadata keys (kind) |
|---|---|---|---|---|
| FORM_TRANSLATIONS_PUBLISHED | Form | Form translations published | A published version's translations or source language changed; languages and counts only, no text. | `versionNumber` (count), `sourceLanguage` (code), `previousSourceLanguage` (code, only when it changed), `translationLanguages` (comma-separated language codes), `translationLanguageCount` (count), `translatedTextCount` (count), `translatableTextCount` (count), `changedTranslationCount` (count) |
| FORM_DEFINITION_TRANSLATIONS_UPDATED | Form | Form name translations updated | The translations of the form's name and description changed; languages only, no text. | `languagesAdded`, `languagesChanged`, `languagesRemoved` (comma-separated language codes or null), `previousNameSourceLanguage`, `nameSourceLanguage` (codes, only when the name source language changed), `nameTranslationsRevision` (count) |

Target: `FormDefinitionId` on both; `FORM_TRANSLATIONS_PUBLISHED` also `targetEntityType = form_version`, `targetEntityId` = the version.
Event descriptions (stored, English evidence): "form translations published with the version (languages and counts only)", "form name
translations updated (languages only)".

## 5. Comparison aspect codes (D9-9a, rendered by L-PG036 / L-WEB-1)

`SourceLanguage`, `TitleTranslation`, `DescriptionTranslation`, `LabelTranslation`, `HelpTextTranslation`, `PlaceholderTranslation`,
`OptionLabelTranslation` — each with `languageCode` on `LayoutChangeDetailResponse`; significance always `Presentation`.
