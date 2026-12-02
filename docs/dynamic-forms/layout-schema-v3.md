# Form layout schema version 3 (Phase C14, multilingual forms)

Normative design: `docs/architecture/PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md` §3.4–§3.7 (OD-C14-4 A, OD-C14-5 B, OD-C14-10 A,
OD-C14-11 B, OD-C14-13 A). Server codec: `src/backend/EnterpriseForms.Application/Features/FormDefinitions/Layout/FormLayout.cs`
(`FormLayoutCodec`). Client mirror: `src/frontend/packages/form-renderer/src/layout.ts`.

## 1. Versions

| Version | Written by | Read |
|---|---|---|
| 1 | Stage A | yes, unchanged |
| 2 | Phases C1–C13 | yes, unchanged |
| 3 | every draft save, restore and publish from C14 on | yes |

v1 and v2 readers are unchanged: a stored v1/v2 layout re-serializes byte for byte as before C14 and its registered layout digest is
unchanged (no NFC or other normalization on read). Translation properties are valid only in v3 and are refused in v1/v2. Older published
snapshots are never rewritten; restoring one produces a v3 draft.

## 2. What v3 adds

All v2 properties keep their meaning. v3 adds, and the serializer writes in this order:

- root `sourceLanguage` — the language of every source text in the layout, one of the ten form languages
  `en`, `fr`, `es`, `it`, `zh-Hans`, `de`, `pt`, `ar`, `hi`, `ru` (exact, case-sensitive); default `en`; always written by v3.
- root `titleTranslations: { "<lang>": <text> }`
- section `translations: { "<lang>": { "title": <text>, "description": <text> } }` (repeating sections included)
- `field` element `translations: { "<lang>": { "label": <text>, "helpText": <text>, "placeholder": <text> } }`
- `documentCollection` element `translations: { "<lang>": { "label": <text>, "helpText": <text> } }`
- `relatedFormList` element `translations: { "<lang>": { "label": <text> } }`
- **draft** dropdown (`field` of an `Option` field) `optionTranslations: { "<fieldOptionId>": { "<lang>": <text> } }`
- **published** option snapshot entry `translations: { "<lang>": <text> }`

`<text>` is `{ "text": "…", "sourceDigest": "<64 lowercase hex>" }`; `sourceDigest` is optional. It is the SHA-256 over the NFC UTF-8
bytes of the source text when the translation was written (for an option label: the published snapshot text, i.e. the catalog
`OptionDisplayText` with `<` and `>` removed, NFC). It lets the designer flag "source changed" without clearing the translation. It is
designer metadata: only draft, version-list and designer responses (design authority) carry it; every other projection (record view and
edit, history, sharing, previews for users, exports, search builder, comparison) omits it (`FormLayoutCodec.SerializePresentation`).

Each per-language object needs at least one text. A translation language must be one of the ten and must differ from `sourceLanguage`.

### Example (published v3 field element)

```json
{
  "kind": "field",
  "fieldDefinitionId": "0199a2b3-c4d5-7e6f-8123-456789abcdf0",
  "control": "select",
  "label": "Status",
  "helpText": "Current status",
  "layout": { "columnSpan": 2, "startOnNewRow": false },
  "required": true,
  "validation": {},
  "options": [
    { "fieldOptionId": "0199a2b3-c4d5-7e6f-8123-456789abcdf1", "optionKey": "active", "label": "Active", "sortOrder": 1, "isActive": true,
      "translations": { "ar": { "text": "نشط" }, "fr": { "text": "Actif", "sourceDigest": "…64 hex…" } } }
  ],
  "translations": {
    "ar": { "label": { "text": "الحالة" } },
    "fr": { "label": { "text": "Statut", "sourceDigest": "…64 hex…" }, "helpText": { "text": "Statut actuel" } }
  }
}
```

In the draft the same element carries `"optionTranslations": { "0199a2b3-c4d5-7e6f-8123-456789abcdf1": { "fr": { "text": "Actif" } } }`
instead of `translations` on its option entries (a draft option snapshot entry may not carry `translations`).

## 3. Text rules

- **NFC.** Every v3 text (source texts — title, section titles and descriptions, element labels, help, placeholders, option snapshot
  labels — and every translation) is normalized to Unicode NFC before validation, `sourceDigest`, storage and serialization. The strict
  reader refuses a stored v3 layout containing non-NFC text (it can only come from a BusinessDb rewrite). Draft saves normalize the
  request; restore and publish normalize what they write. v1/v2 are never normalized.
