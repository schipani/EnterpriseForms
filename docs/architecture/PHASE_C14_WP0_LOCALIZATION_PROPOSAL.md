# Phase C14 WP-0 — English and French interface localization, multilingual forms and the G21 design

**Status (2026-11-30, C-227): DESIGN AMENDED WITH THE OWNER'S DECISIONS; owner decisions OD-C14-1…15 approved (§9); CF-C14-1 resolved
by the binding reading of §4F (§9.1); AI delta review findings B1, M1–M9 and minors incorporated (§16); design integration subject to the
owner's conditions; not implemented.**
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
5. **Fallback is visible and correctly marked:** a missing translation follows the §4F chain (§3.6) and ends at the source text — never an
   empty label, a key or another element's text; every form-content text carries its **actual language** in `lang` and its direction in
   `dir`, and is bidi-isolated wherever it appears outside the form region (WCAG 3.1.2; §3.5).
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
  (`ef-preferences`, a message carrying only the organization id and the revision); other tabs invalidate and refetch the preferences query;
  preferences also refetch on window focus. Other devices pick the change up on their next focus or within the stale time.
- **Platform Console (owner decision §4):** the same package and catalog format. Console operators have no preference record, so the
  Console's rendered language is an explicit Console language choice (English or French, shown in the Console header) or else the
  browser's first matching language, else English. The choice is a non-sensitive code kept in `localStorage`; it is read inside
  `try`/`catch` and accepted only when it is exactly `en` or `fr` (anything else, or a storage failure, is ignored). It is **per browser,
  not per operator**, and does not persist across devices (interpretation I-C14-8). A Console-only channel (`ef-console-language`,
  carrying only the code) propagates it across Console tabs of the same browser. Console error codes from the Authority platform-operator
  API are rendered from the Console catalog; the Authority returns codes only.
- **Pre-sign-in and error pages:** rendered in the browser-matched language (no preference is known yet). A browser whose languages
  contain no supported language (or an empty `navigator.languages`) renders English (AC-C14-24).
- **Active organization (§11 #52 tenant-switch behaviour):** OrganizationDefault always resolves the **active session's** organization.
  On any change of the active organization in the browser (today: signing out and signing in to another organization; MO-2 will reuse the
  same hook), the preferences query, the formatting store and the rendered language are cleared and re-resolved for the new organization
  before any page renders; the cross-tab message carries the organization id and revision, and tabs of another organization ignore it. An
  explicit user choice is never overwritten (AC-C14-25).
- **Migration of existing text:** the text modules, `errors.ts` (web and Console) become catalog entries keyed by the same codes; inline
  maps move to their feature catalogs; JSX literals move to catalogs. A custom ESLint rule (scoped to `apps/web/src`,
  `apps/platform-console/src` and `packages/*/src`, tests excluded) refuses user-visible string literals in JSX text and in `aria-*`,
  `title`, `placeholder`, `alt` and `label` props.

### 3.2 French interface text

- Canadian French conventions (non-breaking spaces before `:`, `;`, `?`, `!`; « guillemets ») in a `fr` catalog that also serves `fr-FR`.
- **Authoring (OD-C14-9 A):** Claude Code drafts the French in the implementation PR as **Development/Test text**; a human Canadian French
  language review is mandatory before any production use (C19) [superseded for French by C-233, 2026-12-02: no mandatory human French review; AI linguistic review and automated checks apply, CANADIAN_LANGUAGE_STANDARD.md §9]. No human translation approval is claimed by C14; no translation service is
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
- **Framework, transport and upload errors (OD-C14-12 B):** the API's Problem Details customization maps every framework-produced
  response — model binding and JSON errors (400), antiforgery failure (400), 401, 403, 404, 405, 413, 415, 429 and unhandled 500 — to a
  stable code (existing codes reused where present, e.g. `INVALID_REQUEST`) with a generic, non-exception `detail`; the unhandled-exception
  handler never places exception messages, types or stack traces in `detail`. The client's transport errors (network failure, timeout,
  offline, aborted, unexpected non-JSON response) and the upload manager's errors (chunk rejected, size or type refused, session expired,
  scan pending or failed) have stable kinds rendered from the catalogs. A coverage test enumerates these codes and kinds and fails when one
  lacks `en` or `fr` (AC-C14-03/04).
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
- **Regional catalog names:** countries through `Intl.DisplayNames` in the rendered language (browser data, no service), time zones
  through the formatter's generic zone names plus the IANA id, presets from catalog messages; the server keeps codes.
- **Language pickers (§11 #51):** every language picker (user preference, organization default, form source language, PG-036, form
  display language) lists the ten languages in the catalog's database sort order with each language's **native name** from the catalog
  (`NativeLanguageName`, not translated), optionally followed by the interface-language name from `Intl.DisplayNames`; each native name
  carries its own `lang`/`dir`.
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
  - every translated text is an object `<text>` = `{ "text": "…", "sourceDigest": "<hex>" }`; `sourceDigest` (optional) is the SHA-256 over
    the NFC UTF-8 bytes of the source text at translation time (identical on server and client), so the designer can flag "source changed"
    without clearing the translation;
  - root: `sourceLanguage` (one of the ten; default `en`; OD-C14-13 A) and `titleTranslations: { "<lang>": <text> }`;
  - section: `translations: { "<lang>": { "title": <text>, "description": <text> } }` (repeating sections included);
  - field element: `translations: { "<lang>": { "label": <text>, "helpText": <text>, "placeholder": <text> } }`;
  - related-form list element: `translations: { "<lang>": { "label": <text> } }`;
  - **draft field element (dropdowns): `optionTranslations: { "<fieldOptionId>": { "<lang>": <text> } }`.** The draft carries no option
    snapshot (`layout.ts:96`; publishing builds it from the relational `OptionDisplayText` in `SnapshotLabels`,
    `FormDesignerHandlers.cs:1585`), so option-label translations live here in the draft. `sourceDigest` is computed from the exact snapshot
    text — the catalog `OptionDisplayText` after `SnapshotLabels`' `<`/`>` stripping, NFC-normalized; a `fieldOptionId` that is not an option of that field is refused at draft save;
  - **published option snapshot entry: `translations: { "<lang>": <text> }`.** At publish `SnapshotLabels` copies each option's draft
    translations onto its snapshot entry (inactive options included, as their labels are) and drops entries for options no longer present
    in the field's catalog; the published element carries no `optionTranslations`;
  - **restore** reconstructs the draft's `optionTranslations` from the restored version's snapshot entries, so draft → publish → restore →
    draft round-trips the option translations exactly (contract test, AC-C14-07/08).
- **Built-in validation messages (CF-C14-1 resolved, §9.1):** a platform renderer validation-message catalog in **all ten form
  languages**, owned by `packages/form-renderer`; messages render in the form display language, falling back by the same chain, each with
  correct `lang`/`dir`. The eight languages beyond English and French are Claude-drafted Development/Test text; every language needs a
  human review before production (C19) [for French superseded by C-233; the other eight languages are not affected by C-233 and remain as written]. The layout has no message strings (designer overrides are not required and may be added later).
- **Validation:** a translation language must be one of the ten and differ from `sourceLanguage`; each text obeys the source limits (200
  characters for titles, labels and option labels; 1 000 for descriptions and help; the root title gains the 200 limit); refuses `<`,
  control characters, bidirectional control and embedding characters (U+061C, U+200E, U+200F, U+202A–U+202E, U+2066–U+2069) and every other
  Unicode format character (category Cf) **except U+200C ZERO WIDTH NON-JOINER and U+200D ZERO WIDTH JOINER**, which Arabic and Devanagari
  text legitimately needs; empty strings are refused (omit instead). Direction comes from the language, never from embedded controls.
- **Unicode normalization:** client and server normalize every layout text (source and translations) to NFC **before** validation,
  `sourceDigest`, storage and serialization; the strict server reader refuses a stored v3 layout containing non-NFC text (it can only come
  from a BusinessDb rewrite).
- **Serialization and digest:** translation maps serialize with ordinal-sorted keys (as `OptionFilter` does with `SortedDictionary`), so
  the registered digest is deterministic. The registered digest is computed **only on the server**, over `FormLayout.Serialize` with its
  encoder pinned explicitly to the current `JavaScriptEncoder.Default` behaviour (every non-ASCII character escaped as `\uXXXX`); test
  vectors with Arabic and Devanagari texts (including ZWJ/ZWNJ) fix the exact bytes and digest; the client never computes the registered
  digest. From C14 on, every draft save and publish writes `layoutSchemaVersion: 3` (the existing stamping in
  `FormDesignerHandlers.cs:1245, 1365`, `VersionComparison.cs:33` and the client's `layout.ts:189` move to 3); readers keep v1 and v2;
  older published snapshots are never rewritten.
- **Rendering:** the renderer receives the authorized projection and the selected form display language (§3.6); per text it applies the
  §4F chain — the display language, then its base or regional match, then `en`, then the source text — and marks the text with the `lang`
  and `dir` of the language actually shown. Option order, defaults,
  rules and dependent lists work on ids. Historical versions render with their frozen texts.
- **Right-to-left form content (binding where the form language is Arabic; PB-14 designer contract "RTL support where required", WCAG 1.3.2
  and 3.1.2):**
  - The form content region (renderer root, record view and edit, designer canvas preview, PG-036 preview) carries `lang` = form display
    language and `dir="rtl"` when that language is `ar` (direction from a fixed language table: `ar` → `rtl`, all others `ltr`).
  - The four-column grid follows the inline direction: logical column 1 (`columnStart`, FD-01) is at the inline start (the right in RTL);
    the deterministic packer is unchanged; source order, DOM order and tab order are unchanged (§4I, no CSS `order`).
  - The renderer and field controls use logical CSS properties (`margin-inline-*`, `padding-inline-*`, `inset-inline-*`,
    `border-inline-*`, `text-align: start`); directional icons (chevrons, move arrows) mirror in RTL.
  - Interface messages inside the form region ("Add entry", upload states) carry their own `lang` and `dir` when they differ from the form
    language; built-in validation messages are in the form display language; fallback fragments carry their actual language's `lang`/`dir`.
  - **Designer keyboard moves in a right-to-left preview or canvas:** arrow keys move visually (ArrowLeft moves toward the visual left,
    which is the inline end in RTL); the designer converts the move to logical `columnStart`/order changes and announces the result in
    logical terms ("column 2 of 4 from the start"); drag and keyboard moves produce identical layouts.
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
  designer's projection of the draft (design authority); no record data appears in previews. The designer's layout round-trip
  (`packages/form-designer`) preserves `sourceLanguage`, `translations` and `optionTranslations`, prunes translations whose source text is
  removed, and keeps translations but flags them source-changed when a source text is edited.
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
| Catalog field, option and relationship names (`FieldDisplayName`, `OptionDisplayText`, relationship display names) | relational catalog, designer-facing | not translated as catalog names in C14 (interpretation I-C14-6); option labels are translated through the draft `optionTranslations` and published snapshot (§3.4) | designer catalog screens only, and as the fallback for a field absent from the relevant version — shown in the form's source language with `lang`/`dir` marking |

**Language marking outside the form region:** every form-content text shown outside the form region — form names and descriptions in
lists, cards, breadcrumbs, page headings, dialogs, notifications and tasks, labels in history, sharing and comparison screens — carries
the `lang` and `dir` of the language actually shown and is bidi-isolated (`<bdi>` or `dir="auto"` on its own element), whether or not it
is a fallback (AC-C14-05, AC-C14-19). The document `<title>` (which cannot carry `lang`) uses the text as shown.

- **Name source language:** `form_definitions` gains `name_source_language_code` (one of the ten; set at creation from the first draft's
  `sourceLanguage`, default `en` for existing forms; changed only explicitly in the name editor). It is the language of
  `form_definition_name` / `form_definition_description` and is independent of later versions' `sourceLanguage` (a version may change its
  source language without re-labelling the catalog name). When the name source language changes, existing translation rows are kept; a
  row in the new source language is flagged "same as source" in the editor and not shown (the source text is shown); nothing is deleted
  automatically.
