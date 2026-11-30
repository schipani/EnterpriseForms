# Phase C14 WP-0 — English and French interface localization, multilingual forms and the G21 design

**Status (2026-11-30, C-225): PROPOSED DESIGN; not approved; owner decisions OD-C14-1…14 open (§9).**
- Written under the owner's C13 final-closure assignment of 2026-11-30 (§9 of that assignment: "C14 WP-0 design … do not merge").
- Corrected after one focused fresh-context AI design review (§14: no blocking, nine material findings, all incorporated); that is
  not an independent human review.
- **Baseline:** `main` `37e0d5dd` (C13 integrated, C-224).
- **What this is not:** an implementation, an approval, production readiness or acceptance of any earlier phase.

Normative sources:
- **CLAUDE.md §4E** (independent language, zone, date and number preferences; Use Default / Use Browser / Explicit; changes apply
  "immediately … and synchronize across tabs/devices"), **§4F** (ten supported languages; `LanguagePreferenceMode`; translation of form
  configuration UI strings only — form names/descriptions, section headings, field labels/help, built-in validation messages and dropdown
  option labels; designer-managed translations approved, published with the version, audited and frozen; fallback `preferred →
  regional/base match → en → stable safe source label`; never translate user-entered values, documents, search terms or audit text; no
  external translation service; `FORM_TRANSLATIONS_PUBLISHED`), **§4H** (authorized projections), **§4I** (long translated labels and
  200%/400% zoom must wrap), **§4G** (organization option availability — OD-C14-1).
- **CLAUDE.md §11** #43, #51, #52 (closed here) and #47–#50, #53–#55 (the catalog part, OD-C14-1).
- **ADR-PB-014** (WCAG 2.2 AA at 320/768/1440 px and 200%/400% zoom; WCAG 3.1.1/3.1.2 language of page and parts), **ADR-PB-006/007**
  (stable Problem Details codes, generated clients, one request coordinator), **ADR-ARCH-001** (feature ownership; `packages/ui` free of
  business dependencies), **ADR-PB-010** (no customer data to external processors).
- **Roadmap row C14** and **RM-3 (approved):** "G21: design in Phase C14, independent review in PRD-7"; exit "§11 #47–#55; G21 design
  accepted for review". **D9-9** (C-179): translations in comparisons (a), organization-disabled catalog values (b).

**Owner's C14 scope (assignment of 2026-11-30):** English and French application-interface localization plus multilingual forms, one
localization mechanism, reuse first, translated labels never security identifiers, no external translation service.

## 1. Baseline assessment (read-only, `main` `37e0d5dd`)

**Reused as is or extended (C8 M3):**
- Preferences: `user_preferences.language_preference_mode` / `language_code` with `ck_user_preferences_language` (migration
  `20261103054837_PhaseC8M3RegionalPreferences`), `organization_settings.default_language_code`, `INVALID_LANGUAGE` validation
  (`PreferenceHandlers.cs:78`, `RegionalSettingsHandlers.cs:79-81`), `GET/PUT /api/v1/me/preferences`, `GET/PUT
  /api/v1/organization/settings`, `GET /api/v1/catalog/languages`; the user and organization language pages.
- The ten-language typed code catalog (`RegionalCatalog.cs:88-100`, version `2026.11.1`).
- One client resolver `packages/ui/src/formatting.ts`: the mode chosen for each preference selects the source (Explicit → the stored
  code; BrowserDefault → the browser's first supported language; OrganizationDefault → the organization default; `en` when the chosen
  source yields nothing), lines 179-188; an active-settings store (`setActiveFormatting` / `subscribeFormatting`);
  `apps/web/src/app/FormattingSync.tsx` sets `document.documentElement.lang`.
- Code-keyed text: `packages/app-runtime/src/errors.ts` (≈109 titles keyed by Problem Details code), four feature text modules
  (`importText.ts`, `exportText.ts`, `comparisonText.ts`, `uploadText.ts`), ≈17 inline code→label maps; notifications stored as kind codes.
