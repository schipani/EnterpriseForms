# Phase C14 WP-0 — English and French interface localization, multilingual forms and the G21 design

**Status (2026-11-30, C-227): DESIGN AMENDED WITH THE OWNER'S DECISIONS; owner decisions OD-C14-1…15 approved (§9); one conflict for the
owner open (CF-C14-1, §9.1); design integration subject to the owner's conditions; not implemented.**
- Proposed under C-225; the owner's decisions of 2026-11-30 ("C13 residual closure and C14 parallel implementation", §3–§11) are
  incorporated here (C-227). C13 residual decisions are recorded separately as C-226.
- Corrected after one focused fresh-context AI design review (§14: no blocking, nine material findings, all incorporated); the amendments
  of C-227 receive their own AI delta review. Neither is an independent human review.
- **Baseline:** `main` `37e0d5dd` (C13 integrated, C-224); `main` `cf2ea920` adds records only.
- **What this is not:** an implementation, production readiness, human translation approval or acceptance of any earlier phase.

Normative sources:
- **CLAUDE.md §4E** (independent language, zone, date and number preferences; Use Default / Use Browser / Explicit; changes apply
  "immediately … and synchronize across tabs/devices"), **§4F** (ten supported languages; `LanguagePreferenceMode`; translation of form
  configuration UI strings only — form names/descriptions, section headings, field labels/help, built-in validation messages and dropdown
  option labels; designer-managed translations approved, published with the version, audited and frozen; fallback `preferred →
  regional/base match → en → stable safe source label`; never translate user-entered values, documents, search terms or audit text; no
  external translation service; `FORM_TRANSLATIONS_PUBLISHED`), **§4H** (authorized projections), **§4I** (long translated labels and
  200%/400% zoom must wrap; tab order equals source order; no CSS `order`), **§4G** (organization option availability — C14b).
- **CLAUDE.md §11** #43, #51, #52 (closed in C14) and #47–#50, #53–#55 (closed in C14b, OD-C14-1).
- **ADR-PB-014** (WCAG 2.2 AA at 320/768/1440 px and 200%/400% zoom; WCAG 3.1.1/3.1.2 language of page and parts;
  `PB14_REPRESENTATIVE_SCREEN_CONTRACTS.md` designer contract: "multilingual long labels/RTL support where required"), **ADR-PB-006/007**
  (stable Problem Details codes, generated clients, one request coordinator), **ADR-ARCH-001** (feature ownership; `packages/ui` free of
  business dependencies), **ADR-PB-010** (no customer data to external processors).
- **Roadmap rows C14 and C14b** (§12) and **RM-3 (approved):** "G21: design in Phase C14, independent review in PRD-7". **D9-9** (C-179):
  translations in comparisons (a, C14), organization-disabled catalog values (b, C14b).

**Owner's C14 scope (decisions of 2026-11-30):** a consistently bilingual (English/French) application interface **including the Platform
Console**; multilingual form content in **the ten supported languages**, with right-to-left presentation for Arabic form content; translated
form names and descriptions wherever they are shown; every user-facing error reason in English and French; a form display language
selectable independently of the interface language; one minimal in-house localization mechanism; reuse first; translated text never a
security identifier; no external or automatic translation.

## 1. Baseline assessment (read-only, `main` `37e0d5dd`)

**Reused as is or extended (C8 M3):**
- Preferences: `user_preferences.language_preference_mode` / `language_code` with `ck_user_preferences_language` (migration
  `20261103054837_PhaseC8M3RegionalPreferences`), `organization_settings.default_language_code`, `INVALID_LANGUAGE` validation
  (`PreferenceHandlers.cs:78`, `RegionalSettingsHandlers.cs:79-81`), `GET/PUT /api/v1/me/preferences`, `GET/PUT
  /api/v1/organization/settings`, `GET /api/v1/catalog/languages`; the user and organization language pages.
- The ten-language typed code catalog (`RegionalCatalog.cs:88-100`, version `2026.11.1`): `en`, `fr`, `es`, `it`, `zh-Hans`, `de`, `pt`,
  `ar`, `hi`, `ru`.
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
  `VALIDATION_FAILED` 15 carry the actionable reason only in English). A regex scan of `main` `cf2ea920` found ≥551 sites with a literal
  code across 135 codes in 83 files (a lower bound).
- `AuditEventCatalog` (≈124 actions; ≈459 English phrases) with English names, descriptions and metadata labels rendered by the server
  (`AuditExplorerHandlers.cs:151, 240`); stored English `EventDescription` shown verbatim; `RecordAccessPanel.tsx:66` compares it to a
  literal.
- `RecordHistoryHandler.cs:145-180` returns English labels ("Edited", "Shared fields edited") and parses `Description.StartsWith("Restored
  version ")`.
- `RegionalCatalog` English names for countries, time zones, languages and presets (≈40).
- The search builder's field labels come from the Authority's registered English snapshot (`FieldSearchHandler.cs:61`).
- The Platform Console's errors come from the Authority's platform-operator API (`AuthorizationAuthority.Api/Features/PlatformOperators`)
  as codes; the Console maps them to English in `apps/platform-console/src/app/errors.ts` (111 lines).

**Interface text inventory (regex scan of `main` `cf2ea920`, indicative):** 252 ts/tsx files (152 tsx) and 52 `*Page.tsx` (42 web, 10
Console); ≈965 JSX text literals, ≈105 literal `aria-*` attributes, ≈1 000 other attribute literals, ≈1 971 sentence-like string literals;
largest areas `form-designer`, `sharing`, `form-records`, `imports`, `jobs`, `support`, `security-operations`, `identity`, `organizations`.

**Platform Console inventory (`src/frontend/apps/platform-console`, a separate website, own origin and cookie, no business packages; uses
`@enterpriseforms/ui` and `@enterpriseforms/design-tokens`):**
- Ten pages: `SignInPage`, `ApprovalsPage`, `ReviewPage`, `OrganizationsPage` (with `OrganizationDetailPage`), `OnboardingQueuePage`,
  `OnboardingNewPage`, `OnboardingDetailPage`, `RecoveryQueuePage`, `RecoveryNewPage`, `RecoveryDetailPage` (≈3 480 lines).
- Shared Console components and modules: `RecoveryMemberPicker`, the shell `app/App.tsx` (navigation, session banner), `app/session.tsx`
  (session messages), `app/errors.ts` (code → English), `app/format.ts` (times and request items), `app/router.ts`; shared
  `@enterpriseforms/ui` components.