- **`form_definition_translations`** (owned by `FormDefinitions`, single migration owner): `form_definition_translation_id` (UUID v7 PK),
  `tenant_id`, `form_definition_id` (tenant-safe FK), `language_code` (one of the ten), `translated_form_definition_name` (same limits and
  character rules as the name), `translated_form_definition_description` (nullable, same limits as the description),
  `translation_source_digest` (SHA-256 of the NFC source name and description at translation time, for source-changed flags), `created_on`,
  `created_by_user_id`, `modified_on`, `modified_by_user_id`, `translation_removed_on` and `translation_removed_by_user_id` (nullable;
  removal is soft); a partial unique index on `(form_definition_id, language_code) WHERE translation_removed_on IS NULL`; RLS
  `ENABLE`/`FORCE` with the same tenant policies as `form_definitions`; runtime grants column-scoped as for `form_definitions`; covered by
  `DatabaseNamingTests` (multiword columns, table-derived PK).
- **Concurrency:** the map endpoint `GET/PUT /api/v1/form-definitions/{formDefinitionId}/name-translations` uses one form-level aggregate
  token (`form_definitions.name_translations_revision`, bigint, returned as the ETag; `If-Match` required, 412 when stale, 428 when
  missing); a PUT replaces the whole active map in one transaction (inserts, updates, soft removals) and increments the token. Edited under
  the form's design authority.
- **Changing the name source language** goes through the same map PUT under the aggregate token (the request carries
  `nameSourceLanguage`).
- **Audit:** `FORM_DEFINITION_TRANSLATIONS_UPDATED` (languages added, changed and removed, and the old and new name source language codes
  when it changes; no text).
- **Integrity (stated precisely):** like `form_definitions` today, these rows are **unsigned**; a BusinessDb rewrite of a form name or its
  translations is not detected. The G21 design and the §11 #82 coverage-inventory obligation explicitly include `form_definitions` names
  and `form_definition_translations`; C14 makes no integrity claim for them.
- Read responses that already return the form name add `formNameSourceLanguage` and a `formNameTranslations` map (texts only, no digests)
  **only** where the caller is authorized to see the form name; the client selects by the §4F chain starting from the user's language
  preference (§3.6), marking the text shown with its `lang`/`dir`.
- The layout `title` is the version's document title (frozen); it is not the form's catalog name and is shown only as the heading of a
  rendered version and in exported layouts.

### 3.6 Language behaviour, independence and fallback (OD-C14-13 A, OD-C14-15 B)

Five distinct notions:

| Notion | Where it lives | Resolution |
|---|---|---|
| Application interface language | `user_preferences` mode and code (§4E/§4F) — Console: Console choice or browser | Explicit > Organization > Browser > `en`; rendered as `fr` for `fr`/`fr-*`, else `en` |
| Form source language | layout v3 `sourceLanguage`, frozen per version | one of the ten |
| Form display language | per view (OD-C14-15 B) | default (interpretation I-C14-7): the user's resolved language preference (any of the ten) if the form provides it, else its base or regional match, else `en`, else the source language; the selector offers the source language plus the languages with at least one translated text **in the caller's authorized projection** of the version shown; each text then follows the §4F chain (display language → base/regional match → `en` → source) |
| Organization catalog translations | regional names via `Intl.DisplayNames`; option snapshot labels in layout v3; organization-managed lists in C14b | interface language for regional names; form display language for option labels |
| User-authored record values | stored rows | never translated or altered |

- **Form display language selector (OD-C14-15 B):** a labelled control on the record view, record edit, PG-036 preview and designer
  preview. Its offered languages are computed only from the authorized projection the caller received, so a language present only on an
  unauthorized element is never revealed (AC-C14-09). Not persisted server-side; kept in the page URL as `formLang` (a language code, validated against the offered set; an invalid
  or unavailable value falls back to the default). Switching it re-renders presentation only: ids, stored values, rule outcomes,
  authorization, search predicates, approvals, exports and audit are unchanged. Catalog and list surfaces show form names by the default
  rule (no selector).
- **Combinations verified:** EN interface + EN form; FR interface + FR form; EN interface + FR form; FR interface + EN form; a form with only
  its source language; incomplete translations (per text by the §4F chain, marked); a Spanish-source form viewed in French with only an
  English translation present shows English, marked `lang="en"` (AC-C14-10).
- **Mixed language on one page:** the form region carries the form language; interface messages inside it carry the interface language.
- Organization changes re-resolve the interface language (§3.1, AC-C14-25); MO-2 (in-session organization switching, not built) must
  reuse that hook (recorded as an MO-2 criterion, like C-219).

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
- `sourceDigest` values are designer metadata: they appear only in designer draft and PG-036 responses under design authority and are
  stripped from every record, user preview, export, search-builder, history, sharing and comparison projection.
- The form display language selector's options derive from the authorized projection only.
- Error reasons carry allowlisted safe parameters only; no internal exception detail is exposed to be translated.
- Integrity: translations are inside the registered layout digest, but reads do not yet verify it (§1); G21 (§3.9) is the remedy; no
  translation is used for authorization, approvals or matching.
- No customer content is sent anywhere; the French interface text is repository content.

## 5. Schema and API

- **One business migration** (owned by `FormDefinitions`): `form_definition_translations`, and on `form_definitions` the columns
  `name_source_language_code` and `name_translations_revision` (OD-C14-11 B).
- **Layout schema v3** in both codecs; `docs/dynamic-forms/` layout documentation updated.
- **API:** Problem Details `reason` extension with typed parameters on every error (additive); audit explorer and record history responses
  add codes (history adds `changeKind`) and drop server-rendered English labels; the form-name translation map endpoint
  `/api/v1/form-definitions/{formDefinitionId}/name-translations` (aggregate ETag / `If-Match`); `formNameSourceLanguage` and
  `formNameTranslations` on authorized form-name responses
  (the generated client changes; the web app is the only consumer). The Authority's platform-operator API is unchanged except that its codes
  are catalogued.
- **Audit catalog:** `FORM_TRANSLATIONS_PUBLISHED`, `FORM_DEFINITION_TRANSLATIONS_UPDATED`.

## 6. Acceptance criteria

| AC | Criterion | Verified by |
|---|---|---|
| AC-C14-01 | Explicit `fr`, BrowserDefault with a `fr-CA` browser and OrganizationDefault with organization `fr` each render the shell and every in-scope page in French without reload; any other interface language renders English; pre-sign-in and error pages follow the browser | Playwright (three modes), vitest |
| AC-C14-02 | A preference change in one tab applies in the user's other open tabs within seconds, and on another device at its next focus; the Console language choice propagates across Console tabs | Playwright (two pages), vitest |
| AC-C14-03 | `fr` has exactly the `en` keys and parameter sets (web and Console); no in-scope literal remains (lint); every business API error code and reason, every framework Problem Details code, every client transport and upload error kind, every Authority pass-through code and every Console platform-operator code has `en` and `fr` messages; every audit action and metadata key has `en` and `fr` labels; the renderer validation catalog has the same keys in all ten languages | typecheck, ESLint, source-scan tests |
| AC-C14-04 | Every user-facing error (business, framework 400/401/403/404/405/413/415/429/500, antiforgery, transport, upload) shows a French title and reason with parameters; no English `detail` is displayed for a catalogued code; an injected unhandled exception yields a response whose `detail` contains no exception message, type or stack trace; no error classification uses display text | contract, vitest |
| AC-C14-05 | `<html lang>` is the rendered interface language; the form region carries the form display language and its `dir`; every form-content text, inside or outside the form region, carries the `lang`/`dir` of the language actually shown and is bidi-isolated outside the form region | vitest, Playwright DOM checks |
| AC-C14-06 | Audit, history, regional catalog and search-builder texts render in French from codes; original audit evidence text is shown unaltered, marked; no component or server path classifies by display text | vitest, contract, Playwright |
| AC-C14-07 | A designer adds translations in any of the ten languages for title, sections (incl. repeating), labels, help, placeholders, related-form lists and option labels (draft `optionTranslations`); invalid language, same-as-source, unknown `fieldOptionId`, bidi-control or other Cf-containing entries are refused while ZWJ/ZWNJ are accepted; texts are NFC-normalized; saving is revision-checked; a translation-only change is publishable | contract, Stage B |
| AC-C14-08 | Publishing freezes translations (option translations copied onto snapshot entries, entries for absent options dropped); later drafts do not alter the published version; draft → publish → restore → draft round-trips every translation including option translations; v3 serialization is deterministic and the registered digest matches the Arabic and Devanagari test vectors and is stable across re-serialization | contract, Stage B |
| AC-C14-09 | Partial readers, shared editors, previews, translation maps, the form display language selector, record history labels, sharing scope dialogs, restore, the search builder, the comparison page and export layout entries contain no translation key, text, language or count of an unauthorized field, option or section; `sourceDigest` appears only in designer responses | contract, vitest, Stage B |
| AC-C14-10 | The renderer applies the §4F chain per text (display language → base/regional match → `en` → source) for current and historical versions, repeating sections and related-form lists — a Spanish-source form viewed in French with only an English translation shows English marked `lang="en"`; stored rows, option ids and rule outcomes are identical across languages | vitest, Playwright, Stage B |
| AC-C14-11 | Publish impact shows per-language completeness; the semantic diff and comparison page show translation changes (D9-9a); `FORM_TRANSLATIONS_PUBLISHED` is audited without text | contract, vitest, Stage B |
| AC-C14-12 | Search approvals are preserved by a translation-only publish (OD-C14-10 A) and keep binding to ids and the source snapshot | contract, Stage B |
| AC-C14-13 | No user-entered value, document, search term or audit evidence text is translated or altered; export output is unchanged by the requester's interface or form display language and records `labelLanguage` | contract, Stage B |
| AC-C14-14 | v1 and v2 layouts still read and render; new saves and publishes write v3 | contract (both codecs), vitest |
| AC-C14-15 | English and French pages (web and Console) pass axe with no horizontal scrolling at 320/768/1440 px and 200%/400% zoom; PG-036 and the form-language selector are keyboard-operable | Playwright |
| AC-C14-16 | The G21 design document is complete, states the read-time gap accurately and is accepted for independent review (RM-3) | owner review |
| AC-C14-17 | ~~Human Canadian French language review;~~ NVDA/VoiceOver on French pages and an Arabic RTL form (the human French language review part is superseded by C-233, 2026-12-02; NVDA/VoiceOver and RTL stay manual) | **C19 (manual)** |
| AC-C14-18 | An Arabic form renders right-to-left: `dir="rtl"` region, mirrored grid columns, logical spacing, tab order equal to source order, user values isolated (`dir="auto"`/`<bdi>`) and unaltered; the interface stays left-to-right | vitest, Playwright, axe |
| AC-C14-19 | Form names and descriptions are translatable and appear by the §4F chain on catalog, list, administration, dashboard, notification, sharing, import/export and audit surfaces, each marked with its actual `lang`/`dir` and bidi-isolated; the map endpoint requires `If-Match` with the aggregate token (412 stale, 428 missing); removal is soft; a change of name source language keeps rows; edits are audited without text; translations appear only where the form name is authorized | contract, vitest, Playwright, Stage B |
| AC-C14-20 | The form display language is selectable independently of the interface language, defaults by the §3.6 rule, offers only the languages the version provides, and the four EN/FR combinations, source-only and incomplete cases render correctly | vitest, Playwright |
| AC-C14-21 | Every Platform Console page and shared Console component renders in English and French; Console errors render from codes | vitest, Playwright, axe |
| AC-C14-22 | Fresh schema and upgrade from `main`: the new migration applies, RLS and grants are as specified, `DatabaseNamingTests` pass, existing forms read as v1/v2 and get `name_source_language_code` `en` | Stage B, migration tests |
| AC-C14-23 | Built-in validation messages render in each of the ten form display languages with correct `lang`/`dir`, falling back by the §4F chain | vitest, Playwright |
| AC-C14-24 | A browser with no supported language (e.g. only `ja`, or empty `navigator.languages`) in BrowserDefault renders the English interface; pre-sign-in pages likewise | vitest, Playwright |
| AC-C14-25 | A user in two organizations with different default languages, in OrganizationDefault mode, gets each organization's language after signing in to it, with no stale formatting or cached preferences; cross-tab messages of one organization do not affect another; an Explicit choice is never overwritten | vitest, Playwright, Stage B |
| AC-C14-26 | Language pickers list the ten languages in catalog sort order with native names, each marked with its own `lang`/`dir` | vitest, Playwright |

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
- **I-C14-7:** the form display language defaults to the user's resolved language preference where the form provides it, then base or
  regional match, then `en`, then the source language (§3.6); the selector choice is per view and kept only in the URL.