- The published layout (`FormVersions.LayoutJson`, codec `FormLayout.cs`, `CurrentSchemaVersion = 2`; strict client mirror
  `packages/form-renderer/src/layout.ts`), whose SHA-256 over the re-serialized layout is registered with the Authority at publication
  (`AuthorityRegistration.cs:76-87`).

**Server-produced English display text (must change for "one mechanism", §3.3):**
- ≈661 `BusinessException` sites with English `detail` (≈139 distinct inline codes; `INVALID_REQUEST` 145 sites, `LAYOUT_INVALID` 47,
  `VALIDATION_FAILED` 15 carry the actionable reason only in English).
- `AuditEventCatalog` (≈124 actions) with English names, descriptions and metadata labels rendered by the server
  (`AuditExplorerHandlers.cs:151, 240`); stored English `EventDescription` shown verbatim; `RecordAccessPanel.tsx:66` compares it to a
  literal.
- `RecordHistoryHandler.cs:145-180` returns English labels ("Edited", "Shared fields edited") and parses `Description.StartsWith("Restored
  version ")`.
- `RegionalCatalog` English names for countries, time zones, languages and presets.
- The search builder's field labels come from the Authority's registered English snapshot (`FieldSearchHandler.cs:61`).

**Display names outside the layout:** the relational, mutable `FormDefinitions.FormDefinitionName` is shown on ≈46 surfaces (the layout
`title` is not displayed anywhere); history, sharing, restore and record lists use the catalog `FieldDisplayName` / `OptionDisplayText`
(`historyModel.ts:62`, `EditShareDialog.tsx:58`, `options.ts:97,103`); relationship and child-form names are relational.

**Not present:** any i18n library or message catalog, French text, a literal-string lint rule, `dir` handling, `Accept-Language`, `.resx` /
`IStringLocalizer`, translation storage or keys in either layout codec, PG-036, French-locale tests, **cross-tab preference propagation**
(no `BroadcastChannel` or `storage` listener; `refetchOnWindowFocus` is false, `App.tsx:22`; preferences use a 60 s stale time).

**Integrity today (stated precisely):** the layout digest is registered at publication, but record reads parse `version.LayoutJson` from
BusinessDb without re-checking it (`VerifiedRecordReader.cs:221`); a BusinessDb rewrite of a published label is not detected at read time
today. The Authority's `PublishedFieldEntry` holds the English field label and option labels, and search approvals compare them
(`CommandPlanner.FieldSearch.cs:540-546`). Closing the read-time gap is the **G21** design (signed form-version metadata), which RM-3 places in
C14 (§3.9).

## 2. Invariants C14 must preserve

1. **Stored data is never translated or altered by language** (§4F): field values, narratives, documents, extracted content, search
   terms, audit evidence text and identifiers stay as entered; language changes presentation only.
2. **Translated text is never an identifier.** Field, option, section, group, relationship and form identity stay the stable ids; no
   authorization, search predicate or approval, rule, dependency, export key, audit action, history classification or comparison matches
   on a label in any language. Option selections persist `FieldOptionId`.
3. **Published translations are immutable** and frozen with the version; restoring a version reproduces its texts in every language;
   changes become visible only by publishing (audited `FORM_TRANSLATIONS_PUBLISHED`).
4. **No external translation service** and no machine translation at runtime (ADR-PB-010).
5. **Fallback is visible and correctly marked:** a missing translation shows the source text — never an empty label, a key or another
   element's text — and carries the **source language** in `lang` (WCAG 3.1.2).
6. **Projections first:** translations travel on the element they translate, so the existing authorized projections (§4H) remove them with
   that element; no key, count or text of an unauthorized field, option or section survives in a record layout, an export layout entry or
   a search builder payload.
7. **One localization mechanism:** client catalogs for all display text, servers return codes and parameters (§3.3).
8. **Accessibility:** longer French text wraps in the four-column grid at every breakpoint and zoom; no clipped meaning.

## 3. Design

### 3.1 One interface localization mechanism (reuse first)