- No preference store: Console operators are platform identities without `user_preferences`.

**Display names outside the layout:** the relational, mutable `FormDefinitions.FormDefinitionName` / `FormDefinitionDescription` are shown
on ≈46 surfaces (the layout `title` is not displayed anywhere); history, sharing, restore and record lists use the catalog
`FieldDisplayName` / `OptionDisplayText` (`historyModel.ts:62`, `EditShareDialog.tsx:58`, `options.ts:97,103`); relationship and child-form
names are relational.

**Not present:** any i18n library or message catalog, French text, a literal-string lint rule, `dir` handling, `Accept-Language`, `.resx` /
`IStringLocalizer`, translation storage or keys in either layout codec, PG-036, French-locale tests, **cross-tab preference propagation**
(no `BroadcastChannel` or `storage` listener; `refetchOnWindowFocus` is false, `App.tsx:22`; preferences use a 60 s stale time).

**Integrity today (stated precisely):** the layout digest is registered at publication, but record reads parse `version.LayoutJson` from
BusinessDb without re-checking it (`VerifiedRecordReader.cs:221`); a BusinessDb rewrite of a published label is not detected at read time
today. The Authority's `PublishedFieldEntry` holds the source-language field label and option labels, and search approvals compare them
(`CommandPlanner.FieldSearch.cs:540-546`). Closing the read-time gap is the **G21** design (signed form-version metadata), which RM-3 places
in C14 (§3.9). Until G21 is implemented and verified, neither labels nor translations are verified at read time.

## 2. Invariants C14 must preserve

1. **Stored data is never translated or altered by language** (§4F): field values, narratives, documents, extracted content, search
   terms, audit evidence text and identifiers stay as entered; language changes presentation only.
2. **Translated text is never an identifier.** Field, option, section, group, relationship and form identity stay the stable ids; no
   authorization, search predicate or approval, rule, dependency, export key, audit action, history classification, error classification or
   comparison matches on a label or message in any language. Option selections persist `FieldOptionId`.
3. **Published translations are immutable** and frozen with the version; restoring a version reproduces its texts in every language;
   changes become visible only by publishing (audited `FORM_TRANSLATIONS_PUBLISHED`).
4. **No external translation service** and no machine or automatic translation at runtime (ADR-PB-010); no protected data leaves the
   platform for translation.
5. **Fallback is visible and correctly marked:** a missing translation shows the source text — never an empty label, a key or another
   element's text — and carries the **source language** in `lang` and its direction in `dir` (WCAG 3.1.2).
6. **Projections first:** translations travel on the element they translate, so the existing authorized projections (§4H) remove them with
   that element; no key, count or text of an unauthorized field, option or section survives in a record layout, a preview, a translation
   map, an export layout entry or a search builder payload.
7. **One localization mechanism:** client catalogs for all interface text (web application and Platform Console); servers (business API
   and Authority) return codes and safe parameters (§3.3).
8. **Accessibility:** longer French text and every form language wrap in the four-column grid at every breakpoint and zoom; no clipped
   meaning; right-to-left form content keeps tab order equal to source order.
9. **Language independence:** the interface language and the form display language are resolved and selected independently (§3.6);
   neither changes stored values, ids, authorization, search or audit semantics.

## 3. Design

### 3.1 One interface localization mechanism (approved: OD-C14-2 A; minimal, reuse first)

- **`packages/i18n`** (platform, no business dependency, usable by the web app and the Platform Console): typed catalogs and a small
  runtime. Each feature owns `features/<feature>/i18n/{en,fr}.ts`; the Console owns `apps/platform-console/src/i18n/{en,fr}.ts`; shell,
  shared components and error messages live in `packages/i18n/src/catalogs/{en,fr}`. `en` is the catalog source; the `fr` catalog must have
  exactly the `en` keys (a type error otherwise).
- **Capabilities — exactly these, no general-purpose framework:** typed message keys; typed safe parameters (parameter names and types
  derived from the `en` message, checked at compile time; a source-scan test checks that `en` and `fr` use the same parameter set);
  English/French catalog parity; named-parameter interpolation (values inserted as text, never HTML); pluralization where a message needs it,
  via `Intl.PluralRules` (French `many` mapped to `other`); dates and numbers through the existing formatter **in the rendered language**
  (the `longDate` path at `formatting.ts:271` changes from the preference language to the rendered language); explicit fallback (§3.6);
  `lang` and `dir` metadata helpers; cross-tab synchronization; automatic coverage enforcement (§7).
- **Mechanical migratability:** catalogs are flat `key → string` maps with `{name}` parameters and a separate plural form object; they
  convert mechanically to FormatJS or i18next messages if a later phase needs a library. No ICU parser, extraction CLI or provider is added.
- **Runtime:** `t(key, params)` / `useText()` read the **rendered interface language** from the existing formatting store: `fr` when the
  resolved preference is `fr` or `fr-*`, else `en` (the eight other preference languages fall back to the English interface, §4F chain).
  `document.documentElement.lang` is the rendered interface language and `dir` is `ltr`. Language, zone, date and number stay one resolver
  and one store.
- **Cross-tab and cross-device propagation (OD-C14-14 A; §4E):** after a successful preference save the tab posts on a `BroadcastChannel`
  (`ef-preferences`, organization-scoped message carrying only the revision); other tabs invalidate and refetch the preferences query;
  preferences also refetch on window focus. Other devices pick the change up on their next focus or within the stale time.
- **Platform Console (owner decision §4):** the same package and catalog format. Console operators have no preference record, so the
  Console's rendered language is an explicit Console language choice (English or French, a non-sensitive code kept in `localStorage`, shown
  in the Console header) or else the browser's first matching language, else English; the same channel propagates it across Console tabs.
  Console error codes from the Authority platform-operator API are rendered from the Console catalog; the Authority returns codes only.
- **Pre-sign-in and error pages:** rendered in the browser-matched language (no preference is known yet).
- **Migration of existing text:** the text modules, `errors.ts` (web and Console) become catalog entries keyed by the same codes; inline
  maps move to their feature catalogs; JSX literals move to catalogs. A custom ESLint rule (scoped to `apps/web/src`,
  `apps/platform-console/src` and `packages/*/src`, tests excluded) refuses user-visible string literals in JSX text and in `aria-*`,
  `title`, `placeholder`, `alt` and `label` props.