- **I-C14-8:** the Platform Console language choice is per browser (not per operator) and is not persisted across devices; §4E's
  cross-device persistence applies to tenant users, who have a preference record.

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
| OD-C14-5 | Form translation languages | **A** English and French. **B** any of the ten languages | **Approved B**, with right-to-left presentation for Arabic form content and ten-language built-in validation messages (§3.4, §9.1); interface stays English/French (separate concerns) |
| OD-C14-6 | Publishing with missing translations | **A** allowed, completeness shown. **B** organization setting may require completeness | **Approved A** |
| OD-C14-7 | Who edits translations | **A** form design authority. **B** separate permission | **Approved A** |
| OD-C14-8 | Export labels | **A** invariant source labels, `labelLanguage` recorded. **B** translated headers option | **Approved A** |
| OD-C14-9 | French interface text authoring | **A** Claude Code drafts (Dev/Test), mandatory human review before production (C19). **B** owner supplies | **Approved A** (the mandatory human French review is superseded by C-233, 2026-12-02: AI linguistic review plus automated checks; French drafting by Claude Code stands) |
| OD-C14-10 | Translations in the Authority's registered field entries | **A** not now; G21 read verification is the remedy. **B** include them | **Approved A**, preserving the explicit G21 obligation (§3.9) |
| OD-C14-11 | Names outside the layout | **A** version texts with a version context, relational names elsewhere. **B** relational per-language names | **Approved B**: relational per-language storage only for form names and descriptions; version texts elsewhere; one source per text (§3.5) |
| OD-C14-12 | Error reasons | **A** sub-codes for user-correctable errors. **B** sub-codes for every error | **Approved B**: every user-facing error reason in English and French (§3.3) |
| OD-C14-13 | Form source language | **A** per-form `sourceLanguage`. **B** English always | **Approved A**, from the ten form languages |
| OD-C14-14 | Cross-tab propagation | **A** `BroadcastChannel` plus refetch on focus. **B** focus only | **Approved A** |
| OD-C14-15 | Form display language | **A** tied to the interface language. **B** per-view selector, defaulting to the user's language where the form provides it, offering the form's languages | **Approved B** (§3.6) |

### 9.1 CF-C14-1 — resolved by the binding reading (not an open conflict)

§4F lists "built-in validation messages" among the form configuration strings that are translated, and OD-C14-5 B makes the ten form
languages binding. The AI delta review showed this is not a genuine conflict with the English/French interface: built-in validation messages
are part of form presentation. **Resolution (binding reading = former option A):** a platform renderer validation-message catalog in all ten
languages (`packages/form-renderer`; Claude-drafted Development/Test text for the eight languages beyond English and French; a human review
of every language before production, C19), rendered in the form display language with correct `lang`/`dir` and the §4F fallback chain
(AC-C14-23). Designer-authored overrides are not required (the owner may add them later). Effort ≈ 1 / 1.5 / 2 h (in WP4).

## 10. Implementation work packages, lanes and estimates

One consolidated implementation PR. Parallel lanes are authorized (owner §8). Estimates are Claude Code agent wall-clock hours (best /
expected / worst), based on the opening estimates of 2026-11-30; no human-equivalent effort is estimated.

| WP | Content | Lane | Estimate |
|---|---|---|---|
| WP1 | `packages/i18n` runtime: store reuse, rendered language, `lang`/`dir` helpers, plurals, `longDate` fix, organization-scoped cross-tab channel, active-organization re-resolution, browser-without-supported-locale fallback, lint rule, glossary | L-I18N | 3 / 4.5 / 7 |
| WP2 | Text migration and French: shell, shared components, `errors.ts`, framework/transport/upload error catalogs, audit action labels, every web feature (≈140 files, ≈2 000–2 400 messages), form-name display with `lang`/`dir`/bidi isolation on ≈46 surfaces, language pickers with native names | L-I18N (shell/shared/catalogs) + L-WEB-1…3 | 7.5 / 11.5 / 18 |
| WP2b | Platform Console: ten pages, shared Console modules, validated per-browser Console language choice, Console error catalog | L-CONSOLE | 2.5 / 4 / 6 |
| WP3 | Server codes: reason sub-code infrastructure (first), reason sub-codes on every error (OD-C14-12 B), framework Problem Details codes and the non-exception `detail` guarantee, audit codes and metadata keys, history `changeKind`, search labels; coverage source scans and code handoff lists | L-BE-TEXT (+ L-BE-FORMS for its own features) | 7 / 11.5 / 17.5 |
| WP4 | Layout v3 both codecs, ten languages, `{text, sourceDigest}` shape, draft `optionTranslations` with publish/restore handling, validation incl. bidi/Cf and NFC, pinned encoder and test vectors, stamping, publish impact, diff, audit action; renderer §4F chain, `lang`/`dir`, RTL logical layout, ten-language validation catalog | L-BE-FORMS (server) + L-PG036 (renderer) | 6.5 / 10 / 14.5 |
| WP4b | Migration (`form_definition_translations`, `name_source_language_code`, `name_translations_revision`), `/name-translations` endpoint with aggregate ETag, soft removal, audit, RLS/grants, naming tests, coverage-inventory note; `formNameTranslations` on responses | L-BE-FORMS | 4.5 / 6.5 / 10 |
| WP5 | PG-036, completeness, source-changed flags, preview (incl. RTL and keyboard moves), form display language selector from the authorized projection, form-name translation editor, designer round-trip in `packages/form-designer`, D9-9a | L-PG036 | 4 / 6.5 / 10 |
| WP6 | G21 design document (§3.9), including form names and `form_definition_translations` | L-G21 | 1.5 / 2.5 / 4 |
| WP7a | Contract-stub phase and lane integration (orchestrator merges, generated client and spec manifest regeneration, conflict resolution) | orchestrator | 2 / 3 / 4.5 |
| WP7b | Focused Stage B on a fresh isolated stack (§11) | orchestrator | 1 / 2 / 4 |
| WP7c | English and French Playwright, web and Console, five sizes, axe | orchestrator | 2 / 4 / 7 |
| WP7d | Final AI reviews and corrections | orchestrator | 2 / 4 / 8 |
| WP7e | CI-equivalent gate | orchestrator | 0.5 / 1 / 2 |
| WP7f | Hosted CI and administration | orchestrator | 0.5 / 1 / 2 |
| | **Total agent effort** | | **≈ 44.5 / 72 / 114.5 h** |
| | **Expected elapsed wall clock with parallel lanes** | | **≈ 18 / 31 / 49 h** |

The AI delta review's corrections (B1, M1–M9, minors) add ≈ 4.5 / 8 / 12.5 h of agent effort and ≈ 1 / 2 / 3 h elapsed over the first
C-227 estimate (40 / 64 / 102 h; 17 / 29 / 46 h). The scope added by the owner's decisions accounts for ≈ +17 / +27 / +40 h over the C-225
estimate (23.5 / 37 / 59 h).

**Lane plan and file ownership** (each lane: own worktree `C:/t/c14-<lane>`, own branch from the integration branch `c14/integration`,
independent signed commits, work-in-progress commits instead of `git stash`; only the orchestrator integrates; a lane never edits a file it
does not own — it requests the change from the owner):