- **`packages/i18n`** (platform, no business dependency): typed catalogs and a small runtime. Each feature owns
  `features/<feature>/i18n/{en,fr}.ts`; shell, shared components and error messages live in `packages/i18n/src/catalogs/{en,fr}`. `en` is the
  catalog source; the `fr` catalog must have exactly the `en` keys (a type error otherwise).
- **Messages:** plain strings with named parameters and plurals via `Intl.PluralRules` (French `many` mapped to `other`); dates and numbers
  are formatted by the existing formatter **in the rendered language** (the `longDate` path at `formatting.ts:271` uses the preference
  language today and changes to the rendered language, so no German month names appear in an English interface). No HTML in messages.
- **Runtime:** `t(key, params)` / `useText()` read the **rendered language** from the existing formatting store: `fr` when the resolved
  preference is `fr` or `fr-*`, else `en` (the eight other catalog languages fall back to English, I-C14-2). `document.documentElement.lang`
  is the rendered language. Language, zone, date and number stay one resolver and one store.
- **Cross-tab and cross-device propagation (new; §4E):** after a successful preference save the tab posts on a `BroadcastChannel`
  (`ef-preferences`, organization-scoped message carrying only the revision); other tabs invalidate and refetch the preferences query;
  preferences also refetch on window focus. Other devices pick the change up on their next focus or within the stale time.
- **Pre-sign-in and error pages:** rendered in the browser-matched language (no preference is known yet).
- **Migration of existing text:** the text modules and `errors.ts` become catalog entries keyed by the same codes; inline maps move to
  their feature catalogs; JSX literals move to catalogs. A custom ESLint rule (scoped to `apps/web/src` and `packages/*/src`, tests
  excluded) refuses user-visible string literals in JSX text and in `aria-*`, `title`, `placeholder`, `alt` and `label` props.
- **Mechanism choice:** OD-C14-2 (recommended: in-house typed catalogs, no dependency).
- **Platform Console** stays English in C14 (I-C14-3).

### 3.2 French interface text

- Canadian French conventions (non-breaking spaces before `:`, `;`, `?`, `!`; « guillemets ») in a `fr` catalog that also serves `fr-FR`.
- **Authoring:** OD-C14-9 (recommended: Claude Code drafts the French in the implementation PR as Development/Test text; a human
  French-language review is mandatory before any production use, assigned to C19; no translation service is called).
- A glossary (`packages/i18n/GLOSSARY.md`) fixes recurring terms.

### 3.3 Server-produced text: codes and parameters, rendered by the client

- **Problem Details:** every code gets `en` and `fr` titles. For user-correctable errors (`INVALID_REQUEST`, `LAYOUT_INVALID`,
  `VALIDATION_FAILED` and the record-write refusals) the server adds a `reason` extension (a stable sub-code, e.g. `LABEL_TOO_LONG`,
  `UNKNOWN_FIELD`, `REQUIRED_VALUE_MISSING`) with typed parameters (`fieldKey`, `maxLength`, …); the client renders the reason from the
  catalogs. Where no reason message exists the English `detail` is still shown (marked `lang="en"`) so no actionable information is lost
  (OD-C14-12). A source-scan test lists every inline error code and reason (including codes passed through from the Authority) and fails
  when one lacks `en` or `fr` messages.
- **Audit:** the server returns action codes and safe metadata keys (no English names or labels); the client renders action names,
  descriptions and metadata labels from per-action catalog entries; stored `EventDescription` stays evidence and is shown only as a fallback
  (marked `lang="en"`). Shared edits get a metadata flag (`sharedEdit`, `UpdateFormRecordHandler.cs:161`) instead of being told apart by
  English text; `RecordAccessPanel` compares action codes.
- **Record history:** `RecordHistoryHandler` returns `changeKind` codes (`Edited`, `SharedEdited`, `Restored` with `restoredFromVersion`)
  instead of English labels and description parsing.