### 3.2 French interface text

- Canadian French conventions (non-breaking spaces before `:`, `;`, `?`, `!`; « guillemets ») in a `fr` catalog that also serves `fr-FR`.
- **Authoring (OD-C14-9 A):** Claude Code drafts the French in the implementation PR as **Development/Test text**; a human Canadian French
  language review is mandatory before any production use (C19). No human translation approval is claimed by C14; no translation service is
  called.
- A Canadian French terminology glossary (`packages/i18n/GLOSSARY.md`) fixes recurring enterprise terms across features and the Console.

### 3.3 Server-produced text: codes and parameters, rendered by the client (OD-C14-3 A, OD-C14-12 B)

- **Problem Details — every user-facing error (OD-C14-12 B):** every code gets `en` and `fr` titles, and every `BusinessException` site
  carries a stable `reason` sub-code (e.g. `LABEL_TOO_LONG`, `UNKNOWN_FIELD`, `REQUIRED_VALUE_MISSING`) with typed safe parameters
  (`fieldKey`, `maxLength`, …); the client renders title and reason from the catalogs. The Problem Details `detail` stays as a diagnostic
  English string for logs and support (never shown when a catalog message exists, never containing internal exception details, stack
  traces, SQL, secrets or protected values). For a code or reason absent from the client's catalog (version skew only; the coverage test
  forbids it in the repository), the client shows a localized generic message naming the code. Parameters are allowlisted per reason; no
  free-text parameter carries protected values.
- **Codes are the classification:** no client or server path classifies an error, an audit event or a history entry by its display text
  in any language (invariant 2); `RecordAccessPanel` compares action codes.
- **Coverage test:** a source scan lists every error code and reason emitted by the business API, every Authority code passed through to
  the web app, and every Authority platform-operator code used by the Console, and fails when one lacks an `en` or `fr` message.
- **Audit:** the server returns action codes and safe metadata keys (no English names or labels); the client renders action names,
  descriptions and metadata labels from per-action catalog entries; stored `EventDescription` and other original evidence text stay
  immutable evidence in their source language and are shown only as a labelled fallback marked `lang="en"`. Shared edits get a metadata flag
  (`sharedEdit`, `UpdateFormRecordHandler.cs:161`) instead of being told apart by English text.
- **Record history:** `RecordHistoryHandler` returns `changeKind` codes (`Edited`, `SharedEdited`, `Restored` with `restoredFromVersion`)
  instead of English labels and description parsing.
- **Regional catalog names:** countries and languages through `Intl.DisplayNames` in the rendered language (browser data, no service),
  time zones through the formatter's generic zone names plus the IANA id, presets from catalog messages; the server keeps codes.
- **Search builder labels:** from the projected layout of the selected version in the form display language, with the Authority snapshot
  label as the fallback; approvals still bind to ids and the registered snapshot (§3.9).
- **No server-side localization** (`IStringLocalizer`, `Accept-Language`) in the business API or the Authority.
- **Technical-language exceptions (not translated):** stable identifiers and codes, IANA zone ids, ISO codes, field keys, raw diagnostic
  evidence, correlation ids, immutable original audit evidence text, and user-authored content.

### 3.4 Multilingual forms (PG-036; layout schema version 3; OD-C14-4 A, OD-C14-5 B, OD-C14-13 A)

- **Form languages (OD-C14-5 B):** form content can be authored in and translated into **any of the ten supported languages** (`en`, `fr`,
  `es`, `it`, `zh-Hans`, `de`, `pt`, `ar`, `hi`, `ru`). This is separate from the interface language (English/French only). Organization
  language availability policies (§4G) apply to form languages in C14b; a translation in a language later disabled by the organization is
  retained historically and shown read-only (C14b).
- **Where translations live:** on the element they translate, inside the layout JSON — the mutable draft (`FormDrafts.LayoutJson`) and
  the frozen published snapshot (`FormVersions.LayoutJson`). This reuses draft revisions, optimistic concurrency, publish, the semantic diff,
  restore and version history; removing an element removes its translations; restoring a version restores them. The per-entry revision and
  author are recorded by the draft-save audit and the publish diff.
- **Schema v3** (server `FormLayout.cs`, client zod, both strict):
  - root: `sourceLanguage` (one of the ten; default `en`; OD-C14-13 A) and `titleTranslations: { "<lang>": "…" }`;
  - section: `translations: { "<lang>": { "title": "…", "description": "…" } }` (repeating sections included);
  - field element: `translations: { "<lang>": { "label": "…", "helpText": "…", "placeholder": "…" } }`;
  - related-form list element: `translations: { "<lang>": { "label": "…" } }`;
  - option snapshot entry: `translations: { "<lang>": "…" }`;
  - each translation entry may carry `sourceDigest` (SHA-256 of the source text when translated) so the designer can flag "source changed"
    without clearing the translation.
- **Validation messages** are built-in interface messages, not layout text (CF-C14-1 decides their languages, §9.1); the layout has no
  message strings.
- **Validation:** a translation language must be one of the ten and differ from `sourceLanguage`; each text obeys the source limits (200
  characters for titles, labels and option labels; 1 000 for descriptions and help; the root title gains the 200 limit); refuses `<`,
  control characters, bidirectional control and embedding characters (U+061C, U+200E, U+200F, U+202A–U+202E, U+2066–U+2069) and every other
  Unicode format character (category Cf) **except U+200C ZERO WIDTH NON-JOINER and U+200D ZERO WIDTH JOINER**, which Arabic and Devanagari
  text legitimately needs; empty strings are refused (omit instead). Direction comes from the language, never from embedded controls.