| Lane | Owns (exclusive write), including the tests listed | Starts after |
|---|---|---|
| L-I18N | `src/frontend/packages/i18n/**` (runtime, shared catalogs incl. error, framework/transport/upload and audit-action catalogs, glossary), `packages/app-runtime/**` (incl. `errors.ts`), `packages/ui/src/**`, `packages/upload-manager/**`, `packages/work-queue/**`, the **interface-text migration of `packages/form-designer/**`** (all its user-visible text moved into a new catalog `packages/form-designer/src/i18n/{en,fr}.ts`, merged as one commit before L-PG036 starts; L-I18N then hands the whole package to L-PG036), `src/frontend/eslint.config.js`, `apps/web/src/app/**` (router incl. the PG-036 route registration on L-PG036's request, `App.tsx`, `AppShellLayout`, `FormattingSync`); colocated tests of these folders | — |
| L-BE-TEXT | reason sub-code infrastructure (Problem Details `reason` extension, framework Problem Details mapping, unhandled-exception handler) — **its first commit, merged before L-BE-FORMS uses reasons**; every `src/backend/**/Features/**` folder except FormDefinitions and FormDesigner; `AuditEventCatalog` (adds the actions L-BE-FORMS requests via the handoff); tests `tests/features/EnterpriseForms.Api.ContractTests/C14Text*.cs` and the backend coverage source scans; handoff list `docs/architecture/c14-handoff/be-text-codes.md` | — |
| L-BE-FORMS | `src/backend/**/Features/FormDefinitions/**`, `**/Features/FormDesigner/**` (incl. their reason sub-codes), the C14 migration, `docs/dynamic-forms/**`; tests `tests/features/EnterpriseForms.Api.ContractTests/C14Forms*.cs`, `tests/architecture/EnterpriseForms.ArchitectureTests/DatabaseNamingTests.cs`; handoff list `docs/architecture/c14-handoff/be-forms-codes.md` | first commit: contract DTOs only; reason usage after L-BE-TEXT's infrastructure commit is merged |
| L-WEB-1 | `apps/web/src/features/{form-designer (except PG-036, translation-editor and D9-9a files), form-records, related-forms, documents, form-catalog}/**` with colocated tests | L-I18N runtime merged **and** backend contract stubs merged with the client regenerated |
| L-WEB-2 | `apps/web/src/features/{sharing, imports, exports, jobs, search, audit}/**` with colocated tests | as L-WEB-1 |
| L-WEB-3 | `apps/web/src/features/{dashboard, identity, organizations, teams, support, security-operations, user-preferences}/**` with colocated tests | as L-WEB-1 |
| L-CONSOLE | `src/frontend/apps/platform-console/src/**`, `tests/platform-console/**` | L-I18N runtime merged |
| L-PG036 | `packages/form-renderer/**` **wholly, including its i18n catalogs** (ten-language validation messages); **`packages/form-designer/**` wholly once L-I18N's text migration of it is merged** (layout round-trip: `sourceLanguage`, translations, pruning, source-changed; RTL keyboard moves; any later text, added by L-PG036 itself in `en` and `fr` to the package's own catalog `packages/form-designer/src/i18n/{en,fr}.ts`, following the glossary); new PG-036 page and translation-editor files under `apps/web/src/features/form-designer/translations/**`; the D9-9a comparison files (exact list fixed in the lane brief); colocated tests | L-I18N runtime merged, **L-I18N form-designer text migration merged**, L-BE-FORMS v3 contract merged, client regenerated |
| L-G21 | `docs/security/G21_SIGNED_FORM_METADATA_DESIGN.md` (new) | — |
| orchestrator | contract-stub phase; `src/frontend/packages/api-client/**` (generated), `contracts/openapi/**`, `SHA256SUMS.txt` / `spec-files.json` (manifest), records under `docs/decisions` and `docs/governance`, every Playwright spec and its configuration (`src/frontend/e2e/**` and `src/frontend/playwright.config.ts`; the Console has no specs yet, and its new English/French specs are added there as `src/frontend/e2e/console-*.spec.ts`), `tests/integration/EnterpriseForms.StageBTests/**` (existing and new `C14*.cs`) | — |

**Existing tests (ownership by project and folder):** a lane edits only tests it owns; to change an existing test it does not own (for
example one asserting an English `detail`, a history label or an audit name) it sends a request to the owner, who makes the change.
- `tests/features/EnterpriseForms.Api.ContractTests/**`: files covering FormDefinitions or FormDesigner (form definition, designer, layout,
  publish, restore, version comparison) → L-BE-FORMS; every other file → L-BE-TEXT.
- `tests/architecture/**`: `DatabaseNamingTests.cs` → L-BE-FORMS; the `packages/i18n` boundary test and any frontend-boundary test → L-I18N;
  every other architecture test → L-BE-TEXT.
- `tests/authority/**` (Authority code catalogue assertions, if any change) → L-BE-TEXT.
- `tests/integration/EnterpriseForms.StageBTests/**` → orchestrator.
- `tests/platform-console/**` → L-CONSOLE.
- Frontend colocated tests (`*.test.ts(x)` beside their sources) follow the owner of their folder; `src/frontend/e2e/**` → orchestrator.

**Message handoff:** each backend lane keeps its handoff list (code, reason, parameter names and types, English meaning); L-I18N writes the
`en` and `fr` catalog entries from it; the coverage scan fails the integration build until every listed code has both. L-BE-FORMS requests
new audit actions (`FORM_TRANSLATIONS_PUBLISHED`, `FORM_DEFINITION_TRANSLATIONS_UPDATED`) through the same handoff; L-BE-TEXT adds them to
`AuditEventCatalog`.

Critical path: contract-stub phase (L-BE-TEXT reason infrastructure, L-BE-FORMS contract DTOs and v3 schema, client regeneration) and
L-I18N runtime (parallel) → L-WEB-1…3, L-CONSOLE, L-PG036, L-BE-TEXT, L-BE-FORMS (parallel) → integration → Stage B → Playwright → review →
gate → hosted CI. Stage B and Playwright never run concurrently on the same stack; ports 5173 and 5199 are
never used.

## 11. Required targeted verification (in the implementation assignment)

- Typecheck (catalog parity and parameter types, web and Console), ESLint (literal rule), vitest (resolver, runtime, plurals,
  rendered-language dates, cross-tab, renderer selection and `lang`/`dir`, RTL, form display language selector, PG-036, Console),
  contract tests (v1/v2/v3 codecs both sides, ten languages, refusals incl. bidi/Cf with ZWJ/ZWNJ accepted, NFC normalization,
  deterministic serialization and digest with Arabic and Devanagari vectors, draft `optionTranslations` publish/restore round trip,
  framework Problem Details codes and the non-exception `detail` guarantee, publish freeze, impact, diff, audit, projection non-disclosure, form-name translations with authorization and concurrency, reason
  sub-codes, history codes, source-scan coverage of every error code, reason, audit action and metadata key), architecture tests
  (`packages/i18n` boundaries; Console has no business packages).
- Playwright: English and French suites over the in-scope web pages, every Platform Console page and PG-036 at 320/768/1440 px and 200%/400%
  zoom with axe; keyboard navigation, focus management, accessible names, language metadata, mixed-language content, translation expansion,
  error states, dialogs, form display language switching, the three preference modes, preference persistence and two-tab propagation; an
  Arabic RTL form; the existing English specs as regression.
- Focused Stage B (release-testing authorization granted, C-131; fresh isolated stack): fresh schema and upgrade; translation persistence;
  versioned translations including option translations; publish and restore; version comparison; authorization-filtered translation projections; hidden-field metadata
  protection; stable field and option ids; layout integrity (digest registration of a v3 version); translation-only change semantics
  (approvals preserved); error-code and reason behaviour; language preference persistence; active-organization re-resolution (two organizations); cross-tab synchronization (Playwright part);
  independent application and form languages; source-language fallback; ten-language form coverage; RTL where binding; deterministic
  exports; existing search and sharing security regressions; Platform Console localization (Console part via Playwright); targeted
  regressions of affected shared capabilities only.

## 12. Production and later-milestone dependencies

- **C14b (approved subdivision, immediately after C14 and before C15):** organization-managed catalogs; organization option-availability
  policies (§4G) enforced on every applicable save path (records, imports, preferences, background edits, APIs); PG-044; PG-045 dependent
  mappings; administrative subdivisions; geographic time-zone mappings; contextual ordering; D9-9b; organization language availability for
  form languages; the catalog part of G21; §11 #47–#50 and #53–#55. Its own WP-0.
- **C19:** ~~human Canadian French language review, and~~ [French part superseded by C-233, 2026-12-02] a human review of the renderer validation messages in each of the other eight form
  languages, before production;
  NVDA/VoiceOver on French pages and an Arabic RTL form (AC-C14-17); C19 depends on C14 and C14b.
- **PRD-7:** independent review of the G21 design. **Staging (Azure):** the C14 behaviour is exercised in staging before production with
  the release evidence (PB-12); no production or Azure change in C14.
- **MO-2** organization switching (language re-resolution criterion).

## 13. Risks

- **Volume:** WP2/WP3 touch most screens and every server error; controlled by the lint rule, the completeness type check, the source-scan
  tests and the English Playwright regression.
- **French quality:** AI-drafted text can be wrong; glossary and ~~mandatory human review (OD-C14-9 A)~~ the C-233 AI linguistic review and automated checks (CANADIAN_LANGUAGE_STANDARD.md §9; owner accepts the residual linguistic-quality limitation; not human certification).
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
- The review loop stopped there (one design review). The C-227 amendments received a separate AI delta review (§16).

## 15. Amendments of C-227 (owner decisions of 2026-11-30)

- All fifteen decisions recorded as approved (§9); OD-C14-15 added; CF-C14-1 raised and then resolved by the binding reading (§9.1).
- Ten form languages and binding right-to-left form presentation (§3.4); I-C14-4 replaced; ZWJ/ZWNJ admitted, bidi controls refused.
- Platform Console localized (§1 inventory, §3.1, I-C14-3 amended, WP2b, AC-C14-21).
- Relational form-name and description translations with one source per text (§3.5, §5, WP4b, AC-C14-19).
- Every user-facing error reason localized (§3.3, AC-C14-03/04).
- Independent form display language (§3.6, AC-C14-20).
- C14/C14b split approved (§12; roadmap and work-package register updated).
- Work packages, lanes, file ownership and estimates revised (§10); verification and acceptance criteria revised (§6, §11).

## 16. AI delta review of the C-227 amendments (one fresh-context Claude Code review; not an independent human review)

Reviewed commit `31d1cf90`. **One blocking and nine material findings, all incorporated:**
- **B1** option-label translations had no draft home → draft `optionTranslations` keyed by `fieldOptionId`, copied onto snapshot entries
  at publish, pruned for absent options, rebuilt on restore; round-trip test (§3.4, AC-C14-07/08).
- **M1** per-text fallback skipped `en` → §4F chain everywhere (§3.4, §3.6, AC-C14-10 Spanish-source/French-viewer case).
- **M2** CF-C14-1 was not a genuine conflict → resolved as a ten-language renderer validation catalog (§9.1, AC-C14-23, WP4 estimate).
- **M3** selector and other projections could reveal unauthorized languages or digests → selector from the authorized projection;
  AC-C14-09 extended; `sourceDigest` designer-only (§3.6, §4).
- **M4** form-content text outside the form region lacked language marking → `lang`/`dir` and bidi isolation everywhere (§3.5,
  AC-C14-05/19).
- **M5** `form_definition_translations` gaps → name source language column and change behaviour, soft removal with a partial unique index,
  aggregate concurrency token, precise unsigned-integrity statement and G21/§11 #82 obligation, naming tests, `/name-translations`
  endpoint (§3.5, §5, AC-C14-19/22).
- **M6** serialization → NFC normalization and the pinned server encoder with Arabic/Devanagari test vectors (§3.4, AC-C14-08).
- **M7** lane plan gaps → single owners for form-renderer and the designer round-trip, AuditEventCatalog with L-BE-TEXT, reason
  infrastructure first, message handoff, test ownership, route registration, contract-stub start condition (§10).