- **Regional catalog names:** countries and languages through `Intl.DisplayNames` in the rendered language (browser data, no service),
  time zones through the formatter's generic zone names plus the IANA id, presets from catalog messages; the server keeps codes.
- **Search builder labels:** from the projected layout of the selected version (translated), with the Authority snapshot label as the
  fallback; approvals still bind to ids and the registered snapshot (§3.9).
- **No server-side localization** (`IStringLocalizer`, `Accept-Language`) in C14 (OD-C14-3).

### 3.4 Multilingual forms (PG-036; layout schema version 3)

- **Where translations live:** on the element they translate, inside the layout JSON — the mutable draft (`FormDrafts.LayoutJson`) and
  the frozen published snapshot (`FormVersions.LayoutJson`). This reuses draft revisions, optimistic concurrency, publish, the semantic diff,
  restore and version history; removing an element removes its translations; restoring a version restores them. It drops the per-entry
  `TranslationRevision` and author of a relational `FormTranslationEntries` model; the draft-save audit and the publish diff record who
  changed what (OD-C14-4).
- **Schema v3** (server `FormLayout.cs`, client zod, both strict):
  - root: `sourceLanguage` (`en` or `fr`, default `en`; OD-C14-13) and `titleTranslations: { "<lang>": "…" }`;
  - section: `translations: { "<lang>": { "title": "…", "description": "…" } }` (repeating sections included);
  - field element: `translations: { "<lang>": { "label": "…", "helpText": "…", "placeholder": "…" } }`;
  - related-form list element: `translations: { "<lang>": { "label": "…" } }`;
  - option snapshot entry: `translations: { "<lang>": "…" }`;
  - each translation entry may carry `sourceDigest` (SHA-256 of the source text when translated) so the designer can flag "source changed"
    without clearing the translation.
- **No `messages` map:** validation messages are built-in interface messages (catalogs), not layout text; the layout has no message
  strings to translate.
- **Validation:** a translation language must be in the form's allowed set (OD-C14-5) and differ from `sourceLanguage`; each text obeys
  the source limits (200 characters for titles, labels and option labels; 1 000 for descriptions and help; the root title gains the
  200 limit), refuses `<`, control characters and bidi/format characters (Unicode category Cf); empty strings are refused (omit instead).
- **Serialization and digest:** translation maps serialize with ordinal-sorted keys (as `OptionFilter` does with `SortedDictionary`), so
  the registered digest is deterministic. From C14 on, every draft save and publish writes `layoutSchemaVersion: 3` (the existing stamping in
  `FormDesignerHandlers.cs:1245, 1365`, `VersionComparison.cs:33` and the client's `layout.ts:189` move to 3); readers keep v1 and v2;
  older published snapshots are never rewritten.
- **Rendering:** the renderer receives the authorized projection and, per text, shows the rendered language's translation or the source
  text; fallback fragments carry `lang` = `sourceLanguage`. Option order, defaults, rules and dependent lists work on ids. Historical
  versions render with their frozen texts.
- **Designer PG-036** (`/app/designer/:formDefinitionId/translations`, `form-designer`): source beside translation for each text,
  per-language completeness, filters for missing and source-changed entries, keyboard editing, save with the draft revision (409 on
  conflict), preview of the renderer in the chosen language at the three widths. A translation-only change makes the draft publishable.
- **Publish:** the impact report adds per-language completeness; publishing with missing translations is allowed unless OD-C14-6 says
  otherwise; the semantic diff and the comparison page show translation changes (**D9-9a**); `FORM_TRANSLATIONS_PUBLISHED` (new catalogued
  action) records languages and counts only.
- **Authorization:** the same form design authority as the layout (OD-C14-7).

### 3.5 Names outside the layout (forms, fields, options, relationships)

§4F requires form names and descriptions to be translatable, and several surfaces show relational catalog names. Options (OD-C14-11):
- **A (recommended, no migration):** surfaces that have a version context (record view and edit, history, sharing, restore, record lists
  per form, search builder) show the version's layout texts in the rendered language (layout title for the form name, element labels and
  option snapshot labels), falling back to the relational names; catalog-only surfaces (form catalog, designer lists, administration) keep
  the relational name, shown with `lang` = the form's source language.