- **Serialization and digest:** translation maps serialize with ordinal-sorted keys (as `OptionFilter` does with `SortedDictionary`), so
  the registered digest is deterministic. From C14 on, every draft save and publish writes `layoutSchemaVersion: 3` (the existing stamping in
  `FormDesignerHandlers.cs:1245, 1365`, `VersionComparison.cs:33` and the client's `layout.ts:189` move to 3); readers keep v1 and v2;
  older published snapshots are never rewritten.
- **Rendering:** the renderer receives the authorized projection and the selected form display language (§3.6); per text it shows the
  translation in that language or the source text. Fallback fragments carry `lang` and `dir` of `sourceLanguage`. Option order, defaults,
  rules and dependent lists work on ids. Historical versions render with their frozen texts.
- **Right-to-left form content (binding where the form language is Arabic; PB-14 designer contract "RTL support where required", WCAG 1.3.2
  and 3.1.2):**
  - The form content region (renderer root, record view and edit, designer canvas preview, PG-036 preview) carries `lang` = form display
    language and `dir="rtl"` when that language is `ar` (direction from a fixed language table: `ar` → `rtl`, all others `ltr`).
  - The four-column grid follows the inline direction: logical column 1 (`columnStart`, FD-01) is at the inline start (the right in RTL);
    the deterministic packer is unchanged; source order, DOM order and tab order are unchanged (§4I, no CSS `order`).
  - The renderer and field controls use logical CSS properties (`margin-inline-*`, `padding-inline-*`, `inset-inline-*`,
    `border-inline-*`, `text-align: start`); directional icons (chevrons, move arrows) mirror in RTL.
  - Interface messages inside the form region (built-in validation, "Add entry", upload states) carry their own `lang` and `dir` when they
    differ from the form language; fallback fragments carry the source language's `lang`/`dir`.
  - User-entered values are never altered: inputs and textareas use `dir="auto"`; read-only value displays isolate values with `<bdi>` or
    `dir="auto"`; formatted dates and numbers (user formatting preferences) are isolated.
  - The application interface (EN/FR) stays left-to-right; selecting Arabic as the interface preference keeps an English interface
    (§4F fallback) and makes Arabic the default form display language where the form provides it.
  - Fonts: system fonts only (no font downloads or new dependencies); glyph coverage for Arabic, Devanagari, Han and Cyrillic depends on
    the operating system and is a risk recorded in §13.
- **Designer PG-036** (`/app/designer/:formDefinitionId/translations`, `form-designer`): source beside translation for each text (each
  column marked with its `lang`/`dir`), language picker over the ten languages, per-language completeness, filters for missing and
  source-changed entries, keyboard editing, save with the draft revision (409 on conflict), preview of the renderer in the chosen language at
  the three widths (including RTL). A translation-only change makes the draft publishable. The translation map shown to the designer is the
  designer's projection of the draft (design authority); no record data appears in previews.
- **Publish:** the impact report adds per-language completeness; publishing with missing translations is allowed (OD-C14-6 A); the semantic
  diff and the comparison page show translation changes (**D9-9a**); `FORM_TRANSLATIONS_PUBLISHED` (new catalogued action) records languages
  and counts only.
- **Authorization:** the same form design authority as the layout (OD-C14-7 A); no new Authority relation.

### 3.5 Form names and descriptions outside the layout (OD-C14-11 B)

One authoritative source for each text; no two competing sources for the same text:

| Text | Authoritative source | Translated through | Surfaces |
|---|---|---|---|
| Form name and form description (the form's catalog identity, current and mutable, as today) | `form_definitions.form_definition_name` / `form_definition_description` (source language = the current draft's or latest version's `sourceLanguage`) | **new relational** `form_definition_translations` | every surface that shows a form name or description: form catalog, designer lists, record lists and workspaces, dashboard cards, notifications and tasks, sharing, import and export centers, audit explorer targets, administration and search |
| Rendered form title, section titles and descriptions, field labels, help, placeholders, option labels, related-list labels (frozen per version) | the version's layout (draft or published) | layout v3 nested translations (§3.4) | every surface with a version context: renderer (view, edit, preview), record history, sharing scope dialogs, restore, version comparison, search builder, export layout entries |
| Catalog field, option and relationship names (`FieldDisplayName`, `OptionDisplayText`, relationship display names) | relational catalog, designer-facing | not translated in C14 (interpretation I-C14-6) | designer catalog screens only, and as the fallback for a field absent from the relevant version — shown in the form's source language with `lang`/`dir` marking |

- **`form_definition_translations`** (owned by `FormDefinitions`, single migration owner): `form_definition_translation_id` (UUID v7 PK),
  `tenant_id`, `form_definition_id` (tenant-safe FK), `language_code` (one of the ten, ≠ source language), `translated_form_definition_name`
  (same limits and character rules as the name), `translated_form_definition_description` (nullable, same limits as the description),
  `translation_revision` (bigint), `created_on`, `created_by_user_id`, `modified_on`, `modified_by_user_id`; unique `(form_definition_id,
  language_code)`; RLS `ENABLE`/`FORCE` with the same tenant policies as `form_definitions`; runtime grants column-scoped as for
  `form_definitions`; included in the integrity coverage inventory exactly as `form_definitions` names are today and in the G21 design.
- Edited under the form's design authority with optimistic concurrency (`translation_revision`, 409/412); audited
  (`FORM_DEFINITION_TRANSLATIONS_UPDATED`, languages only, no text); deleting a language row is a soft operation recorded in the audit.
- Read responses that already return the form name add a `formNameTranslations` map **only** where the caller is authorized to see the
  form name; the client selects with the interface-independent form display rules (§3.6: catalog and list surfaces use the user's language
  preference chain, falling back to the source name marked with `lang`/`dir`).
- The layout `title` is the version's document title (frozen); it is not the form's catalog name and is shown only as the heading of a
  rendered version and in exported layouts.

### 3.6 Language behaviour, independence and fallback (OD-C14-13 A, OD-C14-15 B)

Five distinct notions:

| Notion | Where it lives | Resolution |
|---|---|---|
| Application interface language | `user_preferences` mode and code (§4E/§4F) — Console: Console choice or browser | Explicit > Organization > Browser > `en`; rendered as `fr` for `fr`/`fr-*`, else `en` |
| Form source language | layout v3 `sourceLanguage`, frozen per version | one of the ten |
| Form display language | per view (OD-C14-15 B) | default: the user's resolved language preference (any of the ten) if the form provides it, else its base language, else `en`, else the source language (§4F chain); selector offers exactly the source language plus the languages with at least one translation in the version shown |
| Organization catalog translations | regional names via `Intl.DisplayNames`; option snapshot labels in layout v3; organization-managed lists in C14b | interface language for regional names; form display language for option labels |
| User-authored record values | stored rows | never translated or altered |

- **Form display language selector (OD-C14-15 B):** a labelled control on the record view, record edit, PG-036 preview and designer
  preview; not persisted server-side; kept in the page URL as `formLang` (a language code, validated against the offered set; an invalid
  or unavailable value falls back to the default). Switching it re-renders presentation only: ids, stored values, rule outcomes,
  authorization, search predicates, approvals, exports and audit are unchanged. Catalog and list surfaces show form names by the default
  rule (no selector).
- **Combinations verified:** EN interface + EN form; FR interface + FR form; EN interface + FR form; FR interface + EN form; a form with only
  its source language; incomplete translations (per text fallback to source, marked).
- **Mixed language on one page:** the form region carries the form language; interface messages inside it carry the interface language.
- MO-2 (organization switching, not built) must re-resolve the interface language with the new organization's default (recorded as an
  MO-2 criterion, like C-219).

### 3.7 Exports, imports, search, comparisons

- **Exports (C12; OD-C14-8 A):** invariant and deterministic — column ids plus source-language labels; the manifest records `labelLanguage`
  = the form's source language. Export output does not depend on the requester's interface or form display language. The export's embedded
  projected layout carries translations only of exported, authorized elements (they travel with their elements; AC-C14-09). Imports (C13)
  map by keys and ids, unaffected.
- **Search:** predicates, facets, sorting and approvals use ids and typed values; labels are presentation (§3.3).
- **Comparisons (C9 M2):** D9-9a.

### 3.8 Accessibility and layout

`lang` and `dir` on `<html>` (interface), on the form region (form language) and on every fallback fragment; French length and every form
language exercised in Playwright at 320/768/1440 px and 200%/400% zoom on the shell, the record form (including an Arabic RTL form), PG-036,
every migrated page and every Platform Console page; no horizontal scrolling; no clipped labels; tab order equals source order in RTL.

### 3.9 G21 design (RM-3; design only, implementation later; OD-C14-10 A)

C14 delivers the **G21 design document** (independent review in PRD-7, as RM-3 approved): signed form-version metadata and option
catalogs, including read-time verification of a published version's layout digest (closing the `VerifiedRecordReader.cs:221` gap for
labels and translations in all ten languages), how translations and the relational form-name translations (§3.5) enter signed metadata,
and the signed catalog structure §4G (C14b) needs. **Explicit obligation (OD-C14-10 A):** translations do not join the Authority's
`PublishedFieldEntry` in C14; search approvals keep binding to ids and the source snapshot; translations and labels remain **not verified at
read time** until G21 is implemented and verified, and C14 makes no claim otherwise.