- **M8** framework, transport and upload errors uncovered → codes, coverage test, non-exception `detail` (§3.3, AC-C14-03/04).
- **M9** §11 coverage → active-organization re-resolution (#52, AC-C14-25), browser without a supported locale (AC-C14-24), native language
  names in database sort order (#51, AC-C14-26).
- **Minors:** C-227's reference to C-226 kept; OD-C14-15 default recorded as I-C14-7; Console language validation, per-browser state and a
  Console-only channel (I-C14-8); RTL designer keyboard-move semantics (§3.4).
- Estimates revised (§10). The corrections themselves were not re-reviewed by a further loop.

## 17. Implementation record (C-228; Development/Test; not merged; not accepted)

**Scope delivered.** One consolidated implementation on `c14/integration` (PR #105, not merged), built in parallel lanes in separate
worktrees (L-I18N, L-BE-TEXT, L-BE-FORMS, L-G21, L-WEB-1/2/3, L-CONSOLE, L-PG036, L-SB, L-PW); only the orchestrator merged lane branches.
Lane requests and handoff lists are kept in `docs/architecture/c14-handoff/`. Delivered: the typed catalog mechanism `@enterpriseforms/i18n`
(English and French interface for the web application and the Platform Console; French is Development/Test text until the C19 human review [superseded by C-233: no human French review; assurance is AI-reviewed plus automated, not human-certified]);
code-keyed server texts and Problem Details `reason`/`reason_parameters` for every business, framework, transport, upload, Authority
pass-through and Console operator error; layout v3 with designer-authored translations in the ten form languages (NFC, bidi controls refused,
ZWJ/ZWNJ accepted), draft `optionTranslations`, publish freezing, restore round trip and v1/v2 readers; the relational
`form_definition_translations` table and `/name-translations` endpoint (aggregate `If-Match` token, soft removal, audited without text);
PG-036 (form translations page); the form display language selector; the §4F fallback chain shared by the renderer and every form-name
surface (`selectByFallbackChain`); right-to-left Arabic form presentation; language marking (`lang`/`dir`, bidi isolation, user values
`lang=""`); the ten-language renderer validation catalog; organization/browser/explicit language preference with cross-tab and
cross-device propagation; export `labelLanguage`; the G21 design document (design only). The literal-text lint rule
`enterpriseforms/no-literal-interface-text` is an **error** for every in-scope directory, with 0 violations. C14b was not started.

**Interpretations made during implementation (recorded here; the owner may overrule).**
- **R-BF-10, option (a)** (*superseded at the closure: option (a) withdrawn, titles keep `<`/`>`; see §18.4*): a title derived from the form name (new draft root and first section title) and a v1/v2 root title lifted to v3
  have `<` and `>` removed (`FormLayoutCodec.DerivedTitle`); an empty result falls back to the section key or the first section's title.
  Without this, a form whose name contains `<` could never save a draft under v3.
- **Rule cycle path:** the designer shows a rule cycle with an arrow separator (`A → B → A`) instead of `Intl.ListFormat`, because a cycle
  is an ordered path, not a list.
- **PG-036 route:** `/app/forms/$formDefinitionId/translations`, next to the existing `/app/forms/$formDefinitionId/design` (the design text
  named `/app/designer/:id/translations`).
- **Console spec location:** `e2e-console/c14-console-language.spec.ts`, following the existing Console test layout (R-PW-1).

**Deviation, open (R-BF-6, G08).** AC-C14-22 and §3.5 ask for `ENABLE`/`FORCE` RLS on `form_definition_translations` with the same tenant
policies as `form_definitions`. No business table has RLS today (G08 open), so there is no policy to copy, and FORCE RLS without a tenant
context would block every read. The table instead has a tenant-safe composite foreign key, tenant-scoped store queries, insert-only runtime
grants with column-scoped UPDATE, no DELETE, and a schema-owned guard trigger. Stage B asserts RLS **parity** with `form_definitions` (neither
has RLS) and asserts the grants precisely. The literal RLS wording of AC-C14-22 is therefore **not met**; business-database RLS stays a
cross-cutting G08 decision.

**G21 (design only; gap open).** The G21 design document states the read-time gap: v3 layout translations are inside the registered layout
digest but are not verified at read time, and `form_definition_translations` rows (and the two new `form_definitions` columns) are unsigned,
like `form_definitions`. Nothing in C14 closes G21 (AC-C14-16 awaits owner review and the independent review RM-3).

**Pre-existing defect found (PX-C14-1; not fixed in C14).** During the final Playwright runs the business API kept business-database
connections that were never returned (idle up to two hours; last statement `ROLLBACK`), about 0.6 per browser test, until PostgreSQL refused
new connections (`53300`, max_connections 100) and sign-in returned `STORE_UNAVAILABLE`. The same growth was observed on `main` on
2026-11-21 (business-db at 82 connections after about 14 h) and was not investigated then. Aborted sign-ins do not reproduce it; the source
is not yet identified. It is not a C14 change and is not fixed here (no unrelated work). The final test runs restarted the isolated test
API before each chunk, as recorded below. It needs its own investigation before any long-running environment.

**Acceptance criteria reconciliation (which tests exist; results are under Verification).**

| AC | Status | Evidence / what is missing |
|---|---|---|
| 01 | Covered | Playwright three modes (every page in Explicit mode; BrowserDefault/OrganizationDefault on the shell); vitest |
| 02 | Covered | Playwright other tab / other device at next focus; Console cross-tab; vitest broadcast |
| 03 | Covered | lint rule (error; no rule self-test), catalog parity scans, `C14Text*` coverage contract tests, ten-language validation parity |
| 04 | Partial | framework statuses, antiforgery and unhandled-500 `detail` in contract tests; one live browser refusal; no test that classification never uses display text |
| 05 | Covered | vitest marking tests; Playwright form region, names outside the region, portal options and validation messages |
| 06 | Partial | rendering from codes and marked original evidence tested; no test that no path classifies by display text |
| 07 | Covered | contract `C14FormsDesignerTranslationTests`, `C14FormsLayoutCodecTests`; Stage B `C14FormTranslationTests`; PG-036 Playwright |
| 08 | Covered | contract freeze and round trip, Arabic/Devanagari vectors; Stage B restore byte for byte, `C14LayoutIntegrityTests` (read-time verification is the G21 gap) |
| 09 | Partial | contract and Stage B projection tests; no specific leak test for the search builder, comparison page or sharing-scope dialog; history/restore tested as closed |
| 10 | Partial | vitest chain incl. the Spanish-source case; Playwright; no test of the chain on related-form list labels or historical versions |
| 11 | Covered | contract comparison, completeness and publish impact; Stage B translation-only publish; vitest D9-9a; PG-036 Playwright |
| 12 | Covered | contract and Authority NFC tests; Stage B `C14VersionComparisonTests` |
| 13 | Partial | Stage B export identical across languages, with `labelLanguage`; stored values unchanged; document bytes and audit evidence text not asserted by a C14 test |
| 14 | Covered | contract legacy vectors and v2→v3 lift; vitest; Stage B upgrade keeps v2 bytes |
| 15 | Partial | French: 43 web pages and the Console pages at 320/768/1440 px and 200%/400% zoom with axe; English: 7 representative web pages and the earlier Console responsive spec only |
| 16 | Not automated | owner review of the G21 design; G21 open |
| 17 | Not done | C19 manual: ~~human French review,~~ NVDA/VoiceOver (human French review superseded by C-233) |
| 18 | Partial | Playwright Arabic RTL (dir, mirrored grid, tab order, isolated values, axe); logical spacing not asserted |
| 19 | Covered | contract name-translation tests (If-Match 428/412, soft removal, audit without text, authorized only); Stage B; vitest; Playwright |
| 20 | Covered | vitest selector and default rule; Playwright EN/FR combinations, source-only form, invalid `formLang` |
| 21 | Covered | vitest every Console page in French; Console Playwright in French, refusal rendered from its code |
| 22 | Partial | Stage B fresh schema and upgrade (baseline `d67626f0`), precise grants, naming tests; RLS wording not met (R-BF-6) |
| 23 | Covered | vitest ten-language catalog; Playwright validation messages and option labels in the form display language |
| 24 | Covered | vitest; Playwright browser without a supported language; Console follows the browser |
| 25 | Partial | Stage B one person in two organizations (API level); vitest with mocks; no browser test across two organizations |
| 26 | Covered | vitest pickers; Playwright native names in catalog order |

**Verification (Development/Test; isolated security-test stack; no production or Azure change).**
- **Focused Stage B (C-131 authorization):** first run at `c195d4be`, 25 classes: 23 passed, 2 failed (`C14FormTranslationTests` used a wrong
  restore request field name; `DesignerTests` still expected layout schema 2). Both were test defects, fixed in `6ffb44a9`; the two classes
  and three others passed on re-run. Final run at `97ae42cd` on a fresh stack: **39 classes (11 C14, 28 regression), 191/191 passed**. The
  backend is unchanged from `97ae42cd` to the PR head.
- **Playwright (E2E_PORT 5201, Console 5198; never concurrently with Stage B):** results by run, first runs included:
  - **Early run (`cd5a9c16`):** C14 web specs 15 passed, 5 failed, 10 did not run; Console 2 passed, 2 failed (spec defects and two
    product defects, fixed before run F).
  - **Run F (`e19ec499`):** C14 web 63 passed, 7 failed, 2 did not run; Console timed out (a setup-locator defect in the new Console
    spec); English regression 110 passed, 73 failed, 4 skipped, 102 did not run, almost all from business-database connection
    exhaustion (PX-C14-1).
  - **Run G (`ab6f39b8`):** C14 web 67 passed, 4 failed, 1 did not run. Two product defects found and fixed in `68f467b6` (dropdown
    options did not carry the form language and direction; PG-036 wrote option translations onto a draft's option snapshot entries,
    which the server refuses) and one spec defect in `9e09e2c4`.
  - **Run H (`9e09e2c4`, isolated test API restarted before each chunk because of PX-C14-1):** C14 web **72/72 passed**; Console
    **51/51 passed**. A defect in the orchestrator's run script re-ran the first 14 regression specs eleven times instead of advancing;
    their first pass was 75 passed, 3 failed, 4 skipped, 23 did not run. The other 41 regression specs then ran separately: 134 passed,
    19 failed, 37 did not run.
  - **Classification of the regression failures.** *Pre-existing, not C14, not fixed here:* `activity-field-scoped`, `record-history`,
    `record-lifecycle` and `record-restore` create a share without the development step-up that the share endpoint has required since
    C10 (#88), so their setup fails (PX-C14-2); `organization-administration` "a Security Administrator reads the overview…" fails axe
    `target-size` because the security navigation links overlap the notifications link at 1440 px, and fails identically on `main`
    `d67626f0` (PX-C14-3). *Environment:* `c13-pages` hit the per-user import limit left by earlier runs on the same stack;
    `AUTHORITY_NOT_READY`, a 502 and a missing trace file on the long-running stack; the remaining failures (Add field and Add user
    dialogs not closing, the Welcome heading not found) all passed when the 12 affected spec files were re-run on a freshly recreated
    stack. *Caused by C14 behaviour, test corrections in `b95e1a5d`:* `record-lookup` and `activity-field-scoped` expected the old
    fallback text for a 500 `INTERNAL_ERROR`, which now renders from its code; `regional-preferences` expected a default-language
    combobox (now a radio group of native names) and did not expect that saving French switches the owner's interface to French at once,
    which left the shared test organization in French and failed the specs that followed. `dashboard` (no section with rows on a fresh
    stack) and the Security Home 320 px scroll-region axe check passed on `main` and on the C14 head once the stack held data.
  - **Final check (`b95e1a5d` specs):** `regional-preferences`, `security-audit`, `dashboard` and `record-lookup` **26/26 passed**.
  - **Not achieved:** the English regression suite was not green in a single run. The specs blocked by PX-C14-2 were not re-run after the
    text correction, and the tests in their serial groups did not run. The full English matrix at every size and zoom covers seven
    representative pages only (AC-C14-15).
- **Frontend gate:** typecheck and lint pass (0 literal-text violations); vitest 156 files, 1200/1200 tests; build passes (`b95e1a5d`).
- **.NET gate (`scripts/ci/run_dotnet_tests.py`, Release):** 4671 passed, 0 failed, 223 authorized skips (`6b0bdd09`). The first gate run rejected two `[Fact(Explicit = true)]` handoff-row generators as never run (NotRunnable); they were removed in `6b0bdd09`.
- **Specifications:** manifest regenerated; strict validation passes.

**AI reviews (four Claude Code subagents with fresh read-only context; not independent human reviews).** Data and integrity: 0 blocking,
1 material (form-name concurrency token replaced by a row lock), 2 minor (NFC label comparison in the Authority; `<` in derived titles →
R-BF-10). Errors, audit and authorization: 0 blocking, 0 material, 4 minor (filter display names from codes, explicit assurance modes,
wording). Accessibility and Console: 0 blocking, 2 material (language marking inside the form region; a wider Playwright size and zoom
matrix), 8 minor. Completeness: 0 blocking, 3 material (one shared fallback-chain function; validation message language; user values
`lang=""`), 8 minor. All material findings were fixed; minor findings were fixed or recorded. The fixes were not re-reviewed by a further
review loop.

**Not done / open.** C14 formal acceptance; C19 manual review (~~French language,~~ NVDA/VoiceOver; French language review superseded by C-233); G21 (read-time verification, signed
translation rows); G08 business-database RLS; PX-C14-1; PX-C14-2 (four regression specs create shares without the development step-up, stale since C10); PX-C14-3 (security navigation links overlap the notifications link at 1440 px, axe `target-size`, also on `main`); the Partial acceptance criteria above; C14b (approved, not started); C15 not begun.

## 18. Final closure record (C-229, C-230; owner assignment of 2026-12-01; Development/Test; AI-reviewed only; not accepted)

**Starting state verified (2026-12-01 21:36 EST).** `main` `d67626f0` (C14 design, PR #103); the C13 R10 correction was integrated
before C14 implementation: PR #104 squash-merged as `198bdefa` (pinned head `a139663a`, decision C-226, focused Stage B 8 classes 35/35,
.NET gate 4404/0), post-merge CI green. PR #105 head `f13be046`: hosted CI and CodeQL green, 0 open code-scanning alerts. All fifteen
OD-C14 decisions are as approved in C-227 (§9). An orphaned Playwright loop from the previous session (its run script reset the spec index
inside a helper and never terminated, restarting the test API every ~20 minutes) was stopped with the owner's approval before any new
measurement. The four untracked Stage B files of the main worktree were left untouched.

### 18.1 Canadian language standard (C-229, permanent owner decision)

Canadian English (`en-CA`) and Canadian French (`fr-CA`) are the product language standards for every human-readable text and user-facing
document, for C14, C14b and every later milestone: `docs/governance/CANADIAN_LANGUAGE_STANDARD.md`, the bilingual glossary
`src/frontend/packages/i18n/GLOSSARY.md`, a binding note at the top of `CLAUDE.md` (agent instructions), and short requirements in
`README.md`, `docs/ui/UI_CONSISTENCY_STANDARD.md` §6 and `docs/testing/FAST_FEEDBACK_TESTING.md`.
- **English corrections (values only):** 36 strings in 10 catalogues — catalog→catalogue 19, Center→Centre 6 (Import/Upload Centre,
  dashboard and shell), behavior→behaviour 5, dialog→dialogue (prose only) 6 — plus one British form corrected (recognise→recognize). The
  Platform Console English catalogue had none. No catalogue key, route, code, ARIA role, serialized name or other stable identifier
  changed (checked by the AI delta review). Server-side English fallback sentences, OpenAPI summaries, stored audit reasons and the
  developer-only gallery were left unchanged (technical or immutable text, recorded).
- **French terminology pass:** about 194 value edits for consistency (Autorité d'autorisation as a proper name ~103, identifiant for
  ID 51, mise en correspondance for import mapping 23, métier for business 8, récupération for owner recovery 6, and single fixes); keys
  and parameter sets unchanged. French remains Claude-drafted Development/Test text until the mandatory C19 human Canadian French review [superseded by C-233, 2026-12-02: no human French review is required].
- **Enforcement:** `scripts/ci/check_canadian_spelling.py` (Python standard library; no new dependency) with
  `scripts/ci/canadian-spelling.json` (119 American and British variants, an explicit phrase allowlist and the list of user-facing
  documents) scans the string values of every English catalogue (keys, comments, imports and placeholders skipped) and the listed
  documents; it reports file, line and the Canadian form and never rewrites. 11 self-tests. It runs in the `ci.yml` specifications job and
  in `scripts/dev/test.ps1` (Levels 1 and 3). Result: pass (34 files).

### 18.2 PX-C14-1 — database connection exhaustion (root cause found; product defect; fixed in PR #106)

- **Measurements (read-only `pg_stat_activity`, sectest stack, before the fix):** business API: 25 idle runtime connections 10 minutes
  after start (oldest idle 10:38, none in a transaction, last statement `ROLLBACK`), 49 four minutes later (24 idle more than six
  minutes). Authority: 74 idle runtime connections after ~45 minutes, 96 eight minutes later (`max_connections` 100). Npgsql defaults
  (idle lifetime 300 s, pruning every 10 s) would have closed pooled idle connections, so these were checked out and never returned. One
  business connection string (no pool fragmentation); worker and secondary API healthy.
- **Root cause:** `BusinessStore.BeginScopeAsync` created the EF context and called `BeginTransactionAsync`; EF opens the connection
  first, and Npgsql checks the cancellation token only after renting a pooled connection. A request whose token was already cancelled
  (client abort, PB-07 cancellation on navigation, a page closed with requests in flight) threw after the connection was open, before any
  caller owned the context, so it was never disposed. `AuthorityStore.BeginScopeAsync` and `BeginReadOnlySnapshotScopeAsync` had the same
  defect, and the snapshot scope could also leave an open transaction if `SET TRANSACTION READ ONLY` failed. Both scope `DisposeAsync`
  methods skipped disposal when the rollback threw.
- **Fix (PR #106, `fix/px-c14-1-db-connections` `22ae1768`, from `main`):** dispose the context when beginning a scope fails; dispose
  transaction and context in nested `finally` blocks. Pool sizes, `max_connections`, isolation, read-only, write-fence, transaction,
  authorization, concurrency and integrity semantics unchanged. Tests: `BusinessStoreConnectionLifetimeTests` (4) and
  `AuthorityStoreConnectionLifetimeTests` (5) — EF interceptors reproduce the open-then-fail path without a database; without the fix
  3/4 and 4/5 fail, with it all pass. Hosted CI and CodeQL green on PR #106.
- **Live verification:** during the English regression cycle R2 (rebuilt stack at `2761278d`, 53 minutes, 299 browser tests, no API
  restarts), 53 read-only samples (one per minute): business-database client connections 3–12, Authority 5–9, **none idle for more than
  330 s** in either database; one Authority connection momentarily inside a transaction in 7 samples (ordinary work in progress). Before the
  fix, runs of the same size reached 49 business and 96 Authority connections. Isolated Testing stack only; not a capacity or production
  claim.

### 18.3 PX-C14-2 and PX-C14-3

- **PX-C14-2:** `activity-field-scoped`, `record-history`, `record-lifecycle` and `record-restore` now create their shares with the
  legitimate development step-up (`useDevelopmentStepUp: true`, as the C10–C12 specs do). No bypass and no assertion removed. AI-review
  item m-4: each share keeps one idempotency key across retries after an outcome that may have committed (5xx, network, 202 pending) and
  takes a new key only after a refusal, so a retry can neither duplicate a share nor replay a stored refusal; success is the 201.
- **PX-C14-3:** root cause `AppShellLayout.tsx` `CompactBar`: from 1280 px every primary link sat on one non-wrapping row, which for a
  Security Administrator (three extra links) overflowed onto the Notifications link. The compact bar now measures whether its links fit
  (`compactLinksFit`, ResizeObserver on the next frame) and otherwise offers the same destinations through its Menu button (nothing
  removed; the hidden list exposes no landmark). Found while testing: at 400% zoom the full header collapsed while it held keyboard focus;
  it now stays expanded while focus is inside it, and (AI-review item M-1) while a menu opened from it is open, so closing the account
  menu returns focus to a live trigger. Vitest 27/27 for the app shell; new `e2e/px-c14-3-navigation-targets.spec.ts` (English and French;
  320/768/1440 px, 200%/400% zoom; bounding-box overlap, 24×24 targets, axe including `target-size`, tab order with visible focus, menu
  focus return). Browser results: the first run of the new spec on the integrated stack (R2, `2761278d`) failed 10/10 — focus did not
  return to the account menu trigger. Root cause: Radix returns the focus a moment after the trigger's `aria-expanded` flips, and the
  header's next animation frame could run in between with the focus on `<body>`, collapse the header and make the trigger inert. Fixed in
  `416c0082`: after a header menu closes the header is held until the next `focusin`, with a 300 ms fallback; a new unit test reproduces the
  gap and fails without the fix (app shell vitest 16/16). Targeted rerun at `416c0082`: **10/10 passed** (English and French; 320/768/1440
  px; 200%/400% zoom).

### 18.4 Interpretation dispositions (owner assignment of 2026-12-01)

| Item | Disposition |
|---|---|
| R-BF-6 (RLS) | **Assigned to PRD-5 by the approved roadmap; not satisfied.** No business table has RLS (verified: RLS exists only in Authority schemas). The owner-approved roadmap (C-193) places business-table RLS (CLAUDE.md §11 #36, G08) in **PRD-5**, the same assignment C11 and C12 used for their new tables; that is an approved later-milestone assignment, so RLS on `form_definition_translations` is not a precondition of C14 integration. AC-C14-22's RLS wording stays **not met**; the table is added to the PRD-5 RLS list. Tenant isolation independent of RLS is verified: tenant-safe composite FK, tenant-scoped store queries, insert-only runtime grants with column-scoped UPDATE and no DELETE, schema-owned guard trigger (Stage B `C14LocalizationSchemaTests`), and the name map returned only where the form name is authorized (contract `C14FormsNameTranslationTests`, Stage B `C14NameTranslationTests`). No business-database RLS was implemented in this assignment |
| G21 | **Design only; open.** Translations inside v3 layouts are covered by the registered layout digest but are not verified at read time, and `form_definition_translations` rows (and the two new `form_definitions` columns) are unsigned, like `form_definitions`. C14 does not weaken an existing integrity guarantee: no previously verified read path stopped verifying, the layout digest still covers the translations, and no translation is used for authorization, approvals or matching (AI delta review item 6). The implementation and verification obligation stays explicit (G21; PRD-7 independent review) |
| R-BF-10 (`<`/`>` in titles) | **Option (a) withdrawn; preserve and escape.** No binding requirement mandates removing characters; the removal existed only because the v3 reader extended the "no markup" convention of labels to the root title. Now the layout root title and section titles (every schema version) and their v3 translations, and form-name and description translations, may contain `<`/`>` exactly as the source name may; every other layout text still refuses markup. `FormLayoutCodec.DerivedTitle` is deleted; stored names and titles are never altered; the Stage A create route writes the pre-C14 bytes again (AI-review m-1, m-2). Every sink was reviewed (React text only, no `dangerouslySetInnerHTML`/`innerHTML` in any app or package, JSON escaping of `<` in stored layouts, titles never in CSV cells or HTML output); contract, vitest and Stage B tests assert verbatim storage and literal-text rendering of `A<B> & <script>alert(1)</script> "q"` |
| Rule-cycle arrow path | **Approved with the owner's conditions, now met.** The arrow is visual only (`aria-hidden`); assistive technology reads a localized connector (`designer.rules.cyclePathConnector`: "leads to" / « mène à »), field names carry their source-language marking, and the path is shown only in the designer under design authority (no unauthorized field names) |
| PG-036 route | **Approved:** `/app/forms/$formDefinitionId/translations`, next to the designer route, under the same design authority; direct links and navigation consistent |
| Console spec location | **Approved with the owner's condition, now met.** `e2e-console/c14-console-language.spec.ts` is discovered by `playwright.console.config.ts` (63 tests in 5 files listed). The hosted browser workflow `stage-b-integration.yml` had never run the Console configuration (pre-existing gap for every Console spec); it now runs it against the isolated sectest console (release-only workflow, C-131; added, not executed here) |

### 18.5 Acceptance-criteria reconciliation (final)

Final classification after the closure work (Development/Test; "Covered" means automated tests exist and passed in §18.6; none is an
acceptance).

| AC | Final status | Added at the closure / remaining gap and its classification |
|---|---|---|
| 01 | Covered | unchanged; the three-mode Playwright spec passed in the closure run |
| 02 | Covered | unchanged; cross-tab and next-focus Playwright passed; Console cross-tab in the Console run (63/63) |
| 03 | Covered | unchanged |
| 04 | **Partial** | added: architecture `C14DisplayTextClassificationTests` (backend, Authority, Console, shared) and vitest `noDisplayTextClassification.test.ts` (frontend, 0 hits); two findings fixed (typed `CommandRejected`; comparison `LabelMissing`). **Gap (pre-existing code found by the new scan; deferred to C16 with justification):** three paths still classify by text — `FieldSearchIndexedEngine` parses the Authority's problem detail (fails safe), the Authority `ContentService` `AwaitingArchive` message, the operator-only `SealThroughputCommand` "429" text. Each needs a structured field in the Authority contract. They are in the scan's exact allowlist as open findings, so any new instance fails CI *(superseded by §18.10, C-235)* |
| 05 | Covered | unchanged |
| 06 | **Partial** | the same scan and the same three open findings as AC-04 *(superseded by §18.10, C-235)* |
| 07 | Covered | unchanged |
| 08 | Covered | unchanged; read-time verification of translations is the G21 gap (§18.4), not claimed |
| 09 | Covered | added: contract `C14ProjectionLeakContractTests`; Stage B `C14ProjectionLeakTests` (search builder, comparison, publish impact, a manager's projection, share list, details and effective scope); vitest `AdvancedFieldSearch.c14`, `shareScope.c14`, `versionComparison.c14`, `sourceDigestBoundary` |
| 10 | Covered | added: vitest `RecordPage.c14` (related-form list labels, historical versions, Spanish source with only English shown as `en`); Playwright related-form list labels |
| 11 | Covered | unchanged |
| 12 | Covered | unchanged |
| 13 | Covered | added: Stage B `C14UnalteredContentTests` (values, document SHA-256 and original file name, audit evidence bytes unaltered under `en`/`fr`/`ar`) |
| 14 | Covered | unchanged; R-BF-10 keeps v1/v2 titles with `<` readable (contract and Stage B) |
| 15 | Covered | added: the English counterpart of the full page matrix (43 pages, five sizes, axe, overflow, clipping), the English Console matrix, English keyboard operation of PG-036 and the form-language selector, the PX-C14-3 navigation spec |
| 16 | Owner action | the G21 design is delivered; acceptance for independent review (RM-3) is the owner's decision; G21 stays open |
| 17 | Not done (C19) | manual by design: ~~human Canadian French review~~ (superseded by C-233), NVDA/VoiceOver on French pages and an Arabic right-to-left form |
| 18 | Covered | added: vitest `logicalSpacing.test.ts`; Playwright computed inline spacing of the Arabic form |
| 19 | Covered | unchanged; R-BF-10 aligns name-translation rules with the source name |
| 20 | Covered | unchanged |
| 21 | Covered | unchanged; Console run 63/63 |
| 22 | **Partial** | RLS wording not met; **assigned to PRD-5 by the approved roadmap** (R-BF-6, §18.4); tenant isolation verified without RLS |
| 23 | Covered | unchanged |
| 24 | Covered | unchanged |
| 25 | **Partial** | added: Stage B `C14OrganizationPreferenceIsolationTests`; Playwright organization-scoped cross-tab messages and a person switch in one document. **Gap (deferred with binding justification):** the browser case of one person in two organizations needs in-session organization switching, which does not exist; design §12 makes it an MO-2 criterion. The spec runs when `E2E_C14_TWO_ORGANIZATION_PERSONAS` names such a fixture, and is skipped (saying so) otherwise |
| 26 | Covered | unchanged |

Summary: 20 Covered; 4 Partial — 04 and 06 (three pre-existing findings, C16) *(superseded by §18.10, C-235)*, 22 (RLS, PRD-5), 25 (browser two-organization case,
MO-2); 16 owner action; 17 manual (C19). No mandatory Development/Test automation is missing: every remaining gap is a recorded deferral to
a named milestone or a manual review.

### 18.6 Verification (Development/Test; isolated sectest stack; no production or Azure change)

- **Stage B (focused classes only; C-131; images rebuilt for each batch; the 39-class run was not repeated):** `C14FormTranslationTests`,
  `C14LocalizationUpgradeTests`, `C14LayoutIntegrityTests`, `C14NameTranslationTests` 9/9 at `c021b153` and 9/9 at `2761278d`;
  `C14ProjectionLeakTests`, `C14UnalteredContentTests`, `C14OrganizationPreferenceIsolationTests`, `C11AccessRequestTests`,
  `C14VersionComparisonTests`, `FormVersionComparisonTests`, `C14LanguagePreferenceTests` 16/16 at `54c176da`; `PlatformConsoleStackTests`
  7/7 at `416c0082` (it registers the Console's synthetic operators after a rebuild). Every first run passed.
- **English regression cycle R2** (one controlled cycle at `2761278d`). Each of the 56 non-C14 spec files ran exactly once, in six chunks
  of ten, with `retries: 0`, a lock against duplicate runs, no API restarts, and a pause on infrastructure signatures, which never
  triggered. Result: 273 passed, 15 failed, 4 skipped, 7 did not run (serial suites behind a failure), 53 minutes. Every failure is
  classified:
  - 10 `px-c14-3-navigation-targets`: **product defect** introduced by the closure's own M-1 fix (the focus-return race, §18.3), fixed in
    `416c0082`.
  - `accused-workflow` (`MALWARE_DETECTED`), `activity-field-scoped` ("record created"), `people-administration` ("owns N active
    record"): **stale test expectations** of pre-C14 raw codes and server sentences, which C14 replaces by catalogue text (OD-C14-12 B).
    The second was hidden behind PX-C14-2 until now. The people spec now also asserts that the server sentence is absent. Product note:
    the number of owned records lived only in the server sentence and is no longer shown; a structured count is a recorded C16 item *(superseded by §18.10, C-235)*.
  - `owner-recovery-objection`: **environment** — the Console's synthetic operators are registered by `PlatformConsoleStackTests`, which
    had not run on the rebuilt stack.
  - `people-recovery-restrictions` (one test): **environment** — one `ERR_CONNECTION_FAILED` to the local Vite test server; the next test
    of the same file passed.
- **Targeted reruns at `416c0082`** (the seven affected files, each once): 28 passed, 2 failed, 1 skipped (the gated two-organization
  case), 1 did not run. Both failures were first runs of steps that earlier failures had masked:
  - `accused-workflow` reached a further stale label ("record updated"; C14's label is "Record edited"), fixed in `cb71eb8c`.
  - `people-administration` "an owner change is only a proposal…" did not show the just-recorded proposal within 20 s. One diagnostic
    rerun of both files at `cb71eb8c` passed 5/5. However, the proposal test then only checked the proposal the first run had recorded,
    so it does **not** prove the first case. Recorded as an open, not reproduced observation on a path C14 did not change (the dialog's
    mutation, its invalidation and the proposals query are as on `main`; C14's only backend change on this path adds typed `reason` codes to refusals, and the proposals list reads the Authority roster live, without a cache). Assessed as not a C14 product regression; any pre-existing intermittent cause stays an open observation. No further reruns (bounded).
- **C14 browser specs (`2761278d`):** 112 passed, 1 failed, 1 skipped (two-organization gate). The failure (`c14-organization-language`)
  was a test synchronization defect: its English baseline was indistinguishable from the browser fallback, so the server-side change could
  race the tab's first preference read. The baseline is now French, which only a completed read can produce. Passed (1 skipped) at
  `416c0082`. The client's validation of foreign and malformed messages was checked and is strict (exact shape, organization id, revision
  pattern).
- **Platform Console (`playwright.console.config.ts`):** the run at `2761278d` refused to start (operators not registered; see above);
  **63/63 passed** at `416c0082`, including the new English/French Console matrix.
- **PX-C14-1 live check:** §18.2.
- **Frontend, .NET and specification gates:** .NET at `cb71eb8c` (first run): Release build with warnings as errors, 0 warnings; 4714 passed, 0 failed, 223 authorized skips (architecture 279, Authority 2356, contract 1971, integrity 85, Console 23), CI script self-tests 48/48. Frontend at `cb71eb8c` (first run): ESLint, workspace type check, C14 e2e type check, vitest 1237/1237 in 164 files, production build; Canadian spelling check (11 self-tests; 34 files, 119 variants) passed. After the second AI review fixes (`85652f8f`, frontend and workflow only): ESLint, workspace type check, vitest 1237/1237 and the build passed again; app shell vitest 16/16 with the narrowed header lock; the six edited browser specs compile (`playwright test --list`). Strict specification validation after regenerating the manifest: passed.

### 18.7 AI delta review (one fresh-context Claude Code subagent; not an independent human review)

Scope `f13be046..54c176da`: 0 blocking, 1 material, 6 minor. **M-1** (header collapsed under an open account menu, focus lost) fixed;
**m-1/m-2** (v1 section titles with `<` unreadable; Stage A heading divergence) fixed; **m-3** (this record still described option (a))
fixed by §18.4; **m-4** (retry duplicates) fixed as described in §18.3; **m-5** (the architecture scan reads one line at a time, so a
check split over two lines or a property pattern would be missed; no current instance) recorded; **m-6** (client schema comment) fixed.
The review confirmed the PX-C14-1 disposal logic, values-only spelling changes, R-BF-10 sink safety and that nothing in the delta widens a
restricted reader's projection. **Second AI delta review** (one further fresh-context Claude Code subagent; scope `54c176da..cb71eb8c`, i.e. every fix after the first
review, including the focus-return fix): 0 blocking, 0 material, 4 minor. Fixed: the share-retry helpers keep their key on
`IDEMPOTENCY_CONFLICT`, so a command already existing under the key can never lead to a second share; the hosted workflow also collects the
`platform-console` logs; the header lock is narrowed to menu triggers (`[aria-haspopup="menu"][aria-expanded="true"]`) so a future
disclosure cannot hold the header open. Not changed, with reason: the AC-25 spec's English end state can only come from a successful
re-read, because a failed refetch keeps the last French data (`FormattingSync` reads `preferences.data`). The review checked and found
correct the hook's timer, listener and observer cleanup, the localized cycle connector, the R-BF-10 v1/v2 title rules and sinks, and the
console configuration's isolation; it accepted the two loosened assertions (the owned-record count, the Stage A title string) as
justified. The fixes after this second review were checked by unit tests and the gates; they were not reviewed again. Display-text classification findings of the new architecture scan: two fixed (access-request
rejection now a typed `CommandRejected` flag; comparison `LabelMissing` from the element), three recorded open with justification
(`FieldSearchIndexedEngine` parses the Authority problem detail, fail-safe; Authority `ContentService` `AwaitingArchive` message code;
operator-only `SealThroughputCommand` "429" text) — each needs a structured contract field (→ C16 hygiene) *(superseded by §18.10, C-235)*.

### 18.8 Open after closure

C14 formal acceptance; C19 (~~human Canadian French review~~ [superseded by C-233], the other eight languages' validation messages, NVDA/VoiceOver on French pages
and an Arabic RTL form); G21 implementation and PRD-7 independent review; PRD-5 RLS for `form_definition_translations`; MO-2 for the
browser two-organization case of AC-C14-25; the three open display-text findings *(superseded by §18.10, C-235)*; staging (PB-12) and production evidence; independent
third-party assessment. Not production-ready.

### 18.9 Integration (C-231; owner assignment of 2026-12-01 §10)

The fourteen conditions of §10 were checked before each merge: approved decisions incorporated (§9, §18.4); mandatory Development/Test verification passed (§18.6); acceptance criteria reconciled (§18.5); no unresolved material security or reliability defect; every English regression failure assessed (§18.6); PX-C14-1 resolved with a live check (§18.2); G08 (PRD-5) and G21 recorded; the Canadian language standard documented and enforced (§18.1); both AI delta reviews complete (§18.7); signatures verified (222 commits on PR #105, both commits on PR #106, all `valid`); final CI-equivalent gates passed; hosted CI and CodeQL passed at the exact head `d43398c0` with 0 open code-scanning alerts; strict specification validation and OpenAPI/client drift checks passed; A-24 effective.

- **PR #106** (PX-C14-1) squash-merged into `main` `fd437ddc`, pinned to `22ae1768`; tree identical to the head; signed history in `archive/px-c14-1-head-22ae1768`; post-merge CI and CodeQL on `fd437ddc` passed.
- `main` merged into `c14/integration` by a signed merge `d43398c0` (no content change: the same fix was already merged from its branch).
- **PR #105** squash-merged into `main` `efd8b32e`, pinned to `d43398c0`; tree identical to the head; squash commit signature verified; signed history in `archive/c14-final-head-d43398c0`. Post-merge CI on `efd8b32e`: `ci` (.NET, frontend, specifications and manifest, Docker Compose profiles) and CodeQL (`Push on main`, four languages) all completed successfully.

**Status:** C14 is implemented and integrated in Development/Test; **formal acceptance pending**. Open: §18.8. Not production-ready.

### 18.10 Post-integration residual corrections (C-235; 2026-12-02; Development/Test; AI-implemented and AI-reviewed, not independent)

Branch `fix/c14-residuals` (from `main` `919b6394`). Owner-authorized narrow corrections of three C14 residuals and one C-191
documentation gap. Nothing here is an acceptance. The earlier statements in §18.5–§18.8 marked *(superseded by §18.10, C-235)* are kept
as the record of the closure state.

- **AC-C14-04 and AC-C14-06 → Covered (Development/Test).** The three remaining server paths that classified by display text now decide
  by typed fields. The architecture scan's allowlist has **0 open findings**, and a new test (`AllowlistHasNoOpenFindings`) keeps it at
  zero in CI; the frontend scan's allowlist was already empty.
  - The Authority's private error contract (`ErrorResponse`) gains optional `condition_number`, `limit_kind` and `owned_record_count`,
    written only when present (every other error body is unchanged). `FieldSearchIndexedEngine` reads them and never parses the detail;
    its fail-safe defaults are kept (condition 1; limit kind `records`). Classification: presentation only (which condition the message
    names, the limit-kind reason); the refusal was and is decided by the error code.
  - The Authority batch verifier recognizes an undelivered content checkpoint by a typed `NotReadyReason`
    (`AuthorityException.AwaitingArchive()`; the wire detail stays `AwaitingArchive`). Classification: business logic next to the
    SEC-P12 release gate; both paths release nothing, so it was and stays fail-closed.
  - The operator-only seal-throughput diagnostic labels throttling from the signing provider's typed HTTP status (429), not from the
    message text. Classification: operator measurement output only.
- **Owned-record count restored.** Refusing to disable a member who still directly owns active records again shows the number.
  - The Authority returns `owned_record_count` only after the owner-actor, not-self and step-up checks, as a count of the
    organization's directly owned active records, never record identifiers or names. The same number was already in the server's
    English detail before.
  - The business API emits reason `OWNS_ACTIVE_RECORDS` with the plural parameter `count`. The client renders it from the `en` and `fr`
    catalogues with plural forms; the parameter type `pluralCount` is enforced to be used by plural messages only, and every other
    numeric parameter keeps grouped formatting.
  - An idempotent replay of a rejected command carries no count and shows the code's title only.
- **Owner-proposal observation (`people-administration`, §18.6): not established.** The dialog's success handler invalidates the
  proposals query, and the list reads the Authority roster live. An unconfirmed hypothesis is recorded: the roster read passes the
  Authority gate, which can answer 503 briefly after a commit; the client retries "unavailable" reads 6 × 500 ms (about 3 s); if
  archive delivery takes longer under load, the refetch gives up and the panel keeps the previous data. Confirming it needs a browser
  run; no change was made.
- **C-191 trust boundary.** `PHASE_C9_STATUS.md` §11.9 and the headers of `FormPublicationAbandonmentAttestor` and
  `FormPublicationAbandonmentVerifier` now name the in-model hostile BusinessDb administrator, who can steer the rows recovery reads and
  obtain a false "never committed" attestation for a committed publication still pending in the Authority. The impact is bounded to
  the BF-1 search-approval barrier (no grant, no decryption, no head rollback, no new capability); it is subsumed by OD-3 / G21 and
  closes with G21.
- **Focused Stage B findings at `67fbc16f` (orchestrator run).**
  - `ProtectionReconciliationTests.AnArchiveOutageNeverYieldsACompletionWithoutAuthorityEvidence` asserted the Problem Details `detail`
    "AwaitingArchive". The business API has replaced the 5xx detail by a fixed diagnostic since C14 (`efd8b32e`, OD-C14-12 B), so this
    is a stale test expectation from C14, not a regression of C-235 (the Authority still answers `AUTHORITY_NOT_READY` with detail
    `AwaitingArchive`). The archive cause is now structured: a closed organization gate sets the Authority's typed `not_ready_reason`
    (`AwaitingArchive` / `AwaitingProjection`, wire detail unchanged), and the business API emits reason `AWAITING_ARCHIVE` /
    `AWAITING_PROJECTION` on the 503, rendered from the `en`/`fr` catalogues. The Stage B assertion reads that reason (and
    `retryable`) instead of the text; its strength is unchanged.
  - `TeamMembershipReconciliationTests.RC05AnOperationLeasedByACrashedWorkerIsTakenOverOnlyAfterTheLeaseExpires` (lease owner null
    4 s after the workers restart): unrelated to C-235 (no team-membership, lease or worker code changed); assessed as timing — the
    12-second injected lease runs while the worker container is restarted, so a slow restart lets it expire before the 4-second check.
    Not changed; to be confirmed by one rerun.
- **Rollout note (review m-3):** deploy the Authority before the business API. A new business API against an older Authority is
  fail-safe, but it reports condition 1 for every indexed field or operator refusal and limit kind `records`.
- **Robustness note (review m-6):** an ill-typed optional field in an Authority error body makes the business adapter fail to parse the
  whole body; it then falls back to a generic code with the same status. The outcome stays fail-closed and the Authority is the trusted
  producer; recorded only.
- **Verification:** .NET Release build with 0 warnings; architecture tests, the full Authority suite and focused contract tests;
  frontend type check, lint and focused vitest; the Canadian spelling check; strict specification validation after regenerating the
  manifest. Exact counts are in the C-235 lane report. One AI code review (a fresh-context subagent, not independent) found 0 blocking
  defects in behaviour; its minor items were fixed or are recorded above. The lane did not run Docker, Stage B or Playwright.
- **Focused Stage B (orchestrator; owner release-testing authorization of 2026-12-02 §16, C-131; isolated `enterpriseforms-sectest`
  stack; no rerun loop):**
  - Run 1 at `67fbc16f` (fresh stack, images rebuilt): `MembershipAdministrationTests`, `IndexedFieldSearchEngineStackTests`,
    `IndexedSearchQueryStackTests` passed; `TeamMembershipReconciliationTests` 30/31 (RC05) and `ProtectionReconciliationTests` 13/14
    (the stale C14 expectation above).
  - Run 2 at `65c11add` (images rebuilt; machine heavily loaded by parallel C14b lane builds): `TeamMembershipReconciliationTests`
    31/31 (RC05 confirmed as timing), `MembershipAdministrationTests` passed; `ProtectionReconciliationTests` 13/14
    (`TheCatalogueCeilingEndsIncompleteAndExpiredSnapshotsAreRenewedSafely`: Incomplete instead of Complete) and
    `IndexedSearchQueryStackTests` 20/21 (shadow matrix: a verified scan answered `SEARCH_VERIFICATION_UNAVAILABLE:AUTHORITY_UNAVAILABLE`).
    An AI analysis found no path from the C-235 change to either (the reconciliation and search paths are unchanged); both were
    assessed as load. The class gained diagnostic failure messages (same assertions) at `2a9834ec`.
  - Run 3 at `2a9834ec` (images rebuilt; one isolated run of the two classes): `ProtectionReconciliationTests` 14/14 and
    `IndexedSearchQueryStackTests` 21/21 passed.
  - Result: every affected class passed on its latest run; three single failures were classified (one stale C14 test expectation, fixed;
    two load-induced, passed in isolation). No assertion was weakened.

**Status:** unchanged. C14 is implemented and integrated in Development/Test; formal acceptance pending; open items §18.8 except those
marked superseded. Not production-ready.