- **B:** relational per-language display names for form definitions, fields, options and relationships (new tables, a migration, and their
  own audit and integrity coverage).

### 3.6 Language behaviour and fallback

Interface: rendered language as in §3.1. Forms: the same rendered language; per text, translation or source. MO-2 (organization switching,
not built) must re-resolve the language with the new organization's default (recorded as an MO-2 criterion, like C-219).

### 3.7 Exports, imports, search, comparisons

- **Exports (C12):** invariant and deterministic — column ids plus source labels; the manifest records `labelLanguage` = the form's
  source language (OD-C14-8). The export's embedded projected layout carries translations only of exported, authorized elements (they
  travel with their elements; AC-C14-09). Imports (C13) map by keys and ids, unaffected.
- **Search:** predicates, facets, sorting and approvals use ids and typed values; labels are presentation (§3.3).
- **Comparisons (C9 M2):** D9-9a.

### 3.8 Accessibility and layout

`lang` on `<html>` and on every fallback fragment; French length exercised in Playwright at 320/768/1440 px and 200%/400% zoom on the
shell, the record form, PG-036 and every migrated page; no horizontal scrolling; no clipped labels. Right-to-left is out of scope (I-C14-4).

### 3.9 G21 design (RM-3; design only, implementation later)

C14 delivers the **G21 design document** (independent review in PRD-7, as RM-3 approved): signed form-version metadata and option
catalogs, including read-time verification of a published version's layout digest (closing the `VerifiedRecordReader.cs:221` gap for
labels and translations), how translations enter the registered metadata, and the signed catalog structure §4G will need. Whether
translations join the Authority's `PublishedFieldEntry` now is OD-C14-10 (if they do, a translation-only publish invalidates search
approvals of that form; if not, approvals keep binding to ids and the source snapshot and translations are protected only once G21 read
verification exists).

### 3.10 Feature ownership

| Owner | Owns in C14 |
|---|---|
| `packages/i18n` (new, platform) | catalog types, runtime, plural rules, shared catalogs, glossary, lint rule, cross-tab channel helper |
| each feature | its `i18n/{en,fr}.ts` |
| `form-designer` | PG-036, completeness, D9-9a |
| `FormDefinitions` (backend) | layout v3 codec, validation, publish impact, `FORM_TRANSLATIONS_PUBLISHED` |
| `packages/form-renderer` | v3 client schema, per-text selection, `lang` marking |
| `Audit`, `FormRecords` (backend) | action codes and metadata keys only; history `changeKind`; reason sub-codes |
| `SecurityOperations` / security docs | G21 design document |

## 4. Security and privacy review

- Translations are designer-authored presentation metadata under design authority, with label validation plus Cf/bidi refusal and
  XSS-safe rendering; no executable content, URLs or expressions.
- Translations are nested under the elements they translate, so every existing projection (record views, partial readers
  `GetFormRecordHandler.cs:103`, export layouts `ExportGenerationService.cs:578-582`) removes them with their element; tests prove no
  unauthorized key survives.
- Integrity: translations are inside the registered layout digest, but reads do not yet verify it (§1); G21 (§3.9) is the remedy, OD-C14-10
  the interim choice. No translation is used for authorization, approvals or matching.
- No customer content is sent anywhere; the French interface text is repository content.

## 5. Schema and API

- **No database migration** under OD-C14-11 A (B adds one).
- **Layout schema v3** in both codecs; `docs/dynamic-forms/` layout documentation updated.
- **API:** Problem Details `reason` extension (additive, open schema); audit explorer and record history responses add codes (history adds
  `changeKind`) and drop server-rendered English labels (the generated client changes; the web app is the only consumer).
- **Audit catalog:** `FORM_TRANSLATIONS_PUBLISHED`.

## 6. Acceptance criteria