### 3.10 Feature ownership

| Owner | Owns in C14 |
|---|---|
| `packages/i18n` (new, platform) | catalog types, runtime, plural rules, `lang`/`dir` helpers, shared catalogs, glossary, lint rule, cross-tab channel helper |
| each web feature | its `i18n/{en,fr}.ts` |
| `apps/platform-console` | its `i18n/{en,fr}.ts`, Console language choice |
| `form-designer` | PG-036, completeness, D9-9a, form display language selector in previews, form-name translation editing |
| `FormDefinitions` (backend) | layout v3 codec, validation, publish impact, `FORM_TRANSLATIONS_PUBLISHED`, `form_definition_translations`, `FORM_DEFINITION_TRANSLATIONS_UPDATED` |
| `packages/form-renderer` | v3 client schema, per-text selection, `lang`/`dir` marking, RTL logical layout |
| `Audit`, `FormRecords` and every backend feature (backend) | reason sub-codes of their errors; action codes and metadata keys; history `changeKind` |
| `SecurityOperations` / security docs | G21 design document |

## 4. Security and privacy review

- Translations are designer-authored presentation metadata under design authority, with label validation, bidi-control and Cf refusal
  (ZWJ/ZWNJ excepted) and XSS-safe rendering; no executable content, URLs or expressions.
- Translations are nested under the elements they translate, so every existing projection (record views, partial readers
  `GetFormRecordHandler.cs:103`, export layouts `ExportGenerationService.cs:578-582`) removes them with their element; tests prove no
  unauthorized key survives, in responses, previews, translation maps or metadata.
- Form-name translations are returned only where the form name itself is authorized; they carry no record data.
- Error reasons carry allowlisted safe parameters only; no internal exception detail is exposed to be translated.
- Integrity: translations are inside the registered layout digest, but reads do not yet verify it (§1); G21 (§3.9) is the remedy; no
  translation is used for authorization, approvals or matching.
- No customer content is sent anywhere; the French interface text is repository content.

## 5. Schema and API

- **One business migration:** `form_definition_translations` (OD-C14-11 B), owned by `FormDefinitions`.
- **Layout schema v3** in both codecs; `docs/dynamic-forms/` layout documentation updated.
- **API:** Problem Details `reason` extension with typed parameters on every error (additive); audit explorer and record history responses
  add codes (history adds `changeKind`) and drop server-rendered English labels; form-name translation read and write endpoints under
  `/api/v1/form-definitions/{formDefinitionId}/translations` (ETag / `If-Match`); `formNameTranslations` on authorized form-name responses
  (the generated client changes; the web app is the only consumer). The Authority's platform-operator API is unchanged except that its codes
  are catalogued.
- **Audit catalog:** `FORM_TRANSLATIONS_PUBLISHED`, `FORM_DEFINITION_TRANSLATIONS_UPDATED`.

## 6. Acceptance criteria