- **Limits.** Translations obey the source limits: 200 characters for titles, labels, placeholders and option labels, 1 000 for section
  descriptions and help text; the v3 root title gains the 200 limit.
- **Titles (R-BF-10, owner disposition 2026-12-01: preserve and escape).** The v3 root title, section titles and their translations
  may contain `<` and `>` and are kept verbatim; every other v3 source text and translation refuses `<`. A new form's first draft takes
  its root and section titles from the form name verbatim, and lifting a v1/v2 layout to v3 (restore, publish comparison) keeps its root
  title verbatim. Titles are display text only: serialized as JSON escapes and always rendered as escaped text, never as markup. A
  lifted v1/v2 root title over 200 characters is still refused (TEXT_INVALID). A v1/v2 section title may contain them too (reading only; stored v1/v2 bytes are never rewritten).
- **Refused in translations:** empty or whitespace-only text (omit the language instead), `<` (except in a title translation), control characters (category Cc), and
  every Unicode format character (category Cf, including the bidirectional controls U+061C, U+200E, U+200F, U+202A–U+202E,
  U+2066–U+2069), **except U+200C ZERO WIDTH NON-JOINER and U+200D ZERO WIDTH JOINER**, which Arabic and Devanagari text needs.
  Direction comes from the language (`ar` → right-to-left), never from embedded controls. Unpaired surrogates are refused.
- `optionTranslations` is allowed only on dropdown elements; each key must be an option of that field (a draft save refuses others);
  at most 500 entries.

## 4. Publish, restore and the registered digest

- **Publish** copies each option's draft `optionTranslations` onto its snapshot entry (inactive options included, as their labels are),
  drops entries for options no longer in the field's catalog, and writes no `optionTranslations`. Published translations are frozen with
  the version; a later draft never changes them.
- **Restore** rebuilds the draft's `optionTranslations` from the restored version's snapshot entries (and removes `translations` from
  the draft's snapshot entries), so draft → publish → restore → draft round-trips every translation exactly.
- **Serialization** is deterministic: translation maps are written with ordinal-sorted keys (language codes; option ids as lowercase
  `D` UUIDs), and the JSON encoder is pinned to `JavaScriptEncoder.Default` (every non-ASCII character and the HTML-sensitive ASCII
  characters escaped as `\uXXXX`). The registered layout digest (`layout-digest/v1`, SHA-256 of the canonical serialization) is computed
  only on the server; the client never computes it. Test vectors with Arabic and Devanagari texts (including ZWNJ/ZWJ) fix the exact
  bytes and digest (`C14FormsLayoutCodecTests`).
- **Authority registration (OD-C14-10 A):** translations do not enter the Authority's registered field entries; a translation-only
  change registers identical field entries (source labels and option labels), so field search approvals are preserved and keep binding to
  ids and the source snapshot. Translations and labels are inside the registered digest but **not verified at read time** until G21.
- **Comparison and publish impact (D9-9a):** translation changes are presentation changes with aspects `TitleTranslation`,
  `DescriptionTranslation`, `LabelTranslation`, `HelpTextTranslation`, `PlaceholderTranslation`, `OptionLabelTranslation` (each with
  `languageCode`; `subject` names the option for option labels) and `SourceLanguage`. The publish impact reports the draft's
  `sourceLanguage` and per-language completeness (`translatedTextCount` of `translatableTextCount`); publishing with missing translations
  is allowed (OD-C14-6 A). A translation-only change is publishable. Publishing a translation change is audited as
  `FORM_TRANSLATIONS_PUBLISHED` (languages and counts only, never text). Every refusal of the codec carries `LAYOUT_INVALID` with a
  reason sub-code and typed parameters (`docs/architecture/c14-handoff/be-forms-codes.md`).

## 5. Form names outside the layout

Form catalog names and descriptions are relational (`form_definitions.form_definition_name` / `form_definition_description` in
`name_source_language_code`) and are translated through `form_definition_translations` (map endpoint
`GET/PUT /api/v1/form-definitions/{formDefinitionId}/name-translations`, aggregate ETag `"{nameTranslationsRevision}"`, `If-Match`
required: 428 when missing, 412 when stale; soft removal; audited `FORM_DEFINITION_TRANSLATIONS_UPDATED` with language codes only).
Read responses that carry an authorized form name add `formNameSourceLanguage` and `formNameTranslations`
(`{ "<lang>": { "formDefinitionName": "…", "formDefinitionDescription": "…" | null } }`). These rows are unsigned; a BusinessDb rewrite is
not detected (G21 and the §11 #82 coverage inventory include them).