| AC | Criterion | Verified by |
|---|---|---|
| AC-C14-01 | Explicit `fr`, BrowserDefault with a `fr-CA` browser and OrganizationDefault with organization `fr` each render the shell and every in-scope page in French without reload; any other language renders English; pre-sign-in and error pages follow the browser | Playwright (three modes), vitest |
| AC-C14-02 | A preference change in one tab applies in the user's other open tabs within seconds, and on another device at its next focus | Playwright (two pages), vitest |
| AC-C14-03 | `fr` has exactly the `en` keys; no in-scope literal remains (lint); every inline server error code, reason and Authority pass-through code has `en` and `fr` messages | typecheck, ESLint, source-scan test |
| AC-C14-04 | User-correctable errors show a French reason with parameters; otherwise the English detail is shown, marked `lang="en"` | contract, vitest |
| AC-C14-05 | `<html lang>` is the rendered language; every fallback fragment carries the source language | vitest, Playwright DOM checks |
| AC-C14-06 | Audit, history, regional catalog and search-builder texts render in French from codes; no component or server path classifies by display text | vitest, contract, Playwright |
| AC-C14-07 | A designer adds French translations for title, sections (incl. repeating), labels, help, placeholders, related-form lists and option labels; invalid, unknown, same-as-source or Cf-containing entries are refused; saving is revision-checked; a translation-only change is publishable | contract, Stage B |
| AC-C14-08 | Publishing freezes translations; later drafts do not alter the published version; restoring reproduces them; v3 serialization is deterministic and the registered digest is stable across re-serialization | contract, Stage B |
| AC-C14-09 | Partial readers, shared editors and export layout entries contain no translation key, text or count of an unauthorized field, option or section | contract, Stage B |
| AC-C14-10 | The renderer shows translations or source text for current and historical versions, repeating sections and related-form lists; stored rows, option ids and rule outcomes are identical across languages | vitest, Playwright, Stage B |
| AC-C14-11 | Publish impact shows per-language completeness; the semantic diff and comparison page show translation changes (D9-9a); `FORM_TRANSLATIONS_PUBLISHED` is audited without text | contract, vitest, Stage B |
| AC-C14-12 | Search approvals behave as OD-C14-10 decides for a translation-only publish (preserved, or invalidated and re-approval required) | contract, Stage B |
| AC-C14-13 | No user-entered value, document, search term or audit evidence text is translated or altered; export output is unchanged by the requester's language | contract, Stage B |
| AC-C14-14 | v1 and v2 layouts still read and render; new saves and publishes write v3 | contract (both codecs), vitest |
| AC-C14-15 | French pages pass axe with no horizontal scrolling at 320/768/1440 px and 200%/400% zoom; PG-036 is keyboard-operable | Playwright |
| AC-C14-16 | The G21 design document is complete and accepted for independent review (RM-3) | owner review |
| AC-C14-17 | Manual French-language review; NVDA/VoiceOver on French pages | **C19 (manual)** |

## 7. Interpretations recorded (not owner decisions; the owner may overrule)

- **I-C14-1:** "French" means Canadian French conventions in a `fr` catalog that also serves `fr-FR` browsers.
- **I-C14-2:** the eight other catalog languages stay selectable preferences and fall back to English (interface) or the source text (forms).
- **I-C14-3:** the Platform Console stays English in C14.
- **I-C14-4:** right-to-left (Arabic) is out of scope; selecting Arabic keeps an English, left-to-right interface.
- **I-C14-5:** designer-authored translations are presentation metadata, not machine translation; no suggestion feature.

## 8. Technical defaults

Message keys `feature.area.name`; ≤ 1 000 entries per catalog file; `Intl.PluralRules` with `many`→`other`; translation limits equal the
source limits; the lint rule is an error for every in-scope directory by the end of the implementation PR.

## 9. Owner decisions