| AC | Criterion | Verified by |
|---|---|---|
| AC-C14-01 | Explicit `fr`, BrowserDefault with a `fr-CA` browser and OrganizationDefault with organization `fr` each render the shell and every in-scope page in French without reload; any other interface language renders English; pre-sign-in and error pages follow the browser | Playwright (three modes), vitest |
| AC-C14-02 | A preference change in one tab applies in the user's other open tabs within seconds, and on another device at its next focus; the Console language choice propagates across Console tabs | Playwright (two pages), vitest |
| AC-C14-03 | `fr` has exactly the `en` keys and parameter sets (web and Console); no in-scope literal remains (lint); every business API error code and reason, every Authority pass-through code and every Console platform-operator code has `en` and `fr` messages; every audit action and metadata key has `en` and `fr` labels | typecheck, ESLint, source-scan tests |
| AC-C14-04 | Every user-facing error shows a French title and reason with parameters; no English `detail` is displayed for a catalogued code; no error classification uses display text | contract, vitest |
| AC-C14-05 | `<html lang>` is the rendered interface language; the form region carries the form display language and its `dir`; every fallback fragment carries the source language and direction | vitest, Playwright DOM checks |
| AC-C14-06 | Audit, history, regional catalog and search-builder texts render in French from codes; original audit evidence text is shown unaltered, marked; no component or server path classifies by display text | vitest, contract, Playwright |
| AC-C14-07 | A designer adds translations in any of the ten languages for title, sections (incl. repeating), labels, help, placeholders, related-form lists and option labels; invalid language, same-as-source, bidi-control or other Cf-containing entries are refused while ZWJ/ZWNJ are accepted; saving is revision-checked; a translation-only change is publishable | contract, Stage B |
| AC-C14-08 | Publishing freezes translations; later drafts do not alter the published version; restoring reproduces them; v3 serialization is deterministic and the registered digest is stable across re-serialization | contract, Stage B |
| AC-C14-09 | Partial readers, shared editors, previews, translation maps and export layout entries contain no translation key, text or count of an unauthorized field, option or section | contract, Stage B |
| AC-C14-10 | The renderer shows translations or source text for current and historical versions, repeating sections and related-form lists; stored rows, option ids and rule outcomes are identical across languages | vitest, Playwright, Stage B |
| AC-C14-11 | Publish impact shows per-language completeness; the semantic diff and comparison page show translation changes (D9-9a); `FORM_TRANSLATIONS_PUBLISHED` is audited without text | contract, vitest, Stage B |
| AC-C14-12 | Search approvals are preserved by a translation-only publish (OD-C14-10 A) and keep binding to ids and the source snapshot | contract, Stage B |
| AC-C14-13 | No user-entered value, document, search term or audit evidence text is translated or altered; export output is unchanged by the requester's interface or form display language and records `labelLanguage` | contract, Stage B |
| AC-C14-14 | v1 and v2 layouts still read and render; new saves and publishes write v3 | contract (both codecs), vitest |
| AC-C14-15 | English and French pages (web and Console) pass axe with no horizontal scrolling at 320/768/1440 px and 200%/400% zoom; PG-036 and the form-language selector are keyboard-operable | Playwright |
| AC-C14-16 | The G21 design document is complete, states the read-time gap accurately and is accepted for independent review (RM-3) | owner review |
| AC-C14-17 | Human Canadian French language review; NVDA/VoiceOver on French pages and an Arabic RTL form | **C19 (manual)** |
| AC-C14-18 | An Arabic form renders right-to-left: `dir="rtl"` region, mirrored grid columns, logical spacing, tab order equal to source order, user values isolated (`dir="auto"`/`<bdi>`) and unaltered; the interface stays left-to-right | vitest, Playwright, axe |
| AC-C14-19 | Form names and descriptions are translatable and appear in the user's language (fallback to source, marked) on catalog, list, administration, dashboard, notification, sharing, import/export and audit surfaces; edits are revision-checked and audited without text; translations appear only where the form name is authorized | contract, vitest, Playwright, Stage B |
| AC-C14-20 | The form display language is selectable independently of the interface language, defaults by the §3.6 rule, offers only the languages the version provides, and the four EN/FR combinations, source-only and incomplete cases render correctly | vitest, Playwright |
| AC-C14-21 | Every Platform Console page and shared Console component renders in English and French; Console errors render from codes | vitest, Playwright, axe |
| AC-C14-22 | Fresh schema and upgrade from `main`: the new migration applies, RLS and grants are as specified, existing forms read as v1/v2 | Stage B, migration tests |

## 7. Interpretations recorded (not owner decisions; the owner may overrule)

- **I-C14-1:** "French" means Canadian French conventions in a `fr` catalog that also serves `fr-FR` browsers.
- **I-C14-2:** the eight other preference languages fall back to the English interface; for form content they select the form display
  language when the form provides it (§3.6).
- **I-C14-3 (amended by the owner's decision §4):** the Platform Console **is** localized in English and French with the same mechanism; it
  has its own Console language choice because operators have no preference record.
- **I-C14-4 (replaced):** the former exclusion of right-to-left is withdrawn. The application interface is English/French and left-to-right;
  form content in Arabic is presented right-to-left as specified in §3.4.
- **I-C14-5:** designer-authored translations are presentation metadata, not machine translation; no suggestion feature.
- **I-C14-6:** catalog field, option and relationship names (designer-facing) stay in the source language in C14; every user-facing
  surface with a version context shows the version's translated labels (§3.5).

## 8. Technical defaults

Message keys `feature.area.name`; ≤ 1 000 entries per catalog file; `Intl.PluralRules` with `many`→`other`; translation limits equal the
source limits; the lint rule is an error for every in-scope directory by the end of the implementation PR; direction table `ar` → `rtl`.

## 9. Owner decisions (approved 2026-11-30, C-227)

| ID | Decision | Options | Disposition |
|---|---|---|---|
| OD-C14-1 | Scope split of the roadmap row | **A** C14 = interface localization, multilingual forms (PG-036), D9-9a and the G21 design; the §4F/§4G organization catalog work becomes **C14b**. **B** one C14. **C** A without the G21 design | **Approved A.** C14b is an authorized subdivision, not a reduction (§12) |
| OD-C14-2 | Interface mechanism | **A** in-house typed catalogs. **B** FormatJS. **C** i18next | **Approved A**, minimal (§3.1) |
| OD-C14-3 | Server display text | **A** codes and parameters, client catalogs render. **B** server localization | **Approved A** |
| OD-C14-4 | Translation storage | **A** nested in draft and published layout JSON (v3). **B** relational `FormTranslationEntries` | **Approved A** |
| OD-C14-5 | Form translation languages | **A** English and French. **B** any of the ten languages | **Approved B**, with right-to-left presentation for Arabic form content (§3.4); interface stays English/French (separate concerns); CF-C14-1 open |
| OD-C14-6 | Publishing with missing translations | **A** allowed, completeness shown. **B** organization setting may require completeness | **Approved A** |
| OD-C14-7 | Who edits translations | **A** form design authority. **B** separate permission | **Approved A** |
| OD-C14-8 | Export labels | **A** invariant source labels, `labelLanguage` recorded. **B** translated headers option | **Approved A** |
| OD-C14-9 | French interface text authoring | **A** Claude Code drafts (Dev/Test), mandatory human review before production (C19). **B** owner supplies | **Approved A** |
| OD-C14-10 | Translations in the Authority's registered field entries | **A** not now; G21 read verification is the remedy. **B** include them | **Approved A**, preserving the explicit G21 obligation (§3.9) |
| OD-C14-11 | Names outside the layout | **A** version texts with a version context, relational names elsewhere. **B** relational per-language names | **Approved B**: relational per-language storage only for form names and descriptions; version texts elsewhere; one source per text (§3.5) |
| OD-C14-12 | Error reasons | **A** sub-codes for user-correctable errors. **B** sub-codes for every error | **Approved B**: every user-facing error reason in English and French (§3.3) |
| OD-C14-13 | Form source language | **A** per-form `sourceLanguage`. **B** English always | **Approved A**, from the ten form languages |
| OD-C14-14 | Cross-tab propagation | **A** `BroadcastChannel` plus refetch on focus. **B** focus only | **Approved A** |
| OD-C14-15 | Form display language | **A** tied to the interface language. **B** per-view selector, defaulting to the user's language where the form provides it, offering the form's languages | **Approved B** (§3.6) |

### 9.1 Conflict for the owner (not decided by this design)

**CF-C14-1 — languages of built-in form validation messages.** §4F lists "built-in validation messages" among the form strings to be
translated, and OD-C14-5 B makes form content ten-language; the owner's decisions also make the application interface English/French only,
and built-in validation messages are product text (not designer-authored layout text, review M7). The two approvals do not say which language
a built-in validation message uses inside a Spanish, Arabic or other non-EN/FR form.
- **A** a renderer validation-message catalog in all ten languages (≈15 messages × 8 additional languages; Claude-drafted Development/Test
  text; a human language review per language before production, C19): ≈ +1 / +1.5 / +2 h.
- **B** designer-authored validation-message translations per form (a `messages` map returns to layout v3): ≈ +3 / +4 / +6 h, plus
  designer burden.
- **C** built-in validation messages in the interface language (English/French), marked with their own `lang`/`dir` inside the form region
  (§4F fallback reaches English): no extra effort.
- **Recommendation: A** (one mechanism, consistent forms, small set). **Until the owner decides, the implementation builds C** (the
  English/French catalogs with correct marking), structured so A adds catalogs only; no portion beyond C is implemented.

## 10. Implementation work packages, lanes and estimates

One consolidated implementation PR. Parallel lanes are authorized (owner §8). Estimates are Claude Code agent wall-clock hours (best /
expected / worst), based on the opening estimates of 2026-11-30; no human-equivalent effort is estimated.

| WP | Content | Lane | Estimate |
|---|---|---|---|
| WP1 | `packages/i18n` runtime: store reuse, rendered language, `lang`/`dir` helpers, plurals, `longDate` fix, cross-tab channel, lint rule, glossary | L-I18N | 2.5 / 3.5 / 5.5 |
| WP2 | Text migration and French: shell, shared components (`packages/ui`, `app-runtime`, `form-designer`, `form-renderer` texts), `errors.ts`, every web feature (≈140 files, ≈2 000–2 400 messages), form-name display on ≈46 surfaces | L-I18N (shell/shared) + L-WEB-1…3 | 7 / 11 / 17 |
| WP2b | Platform Console: ten pages, shared Console modules, Console language choice, Console error catalog | L-CONSOLE | 2.5 / 4 / 6 |
| WP3 | Server codes: reason sub-codes on every error (OD-C14-12 B), audit codes and metadata keys, history `changeKind`, `Intl.DisplayNames`, search labels; coverage source scans | L-BE-TEXT (+ L-BE-FORMS for its own features) | 6 / 10 / 15 |
| WP4 | Layout v3 both codecs, ten languages, validation incl. bidi/Cf rules, deterministic serialization, stamping, publish impact, diff, audit action; renderer selection, `lang`/`dir`, RTL logical layout | L-BE-FORMS (server) + L-PG036 (renderer) | 4.5 / 7 / 10 |
| WP4b | `form_definition_translations` migration, endpoints, audit, RLS/grants, coverage inventory; `formNameTranslations` on responses | L-BE-FORMS | 4 / 6 / 9 |
| WP5 | PG-036, completeness, source-changed flags, preview (incl. RTL), form display language selector (OD-C14-15 B), form-name translation editor, D9-9a | L-PG036 | 4 / 6.5 / 10 |
| WP6 | G21 design document (§3.9) | L-G21 | 1.5 / 2.5 / 4 |
| WP7a | Lane integration (orchestrator merges, generated client and spec manifest regeneration, conflict resolution) | orchestrator | 1.5 / 2 / 3 |
| WP7b | Focused Stage B on a fresh isolated stack (§11) | orchestrator | 1 / 2 / 4 |
| WP7c | English and French Playwright, web and Console, five sizes, axe | orchestrator | 2 / 4 / 7 |
| WP7d | Final AI reviews and corrections | orchestrator | 2 / 4 / 8 |
| WP7e | CI-equivalent gate | orchestrator | 0.5 / 1 / 2 |
| WP7f | Hosted CI and administration | orchestrator | 0.5 / 1 / 2 |
| | **Total agent effort** | | **≈ 40 / 64 / 102 h** |
| | **Expected elapsed wall clock with parallel lanes** | | **≈ 17 / 29 / 46 h** |

CF-C14-1 A would add ≈ 1 / 1.5 / 2 h to WP4 (renderer catalogs). The scope added by the owner's decisions (ten form languages and RTL,
Console, OD-C14-11 B, OD-C14-12 B, OD-C14-15 B) accounts for ≈ +17 / +27 / +40 h of agent effort over the C-225 estimate (23.5 / 37 /
59 h).

**Lane plan and file ownership** (each lane: own worktree `C:/t/c14-<lane>`, own branch from the integration branch `c14/integration`,
independent signed commits, work-in-progress commits instead of `git stash`; only the orchestrator integrates):