| ID | Decision | Options | Recommendation |
|---|---|---|---|
| OD-C14-1 | **Scope split** of the roadmap row | **A** C14 = interface localization (EN/FR), multilingual forms (PG-036), D9-9a **and the G21 design (RM-3 unchanged)**; the §4F/§4G organization catalog work (PG-044 availability policies, PG-045 dependent mappings, subdivisions, D9-9b, the G21 implementation for catalogs) becomes **C14b** with its own WP-0. **B** everything in one C14 PR. **C** A without the G21 design (changes the approved RM-3 timing) | **A** (the owner's stated C14 scope; §11 #43/#51/#52 close here, #47–#50/#53–#55 in C14b; RM-3 kept) |
| OD-C14-2 | Interface mechanism | **A** in-house typed catalogs. **B** FormatJS `react-intl` (≈30 kB gz). **C** i18next | **A** (compile-time completeness, store reuse) |
| OD-C14-3 | Server display text | **A** codes and parameters everywhere, client catalogs render (§3.3). **B** server localization with `Accept-Language` for server-produced text | **A** (one mechanism) |
| OD-C14-4 | Translation storage | **A** nested in draft and published layout JSON (v3). **B** relational `FormTranslationEntries` plus a frozen snapshot | **A** (reuses revisions, publish, restore, diff and the digest; loses per-entry revision/author, covered by the draft and publish audit) |
| OD-C14-5 | Form translation languages | **A** English and French only. **B** any of the ten catalog languages | **A** |
| OD-C14-6 | Publishing with missing translations | **A** allowed, completeness shown. **B** an organization setting may require completeness | **A** (B is a new policy; C14b) |
| OD-C14-7 | Who edits translations | **A** form design authority. **B** a separate translation permission (new Authority relation) | **A** |
| OD-C14-8 | Export labels | **A** invariant source labels, `labelLanguage` recorded. **B** translated headers as an export option | **A** |
| OD-C14-9 | French interface text authoring | **A** Claude Code drafts it (Dev/Test), mandatory human review before production (C19). **B** the owner supplies it | **A** |
| OD-C14-10 | Translations in the Authority's registered field entries | **A** not now: approvals keep binding to ids and the source snapshot; translations rely on the layout digest and G21 read verification. **B** include them: a translation-only publish invalidates the form's search approvals | **A** (B forces re-approval for wording changes; G21 closes the integrity gap for both) |
| OD-C14-11 | Names outside the layout | **A** version texts where a version context exists, relational names elsewhere (§3.5). **B** relational per-language display names (migration) | **A** |
| OD-C14-12 | Error reasons | **A** reason sub-codes for user-correctable errors, English detail fallback marked `lang="en"`. **B** reason sub-codes for every error | **A** |
| OD-C14-13 | Form source language | **A** per-form `sourceLanguage` (`en` or `fr`), translations into the other. **B** English source always | **A** (Quebec organizations design in French) |
| OD-C14-14 | Cross-tab propagation | **A** `BroadcastChannel` plus refetch on focus. **B** refetch on focus only | **A** (§4E "synchronize across tabs") |

## 10. Implementation work packages (one consolidated implementation PR)

| WP | Content | Estimate (Claude Code actual time: best / expected / worst) |
|---|---|---|
| WP1 | `packages/i18n` runtime, store reuse, rendered-language `lang`, plural mapping, `longDate` fix, cross-tab channel, lint rule, glossary | 2 / 3 / 5 h |
| WP2 | Text migration and French for the shell, shared components, `errors.ts` and every in-scope feature (≈140 files, ≈2 000 messages) | 6 / 10 / 16 h |
| WP3 | Server display text to codes: Problem Details reasons (designer and record paths), audit codes and metadata keys, history `changeKind`, regional names via `Intl.DisplayNames`, search-builder labels; source-scan coverage test | 3 / 5 / 8 h |
| WP4 | Layout schema v3 (both codecs, validation, deterministic serialization, stamping), publish impact, diff, audit action, renderer selection and `lang` marking, names via version texts (§3.5 A) | 4 / 6 / 9 h |
| WP5 | PG-036 translations view, completeness, source-changed flags, preview, D9-9a | 3 / 4.5 / 7 h |
| WP6 | G21 design document (§3.9) | 1.5 / 2.5 / 4 h |
| WP7 | Verification (§11) with corrections and records | 4 / 6 / 10 h |
| | **Total** | **23.5 / 37 / 59 h** |

Assumes OD-C14-1 A, 2 A, 3 A, 4 A, 5 A and 11 A; OD-C14-1 B roughly doubles the total; OD-C14-11 B adds ≈4–6 h.

## 11. Required targeted verification (in the implementation assignment)

- Typecheck (completeness), ESLint (literal rule), vitest (resolver, runtime, plurals, rendered-language dates, cross-tab, renderer
  selection and `lang`, PG-036), contract tests (v1/v2/v3 codecs both sides, refusals incl. Cf, deterministic serialization and digest,
  publish freeze, impact, diff, audit, projection non-disclosure, reason sub-codes, history codes, source-scan coverage), architecture tests
  (`packages/i18n` boundaries).
- Playwright: a French suite over the in-scope pages and PG-036 at 320/768/1440 px and 200%/400% zoom with axe, the three preference modes,
  two-tab propagation; the existing English specs as regression (they assert English text and must keep passing in English).
- Focused Stage B (release-testing authorization, C-131; fresh isolated stack): publish with translations, restore, historical rendering,
  partial-reader and export-layout non-disclosure, stored values identical across languages, audit event, Authority registration of a v3
  version, search-approval behaviour per OD-C14-10.

## 12. Production and later-milestone dependencies

C19 manual French-language review and NVDA/VoiceOver on French pages (AC-C14-17); C14b for §4G policies, PG-044/045, subdivisions, D9-9b and
the catalog part of G21; PRD-7 independent review of the G21 design; MO-2 organization switching (language re-resolution criterion); other
languages and right-to-left support in later phases.

## 13. Risks

- **Volume:** WP2/WP3 touch most screens and several server responses; controlled by the lint rule, the completeness type check, the
  source-scan test and the English Playwright regression.
- **French quality:** AI-drafted text can be wrong; glossary and mandatory human review (OD-C14-9).
- **Length:** longer French text in dense tables and cards; five-size axe and overflow checks.
- **Schema evolution:** v3 stays readable later; v1/v2 readers stay.
- **Integrity gap until G21 is implemented:** published labels and translations are not verified at read time (pre-existing for labels).

## 14. Focused AI design review (C-225; one Claude Code subagent, fresh read-only context; not an independent human review)

Result: **no blocking finding; nine material findings, all incorporated in this version.**
- **M1** a root translations map would survive projections and disclose unauthorized ids → translations nested on their elements
  (§3.4, inv. 6, AC-C14-09).
- **M2** integrity coverage overstated; G21 moved out of C14 contrary to RM-3 → precise statement (§1, §4), G21 design kept in C14 (§3.9,
  WP6), OD-C14-10.
- **M3** server-produced English text missing from the inventory (audit catalog, record history, regional names, search labels) → §1,
  §3.3, WP3, OD-C14-3 widened.
- **M4** actionable English details lost for French users → reason sub-codes and marked fallback (§3.3, AC-C14-04, OD-C14-12).
- **M5** form names and catalog labels uncovered → §3.5, OD-C14-11.
- **M6** source language assumed English → `sourceLanguage` (§3.4, OD-C14-13).
- **M7** `messages` map translated nonexistent text; group ids misplaced → removed; repeating groups via section translations.
- **M8** cross-tab synchronization claimed but absent → designed (§3.1, AC-C14-02, OD-C14-14).
- **M9** acceptance criteria and estimates incomplete → ACs added; estimate raised to 23.5 / 37 / 59 h.
- Minors incorporated: resolver description corrected; root title limit; Cf/bidi refusal; v3 stamping rule and sorted serialization;
  source-changed digest; French `many` plural; rendered-language long dates; removal prunes translations by nesting; shared-edit metadata
  flag; source-scan instead of assembly enumeration for error codes.
- The review loop stops here (one design review, as assigned); the corrections themselves were not reviewed again.