| Lane | Owns (exclusive write) | Starts after |
|---|---|---|
| L-I18N | `src/frontend/packages/i18n/**` (incl. shared catalogs, glossary), `packages/app-runtime/**` (incl. `errors.ts`), `packages/ui/src/**`, `packages/upload-manager/**`, `packages/work-queue/**`, `packages/form-designer/**`, `src/frontend/eslint.config.js`, `apps/web/src/app/**` (router, `App.tsx`, `AppShellLayout`, `FormattingSync`) | — |
| L-BE-FORMS | `src/backend/**/Features/FormDefinitions/**`, `**/Features/FormDesigner/**`, the C14 migration, `docs/dynamic-forms/**` | — |
| L-BE-TEXT | every other `src/backend/**/Features/**` folder (Audit, FormRecords, Sharing, Documents, Imports, Exports, Organizations, Identity, Teams, Notifications, RelatedForms, SecurityOperations), shared backend error infrastructure, backend source-scan tests | — (FormDefinitions/FormDesigner reasons are L-BE-FORMS) |
| L-WEB-1 | `apps/web/src/features/{form-designer (except PG-036 and D9-9a files), form-records, related-forms, documents, form-catalog}/**` | L-I18N runtime merged |
| L-WEB-2 | `apps/web/src/features/{sharing, imports, exports, jobs, search, audit}/**` | L-I18N runtime merged |
| L-WEB-3 | `apps/web/src/features/{dashboard, identity, organizations, teams, support, security-operations, user-preferences}/**` | L-I18N runtime merged |
| L-CONSOLE | `src/frontend/apps/platform-console/src/**` | L-I18N runtime merged |
| L-PG036 | `packages/form-renderer/**`, new PG-036 page and translation-editor files under `apps/web/src/features/form-designer/translations/**`, the D9-9a comparison files (exact list fixed in the lane brief) | L-I18N runtime and L-BE-FORMS v3 contract merged |
| L-G21 | `docs/security/G21_SIGNED_FORM_METADATA_DESIGN.md` (new) | — |
| orchestrator | `src/frontend/packages/api-client/**` (generated), `contracts/openapi/**`, `specification_manifest` / `scripts/generate-spec-manifest.py` output, records under `docs/decisions`, `docs/governance`, Playwright and Stage B test projects | — |

Critical path: L-I18N runtime and L-BE-FORMS v3 contract (parallel) → L-WEB-1…3, L-CONSOLE, L-PG036, L-BE-TEXT (parallel) → integration →
Stage B → Playwright → review → gate → hosted CI. Stage B and Playwright never run concurrently on the same stack; ports 5173 and 5199 are
never used.

## 11. Required targeted verification (in the implementation assignment)

- Typecheck (catalog parity and parameter types, web and Console), ESLint (literal rule), vitest (resolver, runtime, plurals,
  rendered-language dates, cross-tab, renderer selection and `lang`/`dir`, RTL, form display language selector, PG-036, Console),
  contract tests (v1/v2/v3 codecs both sides, ten languages, refusals incl. bidi/Cf with ZWJ/ZWNJ accepted, deterministic serialization and
  digest, publish freeze, impact, diff, audit, projection non-disclosure, form-name translations with authorization and concurrency, reason
  sub-codes, history codes, source-scan coverage of every error code, reason, audit action and metadata key), architecture tests
  (`packages/i18n` boundaries; Console has no business packages).
- Playwright: English and French suites over the in-scope web pages, every Platform Console page and PG-036 at 320/768/1440 px and 200%/400%
  zoom with axe; keyboard navigation, focus management, accessible names, language metadata, mixed-language content, translation expansion,
  error states, dialogs, form display language switching, the three preference modes, preference persistence and two-tab propagation; an
  Arabic RTL form; the existing English specs as regression.
- Focused Stage B (release-testing authorization granted, C-131; fresh isolated stack): fresh schema and upgrade; translation persistence;
  versioned translations; publish and restore; version comparison; authorization-filtered translation projections; hidden-field metadata
  protection; stable field and option ids; layout integrity (digest registration of a v3 version); translation-only change semantics
  (approvals preserved); error-code and reason behaviour; language preference persistence; cross-tab synchronization (Playwright part);
  independent application and form languages; source-language fallback; ten-language form coverage; RTL where binding; deterministic
  exports; existing search and sharing security regressions; Platform Console localization (Console part via Playwright); targeted
  regressions of affected shared capabilities only.

## 12. Production and later-milestone dependencies

- **C14b (approved subdivision, immediately after C14 and before C15):** organization-managed catalogs; organization option-availability
  policies (§4G) enforced on every applicable save path (records, imports, preferences, background edits, APIs); PG-044; PG-045 dependent
  mappings; administrative subdivisions; geographic time-zone mappings; contextual ordering; D9-9b; organization language availability for
  form languages; the catalog part of G21; §11 #47–#50 and #53–#55. Its own WP-0.
- **C19:** human Canadian French language review (and, if CF-C14-1 A is chosen, a review per additional language) before production;
  NVDA/VoiceOver on French pages and an Arabic RTL form (AC-C14-17); C19 depends on C14 and C14b.
- **PRD-7:** independent review of the G21 design. **Staging (Azure):** the C14 behaviour is exercised in staging before production with
  the release evidence (PB-12); no production or Azure change in C14.
- **MO-2** organization switching (language re-resolution criterion).

## 13. Risks

- **Volume:** WP2/WP3 touch most screens and every server error; controlled by the lint rule, the completeness type check, the source-scan
  tests and the English Playwright regression.
- **French quality:** AI-drafted text can be wrong; glossary and mandatory human review (OD-C14-9 A).
- **Length:** longer French and other-language text in dense tables and cards; five-size axe and overflow checks.
- **Right-to-left:** physical CSS left in components produces mirrored-layout defects; logical properties and an Arabic Playwright form
  check them; glyph coverage of system fonts varies by operating system.
- **Parallel integration:** conflicting edits across lanes; exclusive file ownership and orchestrator-only integration.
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
- The review loop stopped there (one design review). The C-227 amendments (owner decisions, ten form languages and RTL, Console, relational
  form-name translations, every error reason, form display language, lanes and estimates) receive a separate AI delta review (§15).

## 15. Amendments of C-227 (owner decisions of 2026-11-30)

- All fifteen decisions recorded as approved (§9); OD-C14-15 added; CF-C14-1 raised (§9.1).
- Ten form languages and binding right-to-left form presentation (§3.4); I-C14-4 replaced; ZWJ/ZWNJ admitted, bidi controls refused.
- Platform Console localized (§1 inventory, §3.1, I-C14-3 amended, WP2b, AC-C14-21).
- Relational form-name and description translations with one source per text (§3.5, §5, WP4b, AC-C14-19).
- Every user-facing error reason localized (§3.3, AC-C14-03/04).
- Independent form display language (§3.6, AC-C14-20).
- C14/C14b split approved (§12; roadmap and work-package register updated).
- Work packages, lanes, file ownership and estimates revised (§10); verification and acceptance criteria revised (§6, §11).
