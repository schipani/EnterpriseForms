# BL-LANG-02 — Regional Language Variants and Language Pack Architecture: revised architecture proposal (v2)

- **Status:** proposed (C-249, provisional number), **not approved**. Investigation and architecture design only: no application code, schema, Authority
  state, language entitlement, catalogue, translation or environment was changed. Nothing here authorizes implementation or C19. Every decision marked
  *proposed* below is a recommendation prepared for owner review; **none is owner-approved**.
- **Revision:** v2, 2026-12-05. v1 (commit `2b2b78aa`) proposed Canadian bases plus overlays over a thirteen-code language row. v2 keeps the pack model and
  replaces the identifier, entitlement and preference architecture with an **independent interface-locale dimension** after the owner's follow-up
  investigations (§1). v1 text remains in git history and its decisions are preserved in §1 and §23.
- **Owner assignment:** 2026-12-05, High; to be reconciled before C19. Runs in parallel with BL-DOCSEC-01 (PR #128, untouched).
- **Baseline:** `origin/main` `6a1eb88a` (after BL-LANG-01 #125, BL-UX-02 #126, BL-UX-02a #127). Read-only repository investigation; every claim
  below cites a file. Linguistic reference sources are named but were **not** fetched in this assignment; WP-A must confirm each before use.
- **Review status:** AI design reviews only (§22). Not independent human reviews, and not formal acceptance.

## 0. Summary and recommendation

The owner requires five independently selectable interface locales: `en-CA`, `en-GB`, `en-US`, `fr-CA`, `fr-FR`. EnterpriseForms is an international
product, so an organization must be able to enable any non-empty combination of them (for example `en-GB` only, `en-US` only, `fr-FR` only, or
`en-CA` and `fr-CA`) **without any Canadian locale being mandatory or selectable by default**. Canadian base text may stay in the product as a
technical fallback resource only.

**Finding.** Today one identifier space (`en`, `fr`, and eight more) does four jobs at once: the Canadian interface pack, the English or French
form-content family, the always-entitled invariant, and the organization and user language preference. The Authority, the business seam, the Console
and the database all assume that `en` is mandatory. That assumption is historical, not technical (§3.3). The only real technical needs behind it are a
bundled fallback pack, English as the meaning of legacy form content with no declared language, and an English seed in reference names; none of them
requires `en` to be entitled to an organization.

**Recommendation.**

1. **Independent interface-locale dimension.** Five canonical BCP 47 tags (`en-CA`, `en-GB`, `en-US`, `fr-CA`, `fr-FR`) live in their own registry, their
   own Authority entitlement row and their own user and organization fields. The ten form-content language families (`en`, `fr`, `es`, `it`,
   `zh-Hans`, `de`, `pt`, `ar`, `hi`, `ru`), their signed layouts, translations and digests are **unchanged in phase 1**. `supported_languages` and its
   reference digests are not touched (§4.2).
2. **Pack model (kept from v1):** Canadian packs (`en-CA`, `fr-CA`) remain complete typed bases; `en-GB` and `en-US` are sparse overlays; `fr-FR` is a sparse
   overlay over `fr-CA`. Measured overlay size is about 4–10 % of messages (§4.3). Base packs are a technical fallback, never selectable unless entitled.
3. **No interface locale is mandatory.** The interface invariants are a non-empty effective set that contains the organization default (§7.2). English
   stays mandatory only for **form content** in phase 1 (§12); relaxing it is phase 2.
4. **Entitlement:** a new Authority-owned row (permitted, awaiting, enabled, default interface locale, revision), not a new signed head and not a change
   to the BL-LANG-01 row. Absent state means the **legacy baseline**, derived and never "all supported". Old images cannot read the row; widening by an old business image is prevented by the capability floor of §7.7 (§7).
5. **Two stored user preferences behind one Language card:** an interface-locale preference (new nullable fields) and the existing content-display
   language. Each resolves independently with explicit > organization default > browser > fallback (§9).
6. **Pre-authentication:** every shipped, ready locale is usable before sign-in, with a deployment-configurable default and a session-only picker (§10).
7. **Readiness gate:** a locale can be permitted only when its resolved pack passes the objective readiness checks and its registry row is `ready` (§4.5).
8. **Extension:** one reviewed locale manifest generates the frontend, business and Authority constants; a sixth locale needs a code release (frontend, business and Authority builds) and **no schema or data migration** (§17).

Estimated implementation: phase 1 about 35 / 58 / 92 agent-hours, phase 2 about 6 / 10 / 18, about 40 % elapsed with two or three lanes (§20).
Outstanding owner decisions: §23.

## 1. Revision history and decision reconciliation

| Step | What happened | Effect |
|---|---|---|
| v1 (`2b2b78aa`) | Option C (Canadian bases plus overlays); stored keys `en`/`fr` kept with a canonical tag attribute; supported set 10 → 13; row-less default frozen to ten; family predicate (v1 §6.1 item 4) | Proposed; defects found by review were fixed in v1 (§22.1) |
| Owner decision package (no approval) | OD-RL-1…OD-RL-11 analyzed by three agents; revised estimate about 31 / 50 / 81 | Owner requested the follow-up analysis; **no approval has been given** |
| Follow-up investigation 1 | OD-RL-3 (mandatory Canadian English) and the parent-prerequisite family rule examined for an international product | Mandatory English found to be a historical assumption; the parent-prerequisite rule rejected because it still requires `en-CA` for `fr-FR`; an independent dimension recommended |
| v2 (this document) | Three read-only agents (Authority/security/DR; extensibility/portability; sequencing/design review) plus one fresh independent AI review (§22.3) | The architecture below; OD-RL-12…OD-RL-23 added; OD-RL-11 and OD-RL-19 merged (§5.4) |

What changed from v1, in one table (full decision history is in §23):

| v1 element | v2 disposition |
|---|---|
| Thirteen-code `supported_languages`, `parentLanguageCode`, `localeTag` attributes | **Withdrawn.** They would change the reference table digest, force a catalogue version bump and leave the LANGUAGE type unverified until rebuilt. The five locales live in a new manifest, not in `supported_languages` |
| Stored keys `en`/`fr` doubling as locales (OD-RL-1 A) | **Superseded.** `en`/`fr` remain family keys for form content and the legacy baseline; the new dimension uses canonical tags |
| Parent-prerequisite family rule and the family predicate (v1 §6.1 item 4) | **Withdrawn.** There is no collision once the keys are distinct |
| Frozen row-less baseline across about eight code paths (v1 §6.1 item 2) | **Replaced** by one derived legacy rule in the new row's reader (§7.3). The old paths are untouched |
| Authority CHECK relaxation to thirteen codes | **Not needed in phase 1** (the existing row is not touched); the new row uses a shape-only CHECK (§7.1) |
| `en` always permitted (OD-RL-3 A) | **Replaced** by "no mandatory interface locale" (OD-RL-3); form-content English preserved in phase 1 (OD-RL-15) |
| One language preference | **Split** into interface locale and content display language behind one card (OD-RL-13) |
| fr-FR typography row (v1 §4.1) | **Corrected and removed** (§5.1, OD-RL-7) |
| "Restore only narrows" (v1 §6.3) | **Corrected:** a restore can widen (§7.6, §16) |
| OD-RL-11 and a proposed OD-RL-19 | **Merged** into one governance statement (§5.4) |

## 2. Backlog reconciliation

| Source | Finding |
|---|---|
| GitHub issues | #43–#47 only (deployment, licensing, billing, browser encryption, large files). No language item. No duplicate created. |
| `docs/decisions/PHASE_C_DECISION_LOG.md` | C-245 (BL-LANG-01), C-246/C-247 (BL-UX-02/02a) are the only language backlog entries. C-245 states: *no new language packs, no new interface languages*. |
| `docs/architecture/BL_LANG_01_LANGUAGE_ENTITLEMENTS.md` | BL-LANG-01 is availability and entitlement over the existing ten. BL-LANG-02 is its natural follow-up, not a duplicate. Its invariant 1 (English always permitted) are amended for the interface dimension only (§3.3). |
| `docs/architecture/PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md` §3.1, §3.6, I-C14-2, OD-C14-5, AC-C14-01, AC-C14-24 | Two interface packs; the other eight languages render the English interface; form content in any of the ten. AC-C14-01 and AC-C14-24 pin the pre-sign-in behaviour (browser language, else English) and are amended by §10. |
| `docs/governance/CANADIAN_LANGUAGE_STANDARD.md` (C-229, C-233) | `en` and `fr` catalogues **are** `en-CA` and `fr-CA`; AI linguistic review, no mandatory human review. |
| `docs/testing/C19_DEFERRED_VERIFICATION_REGISTER.md` | C19-V-05, V-32 cover bilingual review; nothing regional. |

**Registration (this PR):**
- **BL-LANG-02**, *Regional Language Variants and Language Pack Architecture*, High, reconcile before C19: decision-log entry C-249 (provisional), a roadmap
  row before Phase C18 and one deferred verification row C19-V-35. Status in all three: **proposed, not approved**.
- **BL-LANG-03 (proposed backlog item)**, *Canadian-specific defaults and examples audit*: the Canadian-specific dependencies that are not interface
  language (OD-RL-16): `FALLBACK_SETTINGS` (`America/Toronto`, `en-CA`) in `packages/ui/src/formatting.ts`, Canadian provinces and "Canadian default" labels
  in Help and UI examples, default organization suggestions by country, import number presets and similar. Registered as a roadmap row and in the same
  decision-log entry; **not part of BL-LANG-02 implementation scope**.
- Decision numbers are provisional: open PRs #128 to #131 also claim C-248 to C-250 and edit the same registration files, so numbers and the C19 row are
  taken at merge time (§20.4).

## 3. Current implementation assessment

### 3.1 Notions that already exist (they do not share one mechanism)

| Notion | Where | Identifiers | Mechanism |
|---|---|---|---|
| **Interface language** (which text pack renders) | `src/frontend/packages/i18n/src/language.ts` (`INTERFACE_LANGUAGES = ["en","fr"]`, `renderedInterfaceLanguage`), `text.ts` (`createText({ en, fr })`, typed `Translation<typeof en>` parity), `source.ts`, `document.ts` | generic `en`, `fr` | 48 `en` + 48 `fr` catalogue files, about 9 000 messages each; typed parity; one language source per application |
| **Language preference / entitlement / catalogue** | `UserPreferences/PreferenceHandlers.cs`, `RegionalCatalog.cs` (ten), `Organizations/Catalogues/**`, Authority `OrganizationLanguageEntitlementRow.cs` | the ten family codes | per-user mode and code; organization default; C14b `LANGUAGE` policy; BL-LANG-01 permitted/awaiting |
| **Form-content language** | `FormDefinitionTranslation.cs` (`FormLanguages.All`), `FormDefinitionEntityConfigurations.cs` (`FormLanguageSql`, CHECK), layout v3 codec, `packages/form-renderer/src/translations.ts`, `packages/i18n/src/fallback.ts` | the ten family codes, exact case-sensitive | per-text chain: display language → same primary subtag → `en` → source |
| **Regional formatting** | `packages/ui/src/formatting.ts`, `RegionalCatalog.cs` presets, `RegionalPreferencesCard.tsx` | preset keys with locale tags `en-CA`, `en-GB`, `en-US`, `fr-CA`, `fr-FR`, `de-DE`, … | Intl with `{ timeZone, datePreset, numberLocale, language }`, four independent settings |

### 3.2 Where generic and regional identifiers appear, and where the language set is copied

- **Generic only:** `SUPPORTED_LANGUAGES`, `NATIVE_LANGUAGE_NAMES`, `INTERFACE_LANGUAGES`; `supported_languages.json` (`is_interface_language` true only for `en`, `fr`);
  `FormLanguages.All`; Authority `SupportedLanguageCodes` and the DB CHECK `cardinality(permitted_language_codes) BETWEEN 1 AND 10 AND … <@ {ten} AND 'en' = ANY(…)`
  (`OrganizationCatalogConfigurations.cs` lines 114–125, repeated in the BL-LANG-01 migration); Platform Console `parseConsoleLanguage` (exactly `en`/`fr`, rejects regional tags by design).
- **Regional already:** formatting presets (`RegionalCatalog.cs` date list `en-GB`/`en-US`, number list `en-ca`, `fr-ca`, `en-us`, `fr-fr`), `FALLBACK_SETTINGS` (`en-CA`),
  console `formattingLocale` (`fr-CA`/`en-CA`), import number presets (`mappingModel.ts`), `selectByFallbackChain` (matches regional tags by primary subtag).
- **Regex that rejects a region subtag:** `ck_supported_languages_code` and `ck_reference_catalog_names_language` use `^[a-z]{2,3}(-[A-Z][a-z]{3})?$`
  (script subtag only). They are **not** touched by v2, because the five locales are not reference rows.
- **The language set is hand-copied in at least eight places:** `packages/i18n/src/language.ts:12,16,98`; `packages/form-renderer/src/layout.ts:53`; `FormLanguages.All`
  (`FormDefinitionTranslation.cs:50`); `RegionalCatalog.cs`; `supported_languages.json` and the generated `ReferenceCatalogSeed.g.cs`; Authority `SupportedLanguageCodes`;
  the Authority CHECK; `VALIDATION_CATALOGS` (`validationCatalog/index.ts:21`). Only the Authority constant has a drift guard
  (`LanguageEntitlementSetTests`, which pins it to the business seed).

### 3.3 Is mandatory English a technical requirement? No

The review of every enforcement path (Authority, DB, business seam, Console, tests) classifies the "`en` is always permitted, never awaiting, never disabled"
rule as **historical**. Three real technical needs sit behind it and none is an entitlement:

1. A shipped bundle for the interface fallback (a resource).
2. Legacy form content with no declared source language means English (`LayoutReader.cs:42`, `FormLayout.cs:29`, DB default `FormDefinitionEntityConfigurations.cs:20`) (stored-data meaning).
3. Reference names always carry an `en` seed (`ReferenceCatalogSnapshot.cs:259-275` `LanguageChain`) (a lookup, not an entitlement).

Enforcement sites that encode the rule today and that v2 changes **for the interface dimension only** are listed in §13. The genuine invariants that stay are: a non-empty
effective set that contains the organization default; the default cannot be disabled or withdrawn; and stored data in a language that is no longer effective stays readable
(BL-LANG-01 invariant 6).

### 3.4 Hard-coded two-interface-language assumptions (all additive to change)

`InterfaceLanguage` is referenced in 14 files / 98 places; `getRenderedLanguage`/`useRenderedLanguage` in 36 files / 91 places; `createText(` in 30 files / 38 places;
`textIn(` in 12 files / 52 places; `renderedInterfaceLanguage`/`matchSupportedLanguage` in 7 files / 29 places (counts from v1 greps; not re-run). `SUPPORTED_LANGUAGES` serves **two roles**: it
validates language *preferences* and organization defaults (`formatting.ts` about 247–265) and it *is* the form-content set (`FORM_LANGUAGES = SUPPORTED_LANGUAGES`,
`packages/form-renderer/src/layout.ts:53`; `SourceLanguageSelect.tsx:22,27`). Consequences:

1. `<html lang>` is `en` or `fr` (`document.ts`), never a regional tag; unit and Playwright files assert it (a loose search finds 33–89 depending on the pattern; the `e2e/c14-*` specs assert `lang="fr"`; WP-H uses a counted grep).
2. `packages/ui/src/formatting.ts:354,404` format the long date and zone names with the **family**, not a locale; `regionalNames.tsx` does the same for `Intl.DisplayNames`; further `Intl` sites are
   `form-renderer/src/languageMarks.tsx:102` (`ListFormat`), `form-renderer/src/validationCatalog/index.ts:28` (`PluralRules`) and `SourceLanguageSelect.tsx:10` (`DisplayNames`); `text.ts:46` special-cases `language === "fr"` for plurals and must accept locale tags; `HelpCentre.tsx:27` maps `fr` to French and everything else to English.
3. `matchSupportedLanguage` maps any `en-*` to `en` and any `fr-*` to `fr`: `en-GB` and `fr-FR` browsers are indistinguishable from Canadian ones.
4. A single stored language preference drives **both** the interface (`formattingLanguageSource`, `formatting.ts:509`) and form-content display (`support/i18n/formName.tsx:44,50`). Splitting the preferences must not change what an
   existing user sees (§9.4).
5. Business seam (`OrganizationCatalogState.cs` 104–112): `LanguageEntitlement is null ⇒ every language permitted`; the literal `"en"` is special-cased as always permitted.
6. `LanguageEntitlementSetTests.cs` (architecture pin) fixes the supported set at exactly ten and `en` first.
7. No deployment-level language setting exists; `index.html` is static with `lang="en"`; the CSP is same-origin with no inline script.

### 3.5 Coverage by surface (what a new locale inherits automatically)

| Surface | Mechanism today | Inherits a new locale? |
|---|---|---|
| Web shell, shared components, features (48 catalogue pairs) | `createText`, rendered language | **No**: needs overlays and the runtime change |
| Platform Console (own `i18n/{en,fr}.ts`, own switcher) | independent Console language, localStorage `ef-console-language` | No, and **should not** (§6) |
| Server-produced text (errors, reasons, audit actions, notifications, history) | codes and parameters rendered by the client (OD-C14-3 A) | **Yes**, once the client pack exists; server diagnostics stay English and are marked `lang="en"` |
| Form Designer / PG-036 / renderer | ten-family form content; interface chrome via `createText` | content: yes by chain; chrome: needs overlays |
| Built-in validation messages | `packages/form-renderer/src/i18n` (ten-language) | partly (§12) |
| Help and knowledge (C18) | 10 article pairs `help/content/r2026_12/*.{en,fr}.ts` (about 660 lines per language); `HelpLanguage` = `"en"` or `"fr"` | No: regional overlays for UI-label-bearing text and keywords (OD-RL-6) |
| Reference catalogue names (countries, divisions, zones) | seed `names.en`/`names.fr` plus `Intl.DisplayNames` | Names: inherit family; overlays deferred (OD-RL-10) |
| Export and import | invariant labels with `labelLanguage` = source family; packages carry family codes | **Yes, unchanged** |
| Accessibility announcements | same catalogues (`aria-live` text) | follows the pack |

## 4. Language and locale architecture

### 4.1 The eight concepts (they need not share an identifier or an entitlement model)

| # | Concept | Identifier | Home and owner |
|---|---|---|---|
| 1 | **Technical translation fallback** | pack files `en-CA`, `fr-CA` (source keys `en`, `fr`) | frontend resource only; never an entitlement; resolution overlay → family base |
| 2 | **Authority-entitled interface locales** (permitted by the platform) | canonical tags (five) | new Authority-owned row, §7.1 |
| 3 | **Organization-enabled interface locales** | canonical tags | same row (enabled subset) |
| 4 | **Organization default interface locale** | canonical tag | same row (OD-RL-12) |
| 5 | **Individual user interface preference** | mode plus canonical tag | new nullable fields on `user_preferences` |
| 6 | **Form-content language families** | the ten family keys | unchanged: layout v3, `FormLanguageSql`, `FormLanguages.All`, signed digests |
| 7 | **Form-content language entitlements** | the ten family keys | unchanged: BL-LANG-01 row and C14b `LANGUAGE` policy |
| 8 | **Regional formatting preferences** | preset keys, IANA zone, ISO country and currency | unchanged and never implied by a locale (§11) |

An interface locale belongs to exactly one family for the purposes of browser mapping and form-content text lookup (`en-GB` → family `en`), but family membership is **not stored as an entitlement
relationship**: entitlement of a family and of its locales are unrelated.

### 4.2 Identifier strategy (OD-RL-1, revised)

- The independent dimension uses **canonical BCP 47 tags** (`en-CA`, `en-GB`, `en-US`, `fr-CA`, `fr-FR`): case-sensitive in storage, one shared regex
  `^[a-z]{2,3}(-[A-Z][a-z]{3})?(-([A-Z]{2}|[0-9]{3}))?$`, every tag validated with `Intl.getCanonicalLocales` in CI.
- Form-content identifiers are **preserved** exactly (OD-RL-1 second half, OD-RL-2): `en`, `fr` and the other eight stay the form-content keys. Nothing is re-keyed, no aliasing is added to APIs.
- `en-CA` and `fr-CA` are accepted as browser tags and appear as canonical locale values in the new fields; the legacy meaning "`en` is Canadian English" survives only as the technical base pack and as the legacy derivation rule (§7.3).
- **No change to `supported_languages`**: no new rows, no new attribute, so the reference table digest (`ReferenceCatalogDigests.cs`, designated columns `display_sort_order`, `is_interface_language`, `is_language_active`,
  `language_code`, `native_language_name`) and `ReferenceCatalogSeed.CatalogVersion` do not change. The Authority heads (`OrganizationCatalogDigestV1`) hold only policy rows, defaults and dependencies and never the reference set.
  A **pin test** asserts that the seed digests and the head digest vectors are unchanged.

### 4.3 Language pack options

Measured on `main`: 9 028 English and 8 973 French messages in 48 file pairs. Messages containing a Canadian-only spelling (per `canadian-spelling.json`
variants): **393 (4.4 %)**, the `en-US` delta. Messages containing an `-ize/-yze` form: **730 (8.1 %)**, the `en-GB` delta under `-ise`
(OD-RL-5). Either: 889 (9.8 %). French: "fiche" appears in 947 messages and is kept (OD-RL-7); the identified Canadian-specific terms (*courriel*,
*téléverser*, …) touch roughly 100–200 messages. These are heuristic counts from a script (scratchpad), not review results.

| Criterion | A. Five complete independent packs | B. Neutral base + five overlays | **C. Canadian bases + three overlays (recommended)** |
|---|---|---|---|
| Messages to author and keep | about 45 000 | about 18 000 + five overlays; the current text is first rewritten into a base | about 18 000 + about 1 000–1 300 overlay messages (889 English, 100–200 French; Help overlays extra) |
| Implementation complexity | Low runtime, very high authoring | Highest: re-baselines every catalogue | Low–medium: one resolver, overlays optional per owner |
| Maintenance (a new key) | five edits | one edit + overlay audit | one edit; overlay only if locale-sensitive |
| Duplication | about 70 % identical text copied | none | none |
| Fallback | none needed; drift risk | overlay → neutral base | overlay → Canadian base **inside the family only** |
| Linguistic accuracy | independent | neutral base reads wrongly in every locale | Canadian text stays exactly as accepted (C-229); regional text only where it differs |
| Backward compatibility | rewrites existing catalogues | rewrites existing catalogues | **none required**: `en`/`fr` files and keys unchanged |
| Future language expansion | each language × N regions | requires a neutral base per family | a family base plus overlays, or a new independent base (§17) |

Option C stays selected for the pack model: it is independent of the entitlement architecture. The Canadian base is **not** the recommended product default for non-Canadian
organizations; it is the resource every overlay resolves against. The cost: a missing overlay in a non-Canadian locale shows Canadian text. The readiness gate (§4.5) is the control.

**Not selected:** *runtime transform* of Canadian text (find-and-replace) — ambiguous words (`license`/`licence`, `program`, `practice`, `check`/`cheque`) and the no-indiscriminate-replacement rule; *a message-format library* — rejected by OD-C14-2 A and not needed.

### 4.4 Pack and resolution model

- `en-CA` is the typed source (`E`). `fr-CA` stays `Translation<E>` (complete, parity-checked at compile time). `en-GB`, `en-US` are overlays (`Overlay<E>`: a partial map over the same keys with the **same placeholder set**); `fr-FR` is an overlay over `fr-CA`.
- **Pack registration is by convention, not per call site.** `createText({ en, fr })` is unchanged; other packs are discovered from `i18n/<canonical-tag>.ts` next to the catalogue, loaded lazily and typed by the registry
  (`Overlay<E>` or `Translation<E>`). A new overlay is one file per owner; a new independent base is N new files and **no resolver or typing edit** (the 38 `createText` call sites are not touched).
- **Resolution per message is a loop over the declared chain** (registry field `base_pack`): locale overlay → its base, maximum depth 3, acyclic, never across families. The first release uses depth 1. An overlay never falls back to another family. The existing rule that a key missing from `fr-CA` shows the `en-CA` source (`text.ts` `messageFor`) is kept as a guarded impossibility (typed parity forbids it).
- **WP-D design risk:** lazy overlay loading conflicts with the synchronous `createText` / `Translation<E>` path; WP-D must define an async load and re-render story (or eagerly load the selected locale before first render).
- **Two constants replace the one overloaded list** (mandatory): `INTERFACE_LOCALES` (the five, generated from the registry; preferences, organization default, pickers, `lang`) and `FORM_LANGUAGE_FAMILIES` (the ten; form source and translation languages, `FORM_LANGUAGES`, native names). Growing `SUPPORTED_LANGUAGES` itself would silently make interface locales authorable form languages that the backend `FormLanguageSql` CHECK then rejects.
- **Additive runtime API** (the existing family API is unchanged, which bounds the diff): `InterfaceLocale` type; `getRenderedLocale()` / `useRenderedLocale()`; `interfaceFamily(locale)`; `textIn(locale | family)` (a family maps to its Canadian base). `getRenderedLanguage()` keeps returning the family. `ConsoleLanguage` is pinned as its own type so widening `InterfaceLanguage` cannot reach the Console.
- **A base pack is never a selectable locale by itself.** Selectable locales are the registry rows that are entitled, enabled and `ready`. There is no neutral `en` pack to select.
- **Authoring aid, not runtime:** a script may *propose* overlay entries from the per-locale lexicon (whole-word matches only, protected terms excluded) and write them to committed overlay files that are reviewed message by message. The committed overlay is the artifact.

### 4.5 Resolved-pack validation and the readiness gate

Run for every interface locale over the **resolved** pack: (1) key completeness and parameter parity against the base (`catalogParityProblems`); (2) overlay keys ⊆ base keys and each overlay value differs from its base;
(3) **residual forms:** the resolved `en-US` pack contains none of the Canadian-only forms, `en-GB` none of the `-ize` forms (modulo an explicit allowlist), `fr-FR` none of the terms the fr-FR lexicon marks Canadian-only;
(4) no cross-family leakage (an `fr-*` resolved pack has no message equal to its English source unless allowlisted); (5) plural categories valid for the locale (`Intl.PluralRules`, registry field `plural_categories_used`, replacing the hard-coded `fr` branch);
(6) locked security-term set (§5.3); (7) `Intl.DateTimeFormat.supportedLocalesOf` and `Intl.DisplayNames` return non-fallback results for the tag in the supported browser matrix and in the Node/ICU used in tests;
(8) axe `html-lang-valid` and `valid-lang` pass (WCAG 3.1.1) and native locale names in pickers carry their own `lang` (3.1.2); (9) a glossary variance section with named sources and versions; (10) a recorded AI linguistic review (C-233; never described as human certification);
(11) a complete Help pair; (12) a 320 px and 400 % zoom smoke on the five longest-label pages for French.

**Readiness gate (OD-RL-18).** CI emits `locale-readiness.json` per release (tag, pack digest, key and overlay counts, each check result, AI-review record id, source commit) and bundles it in the image. The registry field `pack_status` (`draft` or `ready`)
changes only by a reviewed change that cites passing readiness evidence. The Authority's permittable set and the Console checklist offer **`ready` locales only**; a `draft` locale can ship in the image safely and is shown as not yet available.
Screen-reader voice behaviour (NVDA, VoiceOver with the `en-GB` and `fr-FR` voices) is manual and goes to C19-V-35.

**Roll-out of the checks.** The residual-form check (3) would fail every feature PR that adds a message containing `organization` or a `-ize` form without an overlay (about 8 % of messages). It therefore starts in **warn mode** for ordinary feature pull requests
and a tool proposes the overlay entries; it is **blocking only** (a) for the readiness evaluation that flips a locale to `ready`, and (b) for ordinary pull requests once the first overlay release has been accepted. Parity, plural, leakage and lang checks are blocking from the start.

### 4.6 Locale registry (single source of truth)

A new reviewed manifest, **separate from `supported_languages.json`**, lists one row per interface locale: `locale_tag`, `family_code` (form-content family key), `base_pack` (null for an independent base, otherwise the pack it overlays), `pack_status`, `direction`,
`plural_categories_used`, `native_name`. Build-time generators produce: the frontend `locales.generated.ts` (`INTERFACE_LOCALES`, native names, direction, base chain), the Authority constants (`SupportedInterfaceLocaleCodes`, `LegacyBaselineInterfaceLocaleCodes`,
`PermittableInterfaceLocaleCodes` = `ready` rows) and the business constants. A `--check` step in CI and an extended pin test (`LanguageEntitlementSetTests`) detect drift; the Authority cannot reference the business project, so generation is the coupling.
**Build now:** the manifest, the generators and the drift check. **Defer:** a runtime registry service, signed registry attestation and any registry editing UI.

## 5. Regional terminology strategy and governance

### 5.1 Illustrative differences (not exhaustive)

| Concept | `en-CA` (base) | `en-GB` | `en-US` |
|---|---|---|---|
| organization / authorization / localization | `organization` | `organisation`, `authorisation` (OD-RL-5, `-ise`) | `organization` |
| catalogue, centre, colour, behaviour | `catalogue`, `centre`, `colour`, `behaviour` | same | `catalog`, `center`, `color`, `behavior` |
| cancelled, labelled, modelling | `cancelled`… | same | `canceled`, `labeled`, `modeling` |
| enrol, fulfil | `enrol`, `fulfil` | same | `enroll`, `fulfill` |
| licence (noun) | `licence` | `licence` | `license` |
| grey, defence, cheque | `grey`, `defence`, `cheque` | same | `gray`, `defense`, `check` |
| dialogue (prose) | `dialogue` | `dialogue` | `dialog` |
| cell phone / mobile | `cell phone` | `mobile phone` | `cell phone` |
| postal/ZIP | `postal code` | `postcode` | `ZIP code` |

| Concept | `fr-CA` (base) | `fr-FR` (candidates; to be confirmed against the sources in §5.2) |
|---|---|---|
| email | *courriel* | *courriel* is in official French usage; *e-mail* and *mél.* also occur: decide in WP-A |
| upload / download | *téléverser* / *télécharger* | *téléverser* is recognized; *importer*/*envoyer* are common |
| mobile phone | *téléphone cellulaire* | *téléphone portable* |
| weekend | *fin de semaine* | *week-end* |
| record (product term `fiche`) | *fiche* | *fiche* is usable in France; *enregistrement* is the database sense: keep `fiche` (OD-RL-7) |

**Correction to v1 (OD-RL-7).** v1 stated that `fr-CA` has no space before `? ! ;` and that `fr-FR` needed a "France typography rule". That premise is **false**: `CANADIAN_LANGUAGE_STANDARD.md:88-89` and `GLOSSARY.md:41-42` already require a narrow no-break space (U+202F; the glossary also accepts U+00A0) before `;` `?` `!`
and a no-break space before `:` and inside « », enforced by `catalogScan.test.ts:72-81`. The fr-FR delta is therefore **lexical only**, and the fr-FR overlay is probably smaller than v1 assumed; the real count depends on the WP-A lexicon.

### 5.2 Sources (to be verified in WP-A, then recorded with versions in the glossary)

`en-CA`: Canadian Oxford Dictionary, *The Canadian Style*, TERMIUM Plus (existing standard, unchanged). `en-GB`: a named UK style (for example the GOV.UK
style guide) plus a UK dictionary, and CLDR `en_GB`. `en-US`: Merriam-Webster and a named US style guide, and CLDR `en_US`. `fr-CA`: OQLF and
TERMIUM Plus (unchanged). `fr-FR`: the Académie française dictionary, FranceTerme (DGLFLF) and the Imprimerie nationale typography code, and CLDR `fr_FR`.
CLDR release `release-49` is already the project's pinned data source (`ReferenceData/PROVENANCE.md`). None was fetched in this assignment.

### 5.3 Glossaries and locked security terminology

`src/frontend/packages/i18n/GLOSSARY.md` becomes one glossary with a **base section (en-CA ↔ fr-CA, unchanged)** and one short **variance section per
overlay locale** listing only differing terms, by area: navigation; forms and records; security and governance; document management; administration;
validation messages; help; accessibility. Security terms (*passkey*, *FIDO2*, *step-up verification*, *passphrase*, *legal hold*, document
security levels, *authority* roles) are **locked**: a regional overlay may change spelling of a locked term, never its wording or meaning, and a test
asserts the locked term set per locale. Canadian terminology is never replaced globally by American or British terminology: every difference lives in an overlay.
The spelling checker (`check_canadian_spelling.py:208`) scans only `en.ts` and `*.en.ts` and its variants include British `-ise`. It needs **per-locale dictionaries and an overlay file naming rule**
(overlay files are named by canonical tag, for example `en-GB.ts`, and are scanned with the dictionary of their locale; an unscanned overlay name is a CI failure), and `loadCataloguePairs` must iterate the registry.

### 5.4 One governance statement (merges OD-RL-11 and OD-RL-19)

OD-RL-11 (v1) framed the new locales as scoped exceptions to C-229; the follow-up OD-RL-19 framed them as scoped overlay standards over unchanged base resources. They are the same decision stated twice. Proposed single statement
(**for the owner to adopt; WP-A only drafts the amendment text**):

> C-229 remains unchanged. It governs the base resources (`en` is `en-CA`, `fr` is `fr-CA`), every technical identifier, the Platform Console, all documentation, and any message that has no overlay. Approved regional overlay standards for `en-GB` (`-ise`), `en-US` and `fr-FR` govern **only the overlay resources of their own locale** (overlay files, glossary variance sections, checker dictionaries). They are not exceptions to C-229 and they never apply to documents. Superseding C-229 is rejected.

The CLAUDE.md text of C-229 ("all human-readable product text", "never `organisation`") is an owner-owned permanent decision, so the amendment must be recorded by the owner. In the decision history OD-RL-11 and OD-RL-19 both remain visible as "merged into the governance statement of §5.4".

## 6. Platform Console: own language

The Console keeps its own `en`/`fr` switcher and packs (`apps/platform-console/src/i18n/language.ts`, `parseConsoleLanguage`). Operators are the vendor's staff; the Console language is **independent of any organization's entitlements** (OD-RL-4). The Console gains
an **Interface locales** checklist (permit, default) in onboarding and on the organization page, labelled in the Console's own language with each locale's native name (§19). The Console does not inherit regional locales and its reference reads (`OnboardingDefaultsService.cs`) stay data-driven.

## 7. Entitlement design (Platform Console → Authority → business)

### 7.1 Data model: a new Authority-owned table, not an extension of the BL-LANG-01 row

Extending the BL-LANG-01 row (v1 §6.1) is **unsafe for old images**: the legacy CHECK permits only the ten codes and requires `en`
(`Migrations/20261205000907_…LanguageEntitlements.cs:34`); the old `Ordered()` keeps only the ten (`OrganizationLanguageEntitlementRow.cs:52-57`). An old Authority that rewrote a row holding a regional code would silently strip the permit (or leave it permitted and
unaccepted), and its `IsRestricted` and `View` calculations (`OrganizationLanguageEntitlementService.cs:266-270`) would mislead. A separate table that old images never read or write removes the hazard.

**Proposed table** `organization_interface_locale_entitlements` (one row per organization; names follow the repository rules: entity-based UUIDv7 primary key, descriptive multiword snake_case columns):

| Column | Meaning |
|---|---|
| `organization_interface_locale_entitlement_id` | UUIDv7 primary key |
| `organization_id` | FK to `organization_authorization_states`; unique |
| `permitted_interface_locale_codes` | locales the platform permits (text array) |
| `awaiting_interface_locale_codes` | permitted but not yet accepted by the organization |
| `enabled_interface_locale_codes` | locales the organization has enabled |
| `default_interface_locale_code` | organization default interface locale (OD-RL-12) |
| `interface_entitlement_revision` | monotonic revision (compare-and-set) |
| `entitlement_audit_journal_revision` | chain position of the last change in the organization audit stream (§7.6) |
| `interface_locale_capability_floor` | minimum business capability level required to read or write this organization's state (default 2 on creation; §7.7) |
| `entitlement_created_on`, `entitlement_modified_on`, `modified_by_platform_operator_id`, `modified_by_authority_user_id` | provenance, mirroring the BL-LANG-01 row names, with its actor exclusive-or CHECK; `awaiting_interface_locale_codes` deliberately differs from the legacy `awaiting_enablement_language_codes` |

- **Shape-only CHECK** (recommended; WP-B verifies in PostgreSQL 18 whether an `IMMUTABLE` helper function is needed): `cardinality BETWEEN 1 AND 64` and every element matches the BCP 47 regex of §4.2. **Membership** in the five is enforced by the Authority domain rule and generated constant (`IsSupported`), not by the CHECK, so a sixth locale needs **no Authority schema migration** (§17). There is **no** `'en' = ANY` requirement.
- **Guard trigger** copying the BL-LANG-01 pattern (plpgsql, `SET search_path = pg_catalog, pg_temp`, `REVOKE ALL … FROM PUBLIC`, immutable id and organization, monotonic revision) plus the cross-column invariants (§7.2) and a **delete/truncate guard** (the offboarding path and the FK cascade are exempt; how disposition interacts with it is verified in WP-B). The runtime role gets `SELECT, INSERT, UPDATE`, no `DELETE` (`AuthorityRuntimeGrants.MutableTables`; `RuntimeGrantsTests.EveryModelTableHasARuntimeGrant`). The privilege inventory (`trust_authority/postgres-privilege-inventory.sql`) is updated. The journal verifier and search reader receive no grant.
- Rows must never be hidden from the runtime role by any mechanism: a hidden row would read as "no row", which the legacy rule widens.
- **RLS is a decision, not a default.** The Authority catalogue-class tables have no RLS today (not verified against any recorded decision). WP-B states the decision explicitly; if added: ENABLE plus FORCE with the existing `current_organization_id()` pattern.
- Tenant isolation follows the BL-LANG-01 pattern unchanged: organization-bound FK and unique index, `LockOrganizationAsync`, `OrganizationWriteFence` (writes refused during offboarding), actor binding through `ActorResolver`.
- It is **not** a new signed catalogue head: `OrganizationCatalogService.cs:123` defines "bootstrapped" as `heads.Count == OrganizationCatalogTypeKeys.All.Count`, so a new head type would make every existing organization un-bootstrapped and fail closed until materialized.

### 7.2 Invariants

1. **No interface locale is mandatory.** The enabled set is non-empty, a subset of the five canonical tags, and contained in the permitted set.
2. `default_interface_locale_code` ∈ enabled. The default cannot be withdrawn or disabled while it is the default (`LANGUAGE_ENTITLEMENT_DEFAULT_REQUIRED` analogue).
3. An empty effective set is refused (stated explicitly because nothing is mandatory).
4. **Permitting never enables.** A newly permitted locale (or one re-permitted after withdrawal) is *awaiting* until the organization accepts it; `awaiting' = (awaiting ∩ permitted') ∪ (permitted' ∖ permitted)`, as in `NextAwaiting`.
5. Withdrawal removes the locale from permitted, awaiting and enabled. Stored preferences are never rewritten (§9.5).
6. **Absent state is the legacy baseline, never "all supported"** (§7.3). One constant per layer; a per-path test.
7. **Effective = entitled ∧ enabled ∧ `ready` in the registry.** A browser tag or a stored preference is a request, never an entitlement.
8. Stored content in a language or locale that is no longer effective stays readable and unchanged (BL-LANG-01 invariant 6).
9. Every change is audited on the organization audit stream with its revision and full post-state **before** the response (§7.6).
10. Cross-array invariants in the guard trigger: `enabled ⊆ permitted`; `awaiting ⊆ permitted`; **`enabled ∩ awaiting = ∅`**; default ∈ enabled. A locale that is permitted but neither awaiting nor enabled is *disabled by organization*.
11. A default whose registry `pack_status` later becomes `draft` resolves to the first effective `ready` locale, then the deployment default, raises an alert, and is never silent. Unknown tags read back (for example after an Authority rollback) are filtered, not an error.

### 7.3 Absent state: the legacy baseline rule, and what is *not* the baseline

**Row absent** (a *successful* read that finds no row for the organization, for example any organization that was never touched by this feature): the **effective interface set is `{en-CA}` plus `fr-CA` if the form-content family `fr` is effective** under the organization's C14b `LANGUAGE` policy, and the **default interface locale is `fr-CA` if the organization default language is `fr` and `fr-CA` is in the set, else `en-CA`**
(a default language with no pack, such as `es`, renders English today and therefore maps to `en-CA`). This reproduces today's behaviour exactly (`renderedInterfaceLanguage`). It is computed from one constant and one derivation function in the Authority, the business and the Console; it is never "all supported".

**Read failed, wire field missing, or an old Authority** is **not** "row absent": for an organization that may hold a row the baseline could widen (an `en-GB`-only organization would be served `en-CA`). The business uses the **last-known cached state** for the organization, otherwise the **deployment default interface locale** (§10), and the business readiness guard fails not-ready once an activation record exists (§7.7). Only an organization that has never had a row, in a deployment that has not been activated, resolves to the baseline.

**Materialization on first write.** The first write for an organization materializes the baseline into the row **in the same transaction**, under `LockOrganizationAsync`, reading the `LANGUAGE` and defaults heads in that transaction. If either head is unverified or missing, the write is **refused** (the BL-LANG-01 `CATALOG_HEAD_MISSING` behaviour). The event records `baselineMaterialized: true` with the full post-state. From then on the `LANGUAGE` policy no longer influences the interface set and the default no longer follows later changes to the content default language; **this divergence from today is intentional and is for the owner to confirm** (OD-RL-12).
Business `OrganizationCatalogState.cs:59-71,104-112` (null entitlement means all; `en` short-circuit) must change to this rule for the interface dimension only; the family path keeps its current semantics in phase 1.

### 7.4 Lifecycle: permit, accept, withdraw, restore

- **Permit and withdraw (platform plane):** Console credential, operator assertion and justification hash (single operator; a known residual). A no-change write produces no revision and no event.
- **Accept and enable (organization plane):** the delegated enable command, with revision compare-and-set and staged save, reusing the BL-LANG-01 actor binding. The organization chooses the default among enabled locales.
- **Withdrawal then re-permit:** the locale returns as *awaiting*; an accepted-then-withdrawn locale is never auto-restored.
- **Refused:** withdrawing or disabling the default; an empty effective set; enabling a locale that is not permitted (`LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION`, existing code); a locale whose registry `pack_status` is not `ready`; any write during offboarding.
- **GET** is unaudited (BL-LANG-01 §4). The Console GET returns the baseline for a row-less organization; the Console card must never pre-select "all supported" (the v1 hazard at `OrganizationLanguagesCard.tsx:66`). **Required test:** saving the card without any edit is a no-op.

### 7.5 Onboarding

The Console onboarding checklist gains the Interface locales section: the default locale is forced on, nothing else is mandatory, other rows default to unchecked, and the content-language default is suggested from the chosen interface locale's family (a suggestion, not a coupling). The frozen onboarding statement gains **optional** fields `PermittedInterfaceLocaleCodes` and `DefaultInterfaceLocaleCode` with
`JsonIgnore(WhenWritingNull)` (the `OrganizationOnboardingContracts.cs:71` pattern); omitted means the baseline, and **existing statements keep an identical digest** (pin test). OpenAPI changes are additive trailing optional fields; the lenient JSON readers on both sides (`AuthorityHttpClient.cs:47`, `AuthorityJson.cs`) tolerate them.

### 7.6 Integrity, audit, tenant isolation and licensing

- **Class of control.** The entitlement is a *commercial presentation availability* control. It confers no authorization, touches no SpiceDB relationship and bumps no `authorization_revision`, so it stays **outside the security-command journal** (which would close the access gate during projection). Evidence goes through the organization audit stream (`AuditJournal.Append`, hash chain, separately administered create-only archive), in the same transaction as the row.
- **Full post-state in every event** (today the BL-LANG-01 "Enabled" event omits the permitted set, so replay would depend on a complete chain): permitted, awaiting, enabled, default, `interface_entitlement_revision` and a `state_sha256`.
- **Row-versus-chain check (proposed).** The verifier sweep compares the row's `entitlement_audit_journal_revision` with the chain entry at that position (kind, revision, state digest). A mismatch is the finding `ENTITLEMENT_JOURNAL_MISMATCH` (**alert only, not a gate**; the organization stream is non-gating by design). Row **deletion** by a privileged actor (who can disable triggers or truncate) is detected only by a sweep that compares chain events with row presence (**proposed**); the delete guard stops the runtime role only.
- **What this does and does not detect (stated honestly).** It detects direct SQL edits or deletion of the row and a restore of the row table alone. It does **not** detect a consistent whole-database restore, because row and chain live in the same database, and there is no ledger (E-14), no recovery epoch (E-8) and no implemented G14. A coordinated restore of AuthorityDB, the audit stream and the archive together is the "reset together" case and is **undetectable today** (RST-2, J2+J5 in `SEC_BL_01_DR_CONTRACT_CLOSURE.md`). This control detects partial tampering and partial restore; it is **not rollback protection**.
- **Recovery control.** After any AuthorityDB restore, entitlement state is replayed from archived events or re-asserted from the **commercial licensing register** (the independent truth) through the idempotent Set with revision compare-and-set (§16). Restore is never by inference.
- **v1 correction:** a restore can **widen**, not only narrow: an older row without a later withdrawal re-permits a withdrawn locale, and a deleted row reads as the legacy baseline (wider for an organization that had excluded a baseline locale). The delete guard and the alert address the second case.
- **Residual risks (record alongside BL-LANG-01 §4):** single-operator platform writes; the unsigned default interface locale (it lives in the row, not in the signed defaults head); no independent rollback protection; no RLS on the Authority catalogue-class tables today; self-asserted business capability (§7.7). All affect presentation availability only, never authorization or data confidentiality.
- **New-table checklist** (evidence from the Authority): entity under `src/authority/…/Features/…`; EF configuration in `OrganizationCatalogConfigurations.cs`; `DbSet`; migration, designer and model snapshot (expand only); guard and delete triggers; runtime grants and privilege inventory; contracts in `authorization-authority-internal-v1.json` and `platform-console-v1.json` with the generated Console client; recovery-inventory entry (`COORDINATED_DISASTER_RECOVERY.md` §14 pattern);
  and a **naming test**: `DatabaseNamingTests` and `ModelNamingValidator` currently target `BusinessDbContext` only, so WP-B adds a per-table schema test (the `ImportSchemaTests` pattern) or extends the validator to the Authority model.

### 7.7 Activation gates: incompatible images must not serve regional-only organizations

Danger to prevent: an **old business image** reading a new Authority sees only the legacy view. For an add-only organization (baseline plus regional locales) it fails *narrow* (it offers only the baseline). For an organization that **excluded** a baseline locale (for example `en-GB` only) or whose default interface locale is regional, it **widens**: it serves `en-CA` text because `en` is "always permitted" (`OrganizationCatalogState.cs:104-109`). The reverse skew (new business, old Authority) reads an absent field as the baseline, which widens in the same way. The repository already has portable, non-cloud-specific mechanisms to reuse:

| Existing mechanism | Evidence | Reuse |
|---|---|---|
| Capability header and floor | `EnterpriseForms-Envelope-Capability` (`EnvelopeCapability.cs`); strict parse, absent means level 1; effective floor `E = max(deployment floor D, organization floor O)`; can only refuse (`EnvelopeCapabilityFloor.cs`, CAP-F1..F6) | New header `EnterpriseForms-Interface-Locale-Capability: 1`, sent from the single send path |
| Build marker and one-way activation command | `application_name` carries a `…-vN` marker; `--apply-content-acceptance-floor` refuses while any connected session lacks the marker (`ContentAcceptanceFloorCommand.cs`, `pg_stat_activity`) | A `locale-v1` marker and an analogous separate activation command (never combined with `--migrate`) |
| Dark-by-default switch | `EnvelopeV2AcceptanceSwitch` | The permit endpoint refuses until an activation record exists |
| Readiness guards | `ContentAcceptanceRuleGuard.cs`, `BusinessSchemaGuard.cs` (`RequiredMigrationIds`) | Add the new migration id; a restore to a schema without the table reports not-ready |

**Proposed sequence** (all steps portable PostgreSQL or HTTP; nothing cloud-specific):

1. **Expand.** Ship the additive migration (table, guards, grants) and the new Authority and business builds with the feature **dark**. Permit refuses without an activation record.
2. **Declare.** The new business build sends the capability header on every Authority request; the Authority exposes the level seen as a metric (the CAP-E4 pattern). `/internal/v1/health` currently has **no version or capability report** (`HealthEndpoints.cs`): WP-B adds one so the business readiness guard can require it.
3. **Verify.** The orchestrator confirms no old business replicas; the metric shows zero level-1 requests over a soak period; the activation command confirms every connected Authority session carries the marker.
4. **Activate.** Set the deployment floor and run the one-way activation command. Only then may a platform operator permit a regional locale. **The activation record lives in the Authority floor-migration stream**, as `ContentAcceptanceFloorContext` does for the content floor today.
5. **Per-organization floor O = 2 is a new check, not a reuse.** The existing envelope floor derives its organization floor from data-key bindings and guards only seven content entry points; it is not a catalogue-read guard. The new floor is stored in `interface_locale_capability_floor` (default 2 on row creation). **Simplest safe rule: O = 2 for every organization that has a row**, because a derived rule ("the enabled set excludes a baseline locale") depends on the C14b `LANGUAGE` policy, which can change later. **Endpoints refused** for a capability level below the floor: the catalogue-heads read and the entitlement read and write for that organization (`LOCALE_CAPABILITY_REQUIRED`). **Effect:** an old business replica loses catalogue state for that organization and fails closed; organizations without a row are unaffected.
6. **Consequence for rollback:** after activation, rolling business or Authority below the phase-1 build is **unsupported for organizations that have a row** (the precedent is the S1 minimum, "never roll a production Authority back below S1"). Before activation (dark) rollback is free (§16). A narrower derived floor that keeps add-only organizations rollback-safe is a WP-B option, not the recommendation.

**Residuals (stated):** the capability header is self-asserted and protects only against honest old builds (CAP-S7); a cached old SPA bundle renders `en-CA` (presentation is not a security boundary; users reload); `pg_stat_activity` sees only currently connected sessions, so an **old Authority image started after activation** is not blocked by the database. It does not touch the new table and serves legacy heads; the new business readiness guard (health capability report) fails not-ready against it once activation is recorded. An optional stronger variant (an RLS fence on `organization_catalog_heads` for organizations with a row) would block all catalogue operations for those organizations on an old Authority and is **not recommended by default**.
Minimum supported versions (documented, as the S1 minimum): Authority and business at or above the phase-1 build once activation is recorded.

## 8. Organization language configuration (PG-044)

The BL-UX-02 workspace `Catalogues and Availability` keeps **Languages** exactly as today: the ten form-content families (the unchanged C14b `LANGUAGE` policy and BL-LANG-01 entitlement). A **new section, Interface languages**, lists the locales the platform permits for the organization (five rows at most, native name plus canonical tag plus state, compact rows, availability switch,
state in words, staged save with review, justification, revision and concurrency). Rules: only permitted locales are listed (a non-permitted locale is not listed, as for families); a newly permitted row appears as *Awaiting enablement*; the default selector lists only enabled locales; a **preview line** (three strings from the resolved pack, `lang` set) lets an owner confirm a locale before enabling it.
When the enabled set shrinks to one locale the card warns that users will no longer be offered a choice. Existing organizations see the baseline rows (`en-CA`, and `fr-CA` where French is effective) with no new row until the platform permits one.

## 9. Individual user preferences

### 9.1 Two stored preferences, one card (OD-RL-13)

- **Interface locale preference:** new nullable fields `interface_locale_preference_mode` (`OrganizationDefault`, `BrowserDefault`, `Explicit`) and `interface_locale_code` on `user_preferences` (additive; no CHECK on set membership).
- **Content display language:** the existing `language_code` and mode, unchanged. It continues to drive form-text display (`support/i18n/formName.tsx:44,50`) and the ten-family chain. The runtime gains a **fifth** formatting setting, `interfaceLocale`, next to `{ timeZone, datePreset, numberLocale, language }`; `language` stays the content display family.
- **One Language card** with two selects: *Interface language* (the effective locales, native name marked with its own `lang`) and *Form content language* (today's picker over the effective families), each with *Use organization default*, *Use browser setting* and explicit options, and a live preview line. A single-locale or single-family organization hides the corresponding select (§9.7). **No coupling** beyond a default suggestion: explicit content `fr` with interface `en-GB` is legal.

### 9.2 Precedence

Each preference resolves independently: **explicit > organization default > browser > fallback**, then is filtered to the organization's effective set.
For the interface locale the fallback chain after the organization default is the deployment default, then `en-CA` (technical fallback, §10). The content display language is the existing, unchanged ten-family resolution.

### 9.3 Browser matching (OD-RL-8)

A product-policy mapping, per tag, over the **effective** set: exact tag → family-mate (`en-AU`, `en-NZ`, `en-IE`, `en-IN`, `en-ZA` → `en-GB`; `en-US`, `en-PR` → `en-US`; `fr-BE`, `fr-CH` → `fr-FR`; CLDR gives `en-AU`/`en-NZ` the same parent `en-001` as `en-GB`, and `fr-BE`/`fr-CH` the parent `fr`, so this is policy, not derivation)
→ bare family tag → the organization default if it is in that family, else the first effective locale of the family in registry order → **no match: the organization default with the existing notice**. A browser tag never selects a locale that is not effective, and browser detection never grants permission.
A mismatch notice is shown **only when an `Explicit` stored locale is non-effective**; a browser-derived mismatch is silent (always, for single-locale organizations).

### 9.4 Legacy derivation: no behaviour regression, no backfill

A user with Explicit `fr` sees a French interface today because one preference drives both. After the split a missing interface preference must not default to the organization default. **A NULL interface mode means "legacy: derive from the language preference"**: Explicit `fr` → `fr-CA`; Explicit `en` → `en-CA`; Explicit with a no-pack family (for example `es`) → `en-CA` (what renders today); BrowserDefault → the browser match; OrganizationDefault → the organization default interface locale (§7.3 for a row-less organization). No row is rewritten.

### 9.5 Withdrawn or disabled preference

The stored preference is untouched. Resolution goes to a same-family effective locale (the organization default if it belongs to the family, else the first in registry order); only if the family has none, the organization default **with a visible notice** (never silent). The preference takes effect again on re-enable. The notice persists across tabs (`BroadcastChannel`, `ef-preferences:<org>`); a test covers it.

### 9.6 Organization switching, refresh, cross-tab

Unchanged mechanisms (AC-C14-25 re-resolution on organization switch; `BroadcastChannel` preference messages AC-C14-02; head revision refresh). Entitlement changes apply at the next catalogue-state refresh, as today. If the entitlement read **fails** after sign-in (as opposed to succeeding with no row), resolution uses the **last-known cached state** for that organization, otherwise the **deployment default interface locale** (§10); it never falls to the legacy baseline for an organization that may hold a row, and never grants extra locales. A test is required (no existing test is claimed).

### 9.7 Single-locale organizations

If the effective interface set has one locale, the interface select is replaced by one read-only sentence (for example "Interface: Français (France), set by your organization"); no modes are shown, browser mapping is skipped, and `lang` is still the locale. If the content set has one family the content select is hidden likewise. Never show an empty or disabled-looking picker. The Console and PG-044 warn when a set shrinks to one.

## 10. Pre-authentication language (OD-RL-14)

- **Resolution order:** session picker choice → browser match across the **pre-authentication locale list** (family-mate mapping as in §9.3) → the **deployment default** → `en-CA`. `Localization:PreAuthenticationLocales` may name **any shipped `ready` locales** (OD-RL-14) and **defaults to the legacy pair `{en-CA, fr-CA}` for an upgraded deployment** so that existing deployments do not change behaviour (an `en-GB` or `fr-FR` browser would otherwise see a regional pack before sign-in and then flip). A new or opted-in deployment sets the full list; a UK-only deployment lists only `en-GB`. There is no organization before sign-in, so only "platform-ready" can be tested; after sign-in the organization's entitlement wins.
- **Deployment default:** one setting, `Localization:DefaultInterfaceLocale` (default `en-CA`), validated at start to be a `ready` registry locale. It replaces the hard-coded `FALLBACK_SETTINGS.language`, also seeds the suggestion for newly created organizations, and lets a UK-only or French-only deployment default to `en-GB` or `fr-FR`.
  **Delivery to the SPA is a WP-D decision:** preferably the existing unauthenticated session/bootstrap response if there is one; otherwise a container-templated `/deployment.json` read once at boot (never a rebuild-per-customer build variable). If absent, the `en-CA` constant applies. The CSP is `script-src 'self'` with no inline script, so a pre-hydration inline language script is not possible; `lang` is set by `useLayoutEffect`, as today, and the static `lang="en"` in `index.html` is a known pre-hydration limitation for non-English deployments.
- **Session-only picker** on the sign-in page and public help: the choice is held in memory or `sessionStorage`, **never in a cookie and never sent to the server**; after sign-in the stored preference wins and nothing is auto-written (an optional "Keep this language?" offer).
- **Expected flip:** preferences and catalogues load after first paint (`FormattingSync.tsx:46-49`), so a short language flip after sign-in is expected, with `lang` flipping too.
- **Authority outage:** the bundle is static and the deployment default is business-side, so pre-sign-in rendering is unaffected. After sign-in with an unreadable entitlement, resolution fails to the legacy baseline (§9.6).
- **Amendments:** AC-C14-01 and AC-C14-24 (browser language, else English) are amended by this section; public help and error pages follow the same source.

## 11. Language versus regional formatting

The four existing settings (time zone, date format, number format, language) and the new interface locale stay independent (`formatting.ts`). Rules:

1. Choosing a locale writes **nothing** to country, zone, currency, date preset, number preset, address validation or jurisdiction. `en-GB` ≠ GBP/UK/London; `fr-FR` ≠ France rules.
2. The locale tag is used only for *language-dependent text*: `Intl.DisplayNames`, month and weekday names inside the long date, zone generic names, plural rules, `lang`. Today these use the family (`en`/`fr`); they move to the locale tag. For `en-CA`/`fr-CA` the output is expected to match today's; this is **unverified** (CLDR zone names can differ between `fr` and `fr-CA`), so WP-D adds a snapshot test of the long date and zone generic names before and after.
3. Date order, hour cycle and digit grouping continue to come from the *preset* the user or organization chose (`datePreset.intlLocaleTag`, `numberLocale`), not from the language.
4. **Suggestions, never overwrites** (OD-RL-9): when a user or organization first selects a locale and has no explicit setting, the settings page may *offer* the matching preset (en-GB → `dmy-24h`; en-US → `mdy-12h`/`en-us`; fr-FR → `fr-fr`) with a preview; an explicit existing preference is never changed.
5. Currency remains an organization or field attribute (ISO 4217), never inferred from locale.
6. Country, zone and list-option **name overlays are deferred** (OD-RL-10): names inherit the family; `Intl.DisplayNames` uses the locale tag.

## 12. Form designer, form content and historical readability

- **Form-content languages stay the ten families** (OD-RL-2 A). Source language, translation targets, preview language, record display language, labels, dropdown labels, descriptions and validation messages keep family codes. The existing chain already matches regional preferences by primary subtag (`selectByFallbackChain`, `fallbackChain`), so an `en-GB` or `fr-FR` viewer is shown the form's `en` or `fr` text with **no** fallback flag, exactly as authored. No owner-authored content, published version, translation, digest or Authority evidence is touched; layout v3, `FormLanguageSql`, translation digests and onboarding statements are pinned by tests.
- **Mandatory English for form content is preserved in phase 1** (OD-RL-15). The Authority `FallbackLanguageRequired` rule, the `en` short-circuits for the family path (`OrganizationCatalogBodies.cs:81`, `CatalogAvailabilityRules.cs:105-107`, `OptionAvailability.cs:128`) and the form-content defaults (`FormDesignerHandlers.cs:201-208`, `OrganizationSetting.cs:24`, `RegionalCatalog.cs:17`) stay. **Consequence, stated plainly:** a `fr-FR`-only organization has a fully French **interface**, but the form designer's source and translation pickers still show English as an always-available form-content family until phase 2.
- **Phase 2 investigation (OD-RL-15):** relax the form-content `en` rule (DB CHECK relaxation with a guarded Down, the sites above, default source language becomes the organization default content family, Console forced list). Stored `en` content stays readable and never blocks saves; `RequireTranslationLanguages` gates only **new** use.
- **Historical content stays readable (OD-RL-17).** Content in a language or locale that is no longer effective is displayed read-only with its stored label and a *No longer available* marker; **new use is gated**; nothing is cleared, remapped or rewritten. This is the existing C14b and BL-LANG-01 behaviour, extended to interface locales (§9.5).
- **Built-in validation messages follow the interface locale**; the form-content label follows the content display chain. When the form display language is in the same family as the interface locale the viewer's overlay is used; otherwise the family base. The other eight languages are unchanged.
- **Regional form-content translation targets** (`en-GB`, `fr-FR` as authorable codes; v1 OD-RL-2 B) are not recommended now: they would touch `FormLanguages.All`, the `FormLanguageSql` CHECK, layout v3 codec allowlists and test vectors, form-renderer types, entitlement, publish-impact completeness and G21 digest vectors.

## 13. Application-wide impact and assumptions that must change

| Area | Inherited automatically | Explicit work |
|---|---|---|
| Navigation, shared components, 48 feature catalogues | no | overlays for `en-GB`, `en-US`, `fr-FR`; runtime resolver |
| Organization administration, Form Designer, records, documents, security and governance | no (same catalogues) | included above |
| Notifications, errors, reasons, audit action labels, history kinds | **yes** (codes and parameters rendered by the client) | none beyond the client packs; server diagnostics stay English with `lang="en"` (a visible mixed-language case in a fr-FR-only organization, not claimed solved) |
| Accessibility announcements, `aria-label`s | follow the pack | `lang` becomes the canonical locale tag |
| Help and knowledge | no | regional overlays for UI-label-bearing text and search keywords (OD-RL-6); the 10 article pairs are whole-article objects, so overlays are per-article copies or per-field patches; a missing overlay inherits the Canadian text |
| Export labels | **yes**, invariant by decision (OD-C14-8 A); `labelLanguage` = source family | none |
| Import / migration packages | **yes**; family codes; the existing ten | none; packages with a regional form-content code are refused as today |
| Localized catalogues (countries, divisions, zones, list options) | family names | `Intl.DisplayNames` with the locale tag; name overlays deferred |
| Platform Console | n/a | unchanged language; new Interface locales checklist (§6) |

Adding five identifiers to a picker is **not** complete regional support: the overlays, resolver, `lang`/`Intl` changes, entitlement, readiness gate and tests are the support.

**Existing assumptions that must change** (interface dimension, phase 1; sites not in this list are untouched):

| Assumption | Where | Change |
|---|---|---|
| "No entitlement means all supported" | business seam `OrganizationCatalogState.cs:59-71,104-112`, `StateProvider.cs:254` (`??` fallback) | interface rule reads the new row; null or absent means the legacy baseline (§7.3) |
| `en` always permitted, never awaiting | Authority `OrganizationLanguageEntitlementRow.cs:44,65,84,92`; DB CHECKs | **unchanged for the family row in phase 1**; the new row has no such rule |
| One language preference drives interface and content | `formatting.ts:60,354,404,509`; `HelpCentre.tsx:27`; `supportReport` and `helpContent.test.ts:167` (`Language: fr`) | fifth setting `interfaceLocale`; the consumers listed take the locale |
| `SUPPORTED_LANGUAGES` serves preferences and form content | `formatting.ts` about 247–265; `layout.ts:53` | two constants (§4.4) |
| `createText` is `{ en, fr }` only; plurals special-case `fr` | `text.ts:46,90` | convention-discovered packs; `plural_categories_used` |
| Console card pre-selects every supported code for a row-less organization | `OrganizationLanguagesCard.tsx:66` | GET returns the baseline; no-op-save test |
| Non-pack families (`es`, `it`, `de`, …) render English | `language.ts:64-66` (`renderedInterfaceLanguage`) | render the organization default interface locale, else the first effective locale in registry order |
| Pre-sign-in language is browser match else English | AC-C14-01, AC-C14-24; `source.ts:13-14,27-29`; `formatting.ts:499-501` (`browserFallbackSettings`) | §10 |
| Spelling checker scans only `en.ts` and `*.en.ts` | `check_canadian_spelling.py:208`; `canadian-spelling.json` | per-locale dictionaries and naming rule (§5.3) |
| `loadCataloguePairs` loads exactly `{en,fr}.ts` | `catalogQuality.helpers.test.ts:37-49` | iterate the registry |
| Architecture pins fix the ten and `en` first | `LanguageEntitlementSetTests.cs:16-19`; `OrganizationLanguageEntitlementTests.cs:78,164,357`; `BlLang01LanguageEntitlementTests.cs:33,66` | unchanged for the family; new pins for the interface constants, the baseline and the unchanged digests |
| Shared Select, RadioGroup, CheckboxGroup have no group-heading support | CLAUDE.md §4Z | not needed for five flat rows ordered by registry (names like "English (United Kingdom)"); extend a shared control only if grouping is wanted (§4Z rule 4) |
| `lang` assertions | 33–89 test files; `e2e/c14-*` | updated in WP-H using a counted grep |

## 14. Backward compatibility and migration

| Item | Treatment |
|---|---|
| Existing `en`/`fr` family keys, `supported_languages`, reference digests, catalogue version | **unchanged**; pin test on seed digests and head digest vectors |
| Existing organizations | no row writes, no head rewrite; effective interface set derived by the legacy rule (§7.3), bit-for-bit today's behaviour; **no regional locale granted** |
| Existing user preferences | unchanged; NULL interface mode derives from the language preference (§9.4); no backfill |
| Existing forms, translations, published versions, historical records | unchanged; family codes; no digest or evidence change; layout v3 and translation vectors pinned |
| Frozen onboarding statements | unchanged digests; new fields optional and omitted when null |
| Exported archives, import and migration packages | unchanged; no regional language codes introduced |
| Authority integrity evidence | the BL-LANG-01 row, its CHECK and trigger are untouched; the new table is additive; no signed content changes |
| Migrations | **expand only**: Authority migration (table, guards, grants), business migration (nullable preference columns). No relaxation of any existing CHECK in phase 1. Roll-out order: migrations → builds dark → activation → per-organization permit (§7.7) |
| Aliasing | none in APIs; `en-CA`/`fr-CA` accepted as browser tags and as canonical values of the new fields only |

## 15. Deployment compatibility matrix

"Old" means `main` at `6a1eb88a` (before BL-LANG-02). "New" means the phase-1 build. "Dark" means the migration is applied but no activation record exists. Behaviour is from reading the code (§7.7); none of it has been executed.

| # | Business | Authority | SPA | Organization | Result | Safe? |
|---|---|---|---|---|---|---|
| 1 | Old | Old | Old | any | Today's behaviour; no regional locale exists | Yes |
| 2 | New | Old | New or old | any | New endpoint 404 or field absent: before activation, organizations are as today (baseline) and permit is unavailable. **After activation** the new business readiness guard fails not-ready against an Authority without the capability report; a read failure never resolves to the baseline (§7.3) | Safe only for organizations without a row; for an organization with a row the guard must fail not-ready |
| 3 | Old | New, dark | Old | any | Old business sees only the legacy view; permit refuses without activation | Yes |
| 4 | New | New, dark | New | any | New business applies the baseline; permit refuses | Yes |
| 5 | New | New, **activated** | New | legacy / add-only | New behaviour; add-only organizations (baseline plus regional) | Yes |
| 6 | New | New, activated | New | regional-only (for example `en-GB` only) | New behaviour; per-organization floor O = 2 active | Yes |
| 7 | **Old** (replica remains) | New, activated | any | has a row | Floor O = 2: the old build is refused (`LOCALE_CAPABILITY_REQUIRED`) and loses catalogue state for that organization (fails closed) | Yes (rollback below the phase-1 build is unsupported, §7.7) |
| 8 | **Old** (replica remains) | New, activated | any | no row | Unchanged baseline behaviour | Yes |
| 9 | New | **Old started after activation** | any | any | Authority does not touch the new table and serves legacy heads; the new business readiness guard reads the (absent) health capability report and fails not-ready; the database does not block the old Authority | Guarded by readiness and the documented minimum version |
| 10 | Any | Any | **Old cached bundle** | regional-only | Bundle renders `en-CA`; presentation only; resolved on reload | Not a security boundary |
| 11 | New | New | New | pack not `ready` | Locale cannot be permitted or listed; deployment default validation rejects it | Yes |
| 12 | Any | Any | **New SPA with old business** | any | Interface-locale fields absent; the SPA offers only the baseline and today's behaviour | Yes |
| 13 | New | **Mixed Authority replicas** during a rolling upgrade | any | any | Activation is refused while any connected session lacks the marker (§7.7 step 3); before activation both builds serve the legacy view | Yes (activation order) |
| 14 | New **Console** | Old | n/a | any | The new endpoint answers 404; the Console fails closed and shows the checklist as unavailable | Yes |
| 15 | Old **Console** | New | n/a | any | The old Console does not show interface locales; permits cannot be made from it | Yes |
| 16 | New **worker image** | Any | n/a | any | The worker does not render UI text; it does not read the entitlement. Any worker path that does must use §7.3 (to be confirmed in WP-C) | To confirm |
| 17 | New | **Authority restored to a pre-activation backup** | any | has a row in business | Table or activation record missing: readiness guard lists the migration id and fails not-ready; no baseline fallback for organizations that previously held a row | Yes (fails closed) |

**Minimum supported versions:** once any regional locale is permitted, business and Authority must be at or above the phase-1 build; rolling back below it requires withdrawing regional entitlements first (§16).

## 16. Disaster recovery and rollback strategy

**Recovery inventory entry** (the `COORDINATED_DISASTER_RECOVERY.md` §14 pattern): the entitlement row is restored by **replay from the archived organization audit events**, or by **re-assertion from the commercial licensing register** through the idempotent Set with revision compare-and-set; never by inference from a snapshot. Events carry the full post-state (§7.6).

| Scenario | Detectable? | Effect | Response |
|---|---|---|---|
| AuthorityDB restored alone (older row, newer audit chain) | Yes: `ENTITLEMENT_JOURNAL_MISMATCH` (alert) | Older row can **widen** (a later withdrawal is lost) or narrow (a later permit is lost) | Replay from archive or re-assert from the licensing register; preferences are never rewritten |
| AuthorityDB, audit stream and archive restored together to one earlier point | **No** (no ledger, no recovery epoch, G14 not implemented; RST-2) | Same as above, silently | Operator re-asserts from the licensing register after every Authority restore (runbook step); **residual risk proposed for owner acceptance (OD-RL-20)** |
| Entitlement row deleted by a privileged actor | Prevented for the runtime role by the delete/truncate guard; for a privileged actor detected only by a verifier sweep of chain events against row presence (proposed) | Row-less → legacy baseline; wider for an organization that had excluded a baseline locale | Re-assert from the register; investigate the deleting identity |
| Business DB restored to an older point | n/a | User preferences older; NULL interface mode derives from `language_code` (§9.4); harmless | None |
| Restore to a schema without the new table | Yes: readiness guard lists the migration id | Business and Authority report not-ready | Apply migration; replay |
| Permitted locale whose pack is missing in the running SPA | Yes: resolution fallback test | Falls back to the family base with a notice | Redeploy the SPA |

**Rollback strategy.**
- **Migrations are expand-only.** The new migration's Down refuses while any row or the activation record exists (a guarded `DO $$ … IF EXISTS … RAISE` block) and is a Development and Testing operation only. This replaces the unguarded `DropTable` precedent of the BL-LANG-01 migration. Phase 1 relaxes no existing CHECK, so no rollback can fail on a value held in a legacy table; any phase-2 relaxation must carry a Down that refuses once a relaxed value is stored, never coercing or deleting data.
- **Business rollback:** free before activation (dark). **After activation it is unsupported for organizations that have a row** (§7.7 step 6): old images are refused by the floor and lose catalogue state for them. Rolling back requires a deliberate, documented procedure (withdraw regional entitlements, re-assert the baseline from the licensing register, and a controlled lowering of the floor by the same Authority operator process); it is a runbook step, not an automatic capability.
- **Authority rollback below the new build** leaves the table dormant (old images ignore it). It is safe for data but presents `en-CA` to regional-only organizations; the minimum-version documentation and readiness guards cover it.
- **Application rollback never rolls back an Authority revocation or any security state;** this feature adds none.
- **Detection, not rollback protection, is what the design offers** for a coordinated stale restore; the commercial licensing register is the independent source of truth.

## 17. Extensibility: adding interface locales beyond the initial five

German (`de-DE`), Italian (`it-IT`), Spanish (`es-ES`, `es-MX`) and Australian English (`en-AU`) are **hypothetical examples only**; nothing here proposes them.

| Case | v1 as written | v2 recommended mechanism |
|---|---|---|
| (a) Overlay over an existing base (`en-AU` over `en-GB`; `es-MX` over `es-ES`) | Code release; business data migration; **Authority schema migration** (the CHECK hard-codes the set) | Code release (data files only: overlay files, lexicon, one registry row, regenerated constants; **no resolver edit**); business data migration: **none** (not a reference row); **Authority schema migration: none**; Authority release for the regenerated constant |
| (b) New independent base (`de-DE`, `it-IT`) | Not representable (`{en, fr}` hard-coded; a base was never selectable) | Code release (new catalogue files, at least the 48 pairs plus validation catalogues); no resolver or typing edit; Authority schema migration: **none**; Authority release for the constant |
| Readiness gating | undefined | `pack_status` flip by a reviewed change citing `locale-readiness.json` |
| Deployment default | undefined | configuration per deployment |

Neither case is "configuration only" because packs ship inside the images; that is intentional for private-cloud and disconnected deployments.

- **A new independent base in an existing family uses a new key** (`de-DE` with family `de`); it must not flip the `de` family row to an interface language, which would silently turn every existing German preference into a German-UI user and bypass the entitlement gate (the same auto-grant problem v1 solved for `en-GB`).
- **Resolution** is the chain loop of §4.4 (depth at most 3, acyclic, same family). Only depth 1 is in use in phase 1. `familyDefaultLocale` (resolving a family key to a locale) is deferred.
- **Private cloud and disconnected deployments:** no external translation service, CDN, font host or runtime download; packs are lazy chunks served from the image's own assets under the existing `script-src 'self'` CSP; `Intl` data comes from the user's browser; the registry manifest and `locale-readiness.json` are embedded in the image so readiness can be verified offline. The API image is ICU-enabled; server text is codes and parameters, so no server-side locale text is needed.
- **Version skew for packs:** if the Authority permits a locale the running SPA lacks, resolution falls back to the family base with a notice (test required).

**Acceptance criteria for adding any future interface locale:**
1. The registry row validates: canonical tag, `Intl` support, acyclic chain, depth ≤ 3, same family, a new key (never a reused family key).
2. The generators run with `--check` and the pin tests pass for the business, Authority and frontend artifacts.
3. The resolved-pack checks of §4.5 pass, including locked security terms and plural categories.
4. `locale-readiness.json` is present for the release and cites the AI review record as AI review, not human certification.
5. A legacy (row-less) organization still sees exactly its baseline (no auto-grant) and a newly permitted locale appears as *Awaiting enablement*.
6. No Authority schema migration is needed; the shape CHECK accepts the tag.
7. No business schema migration is needed; the digests of `supported_languages` are unchanged.
8. Preference withdrawal, browser mapping and organization-default behaviours are covered for the new locale.
9. The Console stays English and French; the Console checklist shows the new row labelled with its native name.
10. Spelling and term checkers scan the new files with a per-locale dictionary or a documented exemption.
11. Deployment-default validation rejects a `draft` locale.
12. An offline smoke test loads the pack from the image with no external request.

## 18. Phase 1 and phase 2 scope boundary

**Phase 1 (in scope):**
- The five canonical interface tags, the locale manifest and its generators, the new Authority table with its guards, grants, audit post-state and activation gate (§7), and the Console and organization surfaces.
- Two stored preferences behind one Language card; legacy derivation; the pre-sign-in language with deployment default and session picker.
- Overlays for UI text and regional Help (label-bearing text and keywords); the readiness gate and resolved-pack CI (warn mode for ordinary pull requests first).
- The unchanged ten form-content families and signed content; **mandatory English for form content preserved**; regional formatting suggested, never auto-changed.

**Phase 2 (out of scope; investigate after phase 1 is accepted):**
- Relaxing mandatory English for form content (OD-RL-15).
- Country, zone and list-option name overlays (OD-RL-10).
- Regional form-content translation targets (v1 OD-RL-2 B).
- A regional Console switcher.
- Journal, head or ledger coverage of the entitlement row.
- A human linguistic review program; signed readiness attestation; a runtime registry service; `familyDefaultLocale`; the templated `/deployment.json` unless a customer needs it; chains deeper than 1 in use.

**Separate backlog (BL-LANG-03, proposed):** Canadian-specific dependencies that are not interface language (§2).

## 19. Proposed user interface

All inside the existing BL-UX-02 workspace and shared components (checkbox group, switch rows, state words); no global layout or typography change. Locales are a flat list ordered by registry (no group heading is needed for five rows).

```
Catalogues and Availability  ›  Interface languages              [ Search…        ]  [ All ▾ ]
Interface languages your platform permits for this organization. Turn each on or off; the default must stay on.
   English (United Kingdom)   en-GB    ● Enabled   ◉ Default
   English (United States)    en-US    ○ Awaiting enablement                       [ Enable ]
   (Other interface languages are not permitted for this organization and are not listed.)
 Preview  (lang="en-GB")   Organisation catalogue settings  ·  Save changes  ·  This field is required.
```

- **Platform Console** (new organization and organization page): an *Interface locales* checklist, the default forced on, nothing else mandatory, other rows unchecked, with the existing justification and revision-conflict message, in the Console's own English or French.
- **User Language card:** two selects (§9.1); hidden or replaced by one sentence for single-locale organizations (§9.7).
- **Pre-sign-in:** a small language picker on the sign-in page and public help (§10).
- **Visual verification** of every touched page in the running application is required before the UI is declared done (CLAUDE.md §4Z); axe results alone are not enough.

## 20. Implementation work packages (proposal; estimates in agent-hours best / expected / worst)

### 20.1 Work packages

| WP | Content | Depends on | h |
|---|---|---|---|
| **A** | Governance and standards: glossary variance sections, per-locale checker dictionaries, overlay file naming, locale manifest schema, draft of the owner's C-229 amendment (§5.4), readiness criteria, source verification, the CLAUDE.md C-229 amendment draft | none | 1.5 / 2.5 / 4 |
| **F0** | Contract freeze: manifest fields, preference JSON fields, Authority DTO and wire fields, overlay type signature, capability header | A | 0.5 / 1 / 1.5 |
| **B** | Authority: new table, service, migration, guards and grants, audit post-state and journal-revision check, wire fields, platform and delegated endpoints, Console checklist data, legacy rule and materialization, capability floor and activation command, health capability report, recovery-inventory entry, activation, restore and rollback runbooks, per-table naming test, tests | F0 | 6 / 10 / 16 |
| **C** | Business: nullable preference columns and handlers, organization default interface locale API, seam read and legacy derivation, deployment default delivery, business readiness guard | F0 | 3 / 5 / 8 |
| **D** | Frontend runtime: generators and `locales.generated.ts`, `InterfaceLocale`, convention-discovered overlay loading, two-dimension resolver, `lang` and `Intl`, plural categories, fifth setting, pre-sign-in source and picker, Help and support report | F0 | 5 / 7.5 / 12 |
| **E1** | `en-GB` and `en-US` overlays (proposal tool, then reviewed commits) | A; D types | 4 / 7 / 11 |
| **E2** | `fr-FR` overlay (lexical only; no typography rules) | A; D types | 1.5 / 3 / 5 |
| **E3** | Regional Help overlays (UI-label-bearing text, keywords) | A | 1.5 / 3 / 5 |
| **F** | Surfaces: Console checklist, PG-044 Interface languages section, Language card, single-locale states, pre-sign-in picker | B, C, D | 4 / 6.5 / 10.5 |
| **G** | Readiness gate, `locale-readiness.json`, resolved-pack CI (warn mode first) | D, E1–E3 | 2 / 3 / 5 |
| **H** | Verification: `lang` assertions (counted grep), regeneration, manifests, focused classes for the row, the legacy rule and the capability floor, one Playwright path per surface | all | 4 / 6 / 9 |
| **I** | Orchestration, two AI reviews, decision-log and register updates | all | 2 / 3 / 5 |
| | **Phase 1 total** | | **≈ 35 / 58 / 92** |
| **P2** | Phase 2: form-content English relaxation (CHECK, sites of §12, Console list, guarded Down) and name overlays | phase 1 accepted | +6 / 10 / 18 |

For scale: v1 was about 23 / 39 / 63; the decision-package estimate was about 31 / 50 / 81; C14 was 44.5 / 72 / 114.5. The increase over v1 buys the independent dimension, the activation gate and the registry; the v1 baseline-freeze work (about eight code paths) and the 13-code CHECK relaxations are gone.

### 20.2 Dependency graph and concurrency

```
A ─► F0 ─┬─► B ─────────────┐
         ├─► C ─────────────┼─► F ─┐
         └─► D ─┬───────────┘      ├─► H ─► I
   A ─► E1, E2, E3 (need D types) ─► G ┘
```

Concurrent lanes (max three; the owner limit is two or three concurrent agents): **Lane 1** backend B → C; **Lane 2** frontend D → F; **Lane 3** content A → E1 ∥ E2 ∥ E3 → G. After F0, B, C and D are independent. Lane 3 (E1–E3, G) depends on the type signatures of D in lane 2 (a cross-lane dependency). The critical path is A → F0 → D → F → H → I. Elapsed time is about 40 % of effort with three lanes (phase 1 about 23 hours expected).

### 20.3 Verification strategy (streamlined; mandatory security and integrity retained)

- **Once per work package, focused:** Authority entitlement and onboarding classes (legacy rule, awaiting, default, no auto-grant, audit post-state, journal-revision check, guard and delete triggers, capability floor); architecture pins (family set unchanged; new interface constants; seed and head digests unchanged); business contract classes for catalogue state and preferences; `DatabaseNamingTests` plus the new Authority per-table naming test; migrations from `main`; vitest for `packages/i18n`, `ui` formatting and touched features; the spelling/term checkers; generator `--check`; generated client and manifest checks. No repeated comprehensive local runs.
- **Once before merge:** hosted CI; **one Stage B run at release only** (existing rule), using focused `-Class` tests otherwise; one Playwright path per surface in the dev stack, never against the owner's data (Playwright isolation rule).
- **C19 (row C19-V-35, expanded):** all five locales across the PB-14 matrix (320/768/1440 px, 200 %/400 % zoom, axe), NVDA and VoiceOver with the `en-GB` and `fr-FR` voices, French long-label wrapping, visual review of every overlay-touched page, browser-language matrices, cross-tab and organization-switch behaviour, pre-sign-in picker, Arabic right-to-left regression, Help pages, and a **staged activation, restore and rollback exercise** (§7.7, §16).
- **Permanent standards (proposed for CLAUDE.md evolution in WP-A):** future user-facing features ship `en` and `fr` (the Canadian bases) and add an overlay only for messages whose text is regional; resolved-pack checks run in CI for every `ready` locale; the C-233 AI review stays and is never described as human certification; technical identifiers never follow regional spelling.

### 20.4 Conflicts with other workstreams

- **PR #128 (BL-DOCSEC-01), #130 (BL-MSG-01), #131 (BL-SEC-HDR-01):** the conflicts are mechanical (the shared registration files: `SHA256SUMS.txt`, `spec-files.json`, `PHASE_C_DECISION_LOG.md`, `FORWARD_ROADMAP_PROPOSAL.md`, `canadian-spelling.json`) plus **C-number collisions** (C-248 to C-250). Decision numbers and the C19 row are taken at merge time; merge the documentation PRs sequentially.
- #128 and #130 will add user-facing terms (document security levels, messaging) that need overlay and locked-term coverage later. #131 plans nginx header changes: nothing here needs inline script, and packs are lazy chunks under `script-src 'self'`; WP-D checks that packs load under the final CSP.
- None of the open PRs touches the language runtime, Help content or the C19 V-35 row.

## 21. Acceptance criteria for organizations by configuration

**A. Organization enabling only `en-GB`** (and symmetrically only `en-US`, only `fr-FR`):
1. The Console lists only platform-`ready` locales; the organization's default is forced on and nothing else is mandatory; `en-CA` and `fr-CA` are not permitted for the organization and therefore not listed in its interface.
2. The organization's Interface languages section shows one locked row; other locales are not listed. The user Language card shows one read-only sentence for the interface (no modes) and the content select as configured.
3. Every browser language, including `fr-CA`, `en-US` and Spanish, resolves to the organization's locale after sign-in; no mismatch notice appears.
4. `<html lang>` carries the canonical tag; native names in pickers carry their own `lang`; server diagnostics stay English and are marked `lang="en"` (not claimed solved for a fr-FR-only organization).
5. The resolved pack passes the readiness checks; a missing overlay for a locale offered for permit fails readiness.
6. Existing forms, signed layouts, digests and Authority records are unchanged; English-sourced forms remain readable; form-content English is still available in the designer (phase 1).
7. An old business image serving the organization is refused (`LOCALE_CAPABILITY_REQUIRED`) and loses its catalogue state, not served `en-CA`; a read failure resolves to the cached state or the deployment default, never the baseline.
8. Withdrawing the locale is refused while it is the default; permitting a second locale makes it *Awaiting enablement*.
9. Overlay text follows its own dictionary: `en-GB` uses `-ise` and `en-US` uses `-ize` and US spellings; `fr-FR` vocabulary follows the WP-A lexicon and the existing no-break-space typography rule is unchanged.

**B. Canadian organization (`en-CA` and `fr-CA`, in any combination):** behaves exactly as today. A row-less organization equals the baseline; the Console card saved without edits is a no-op; Canadian base text is served only because the locale is entitled and enabled.

**C. Legacy (row-less) organization:** exactly the baseline set and default; no regional locale in any picker, lookup, policy list or default validation; refusal of a regional default.

**D. Organization later adds a locale:** the platform permits it → *Awaiting enablement* → the organization accepts → the picker appears; no user preference is changed.

**E. Rollback and restore:** the scenarios of §16 are exercised at least in the integration tests that can run locally (replay, mismatch alert, delete guard, readiness not-ready, floor refusal).

### 21.1 Numbered acceptance criteria (test mapping)

Types: **U** unit, **C** contract, **I** integration (Authority or business), **E** end-to-end (Playwright, dev stack), **A** architecture pin, **M** manual (C19).

| ID | Criterion | Type | WP |
|---|---|---|---|
| AC-RL-01 | A row-absent organization resolves exactly the legacy baseline (set and default) in the Authority, business and Console readers | U, I | B, C |
| AC-RL-02 | The Console card saved without any edit is a no-op (no row written, no event) | I, E | B, F |
| AC-RL-03 | Permitting a locale puts it in *awaiting*; it is not effective until the organization accepts | I | B |
| AC-RL-04 | Withdrawing the default, enabling a non-permitted locale, an empty effective set and writes during offboarding are refused with the documented codes | I | B |
| AC-RL-05 | The guard trigger enforces `enabled ⊆ permitted`, `awaiting ⊆ permitted`, `enabled ∩ awaiting = ∅`, default ∈ enabled, monotonic revision; the runtime role cannot delete | I | B |
| AC-RL-06 | First-write materialization is atomic, refused when the `LANGUAGE` or defaults head is unverified, and audited as `baselineMaterialized` | I | B |
| AC-RL-07 | Every entitlement event carries the full post-state and `state_sha256`; the row-vs-chain check raises `ENTITLEMENT_JOURNAL_MISMATCH` on a tampered row | I | B |
| AC-RL-08 | The dark feature refuses permit; after the activation command a regional locale can be permitted; activation is refused while a connected session lacks the marker | I | B |
| AC-RL-09 | An old-capability request for an organization with a row is refused (`LOCALE_CAPABILITY_REQUIRED`); organizations without a row are unaffected | I, C | B |
| AC-RL-10 | An entitlement read failure resolves to the cached state or the deployment default, never the baseline for an organization that may hold a row | U, I | C |
| AC-RL-11 | NULL interface preference derives from `language_code` (Explicit `fr` → `fr-CA`; Explicit `es` → `en-CA`; BrowserDefault; OrganizationDefault); no row is rewritten | U, I | C |
| AC-RL-12 | Browser mapping is per tag over the effective set and never selects a non-effective locale; the mismatch notice appears only for a non-effective `Explicit` value | U, E | D, F |
| AC-RL-13 | A withdrawn preference falls to a same-family effective locale, then the organization default with a notice; the stored value is untouched and the notice persists across tabs | U, E | D, F |
| AC-RL-14 | Single-locale organizations show one read-only sentence; no modes; `lang` is the locale | E | F |
| AC-RL-15 | Pre-sign-in order (picker → browser over the pre-authentication list → deployment default → `en-CA`); picker never stored in a cookie or sent to the server; upgraded deployments offer only the legacy pair by default | U, E | D |
| AC-RL-16 | `supported_languages` seed digests, head digest vectors, layout v3 and translation vectors, onboarding statement digests are unchanged | A | B, C |
| AC-RL-17 | The family constants are unchanged (ten, `en` first) and the new interface constants are generated from the manifest; generator `--check` passes | A | A, D |
| AC-RL-18 | The readiness flip to `ready` requires `locale-readiness.json` with all blocking checks passing; the Console and permit endpoint reject `draft` locales | I, A | G |
| AC-RL-19 | A missing overlay for a locale offered for permit fails readiness; residual-form findings are warn-only in ordinary pull requests until the first overlay release is accepted | A | G |
| AC-RL-20 | Per-locale spelling dictionaries scan overlay files; an unscanned overlay name fails CI | A | A |
| AC-RL-21 | Restore scenarios of §16 (replay, mismatch alert, deleted row, missing table, not-ready guard) pass locally | I | B, H |
| AC-RL-22 | The Console remains English or French only and does not inherit regional locales | U, E | F |
| AC-RL-23 | Historical form content in a non-effective language stays readable and unchanged; new use is gated | I | C |
| AC-RL-24 | Visual verification of every touched page, five locales, PB-14 matrix, screen readers, activation and rollback exercise | M | C19-V-35 |

## 22. Review findings

### 22.1 v1 review history (preserved)

One fresh-context read-only AI review of v1 verified the claims against `origin/main` and confirmed three material defects, all corrected in v1: (1) the row-less baseline was listed incompletely (about eight code paths); (2) `SUPPORTED_LANGUAGES` has two roles and needs two constants; (3) the family predicate collided with the policy keyed `fr`. Minor findings were applied (fallback wording, plural guard, missed `Intl` sites, an unverified "identical output" claim turned into a snapshot test, the CLDR mapping stated as product policy, a new decision for the C-229 amendment, work-package gaps). **Under v2, defects 1 and 3 are moot** (the paths and the predicate no longer exist); defect 2 stands and is carried forward (§4.4).

### 22.2 v2 review

Three read-only AI agents (not independent human reviews) investigated: **Authority, security and disaster recovery**; **extensibility and private-cloud portability**; and **implementation sequencing and design review**. Their findings are incorporated as follows.

| Finding | Source | Incorporated at |
|---|---|---|
| A separate Authority table is safer than extending the legacy row (old images would corrupt or widen it) | Authority lane | §7.1 |
| Old business image on a regional-only organization widens to `en-CA`; use the capability floor, activation command and readiness guards | Authority lane | §7.7, §15 |
| A coordinated stale restore is undetectable today; a row-vs-chain check detects partial tampering only; recover from the licensing register | Authority lane | §7.6, §16 |
| A restore can widen (v1 said it only narrows) | Authority lane | §7.6, §16 |
| Authority DB shape-only CHECK so a sixth locale needs no Authority migration; one reviewed manifest with generators and drift checks | Extensibility lane | §4.6, §7.1, §17 |
| Convention-based pack discovery, chain loop, `plural_categories_used`, readiness manifest, deployment default seam, `ConsoleLanguage` pin | Extensibility lane | §4.4–§4.6, §10 |
| No reference-version bump is needed provided `supported_languages` is untouched; pin the digests | Design review | §4.2 |
| A single language preference drives interface and content today; NULL interface preference must derive from it | Design review | §9.4 |
| The fr-CA typography premise is false | Design review | §5.1 |
| The residual-form gate would fail every feature PR; start in warn mode | Design review | §4.5 |
| OD-RL-11 and OD-RL-19 are one decision | Design review | §5.4 |
| C-number collisions across open documentation PRs | Design review | §2, §20.4 |
| The v2 agents' sixth-locale table and WP estimates | Extensibility, design review | §17, §20 |

**Independent review of this v2 revision:** recorded in §22.3.

### 22.3 Fresh-context independent AI review of v2

One fresh-context read-only AI review (one subagent; **not** an independent human review) read the revised proposal, the registrations and the background standards and spot-checked about 40 repository claims. It confirmed the document is documentation-only, never claims owner approval for a decision, labels its detection controls as proposed, and keeps estimates consistent (35 / 58 / 92 and 6 / 10 / 18). It reported **26 findings (3 High, 11 Medium, 12 Low)**; none changes the chosen architecture. All were applied:

| Finding | Resolution in this document |
|---|---|
| High: fail-to-baseline could serve a regional-only organization the Canadian pack; "old images cannot widen" overstated | §7.3 separates *row absent* from *read failed*; §0 item 4, §9.6, §15 rows 2 and 7–8 and §16 corrected |
| High: §0 item 8 contradicted §17 on migrations | §0 item 8 corrected: no schema or data migration |
| High: the per-organization floor had no storage or scope | §7.1 column `interface_locale_capability_floor`; §7.7 steps 4–6 (new check, activation record home, O = 2 for every organization with a row, refused endpoints, rollback consequence) |
| Medium: pre-sign-in matching changed upgraded deployments | §10 configurable list defaulting to the legacy pair; §24; OD-RL-14 row |
| Medium: materialization under-specified | §7.3 (heads read under lock, refusal, audit flag, divergence flagged for the owner) |
| Medium: cross-array invariants and `pack_status` regression missing | §7.2 items 10–11 |
| Medium: delete detection overstated | §7.6, §16 row 3 |
| Medium: owner-approval wording | §1 and §16 reworded (no approval given; residual proposed for acceptance) |
| Medium: notice rule contradicted the acceptance criterion | §9.3 (only a non-effective `Explicit` value) |
| Medium: matrix gaps | §15 rows 12–17 |
| Medium: invalid citations; unverifiable RLS and PRD citations; unverified "mirrors existing test" | §13 citations corrected; RLS wording softened (§7.1, §7.6); §9.6 |
| Medium: acceptance criteria had no IDs or test mapping | §21.1 (AC-RL-01…24) |
| Low: spelling "artefact"; Help pair count; invariant number; stale "four settings"; overlay count; column names; U+202F note; lane dependencies and missing WPs; OD range and v1 section labels; lazy-load risk | Applied (§3.5, §4.3, §4.4, §5.1, §7.1, §11, §13, §20) |

The review does not certify that any control works; every behavioural claim about existing code is from reading it.

## 23. Owner decisions and decision history

Original text preserved; the v2 column is **proposed, never owner-approved**.

| ID | Decision | v1 recommendation (preserved) | v2 proposed disposition |
|---|---|---|---|
| OD-RL-1 | Identifier strategy | A keep `en`/`fr` keys with a canonical tag attribute | **Revised:** canonical tags in the new independent dimension; form-content identifiers preserved. No attribute on `supported_languages` |
| OD-RL-2 | Form-content languages | A ten families unchanged | **Preserved** (A); B (regional targets) later if a customer needs it |
| OD-RL-3 | Mandatory English and French-only organizations | A `en-CA` always effective | **Revised:** no mandatory interface locale (non-empty set containing the default); form-content English preserved in phase 1 (OD-RL-15) |
| OD-RL-4 | Console language | A en-CA/fr-CA only | **Preserved**; Console gains an Interface locales checklist |
| OD-RL-5 | `en-GB` convention | A `-ise` | **Preserved** |
| OD-RL-6 | Help content | B inherit first if schedule matters, A otherwise | **Revised:** regional Help overlays for UI-label-bearing text and search keywords; a missing overlay inherits the Canadian text |
| OD-RL-7 | `fr-FR` `fiche` and typography | A keep `fiche`, adopt a France typography rule | **Revised:** keep `fiche`; the typography premise was false and is withdrawn; fr-FR delta is lexical |
| OD-RL-8 | Browser tag mapping | A product-policy family-mates | **Preserved and extended:** per tag, over the effective set, never fail-open (§9.3) |
| OD-RL-9 | Formatting suggestion | A suggest only | **Preserved** |
| OD-RL-10 | Reference name overlays | A defer | **Preserved** (phase 2) |
| OD-RL-11 | C-229 amendment | A scoped exceptions recorded as an amendment | **Merged** with OD-RL-19 into the single statement of §5.4 |
| OD-RL-12 | Default interface locale storage | (new) | In the new Authority row (residual: unsigned, outside the signed defaults head) |
| OD-RL-13 | User preferences | (new) | One Language card; interface and content preferences stored independently; NULL interface mode derives from `language_code` |
| OD-RL-14 | Pre-authentication language | (new) | Any shipped `ready` locale may be offered; configurable list that **defaults to the legacy pair on upgraded deployments**; deployment default; session-only picker; amends AC-C14-01 and AC-C14-24 |
| OD-RL-15 | Mandatory English for form content | (new) | Preserve in phase 1; investigate relaxation in phase 2 |
| OD-RL-16 | Other Canadian dependencies | (new) | Separate backlog item BL-LANG-03; no scope expansion |
| OD-RL-17 | Historical content | (new) | Remains readable when its language is no longer effective; new use gated |
| OD-RL-18 | Locale readiness | (new) | Required before a locale can be permitted (§4.5) |
| OD-RL-19 | Canadian standards | (new) | **Merged** with OD-RL-11 (§5.4) |
| — | Parent-prerequisite family rule (v1 §6.1 item 4) | proposed in v1 | **Withdrawn** |

**Remaining owner decisions (new in v2):**

| ID | Decision | Recommendation |
|---|---|---|
| OD-RL-20 | Accept the integrity residual: the entitlement row is outside the security-command journal, a coordinated stale restore is undetectable today, recovery is by re-assertion from the commercial licensing register | Accept, with the runbook step and the row-vs-chain alert (§7.6, §16) |
| OD-RL-21 | Activation gate strictness for old images | Per-organization capability floor (O = 2 for every organization with a row) plus the one-way activation command (§7.7); documentation alone is not enough |
| OD-RL-22 | Residual-form checks rollout | Warn mode for ordinary pull requests until the first overlay release is accepted; blocking for readiness (§4.5) |
| OD-RL-23 | Owner amendment of the permanent C-229 text per §5.4 | Owner records the amendment; WP-A only drafts it |

Technical choices delegated to work packages (not owner decisions): delivery mechanism of the deployment default (WP-D); RLS decision for the new table and the exact shape CHECK (WP-B); whether the `awaiting` set stays explicit or is derived (WP-B; explicit mirrors BL-LANG-01).

## 24. Remaining limitations

- The linguistic sources of §5.2 are named, not fetched or verified; the French candidates in §5.1 are indicative, not reviewed.
- Overlay percentages are heuristic script counts of existing catalogue values, not a translation review; real overlay volume is established in WP-E1/E2.
- No code, migration or test was run for this proposal; every behaviour statement about existing code is from reading it. Notably unverified: `Intl` output for `en-GB`, `en-US`, `fr-FR` and the unchanged output for `en-CA`/`fr-CA`; NVDA and VoiceOver voices; whether `array_to_string` is acceptable in a PostgreSQL 18 CHECK; the number of `lang` assertions; whether generated clients and Stage B fixtures tolerate the new nullable fields without wider churn; that old images ignore the new nullable columns and the new table; how offboarding disposition interacts with the delete guard.
- A coordinated restore of the Authority, its audit stream and its archive is undetectable today (§7.6); the licensing register is the only independent truth.
- The capability header is self-asserted; an old Authority started after activation is not blocked by the database (§7.7).
- Pre-sign-in offers only the legacy pair on upgraded deployments unless the deployment opts in (§10); this deviates from the preferred "all shipped locales" wording of OD-RL-14 for upgraded deployments and is for the owner to confirm.
- After activation, rollback below the phase-1 build is unsupported for organizations with a row (§7.7).
- Production items unchanged: the entitlement is outside the security-command journal; AI linguistic review is not human certification.
- This design is not an approval; no implementation, merge, deployment or C19 work is authorized by it.

## 25. Owner approval template

```
BL-LANG-02 v2 (independent interface-locale dimension) — owner decision record
Decision date: ________   Owner: ________

[ ] Approve the architecture of §0 and §4 (five canonical interface tags; new Authority table; unchanged form-content families)
[ ] OD-RL-1   canonical tags in the new dimension; form-content identifiers preserved          [Approve / Amend / Reject]
[ ] OD-RL-2   ten form-content families unchanged                                              [Approve / Amend / Reject]
[ ] OD-RL-3   no mandatory interface locale                                                    [Approve / Amend / Reject]
[ ] OD-RL-4   Console stays English/French                                                     [Approve / Amend / Reject]
[ ] OD-RL-5   en-GB uses -ise                                                                  [Approve / Amend / Reject]
[ ] OD-RL-6   regional Help overlays (label-bearing text and keywords)                         [Approve / Amend / Reject]
[ ] OD-RL-7   keep fiche; typography premise withdrawn                                         [Approve / Amend / Reject]
[ ] OD-RL-8   browser mapping, entitlement-aware                                               [Approve / Amend / Reject]
[ ] OD-RL-9   suggest formatting, never auto-change                                            [Approve / Amend / Reject]
[ ] OD-RL-10  defer country and zone name overlays                                             [Approve / Amend / Reject]
[ ] OD-RL-11 / OD-RL-19  single governance statement (§5.4); owner amends C-229 text (OD-RL-23) [Approve / Amend / Reject]
[ ] OD-RL-12  default interface locale in the new row                                          [Approve / Amend / Reject]
[ ] OD-RL-13  one Language card, two stored preferences, NULL derives from language            [Approve / Amend / Reject]
[ ] OD-RL-14  pre-sign-in: all ready locales, deployment default, session-only picker          [Approve / Amend / Reject]
[ ] OD-RL-15  keep mandatory English for form content in phase 1; investigate in phase 2       [Approve / Amend / Reject]
[ ] OD-RL-16  Canadian-specific dependencies as BL-LANG-03                                     [Approve / Amend / Reject]
[ ] OD-RL-17  historical content readable; new use gated                                       [Approve / Amend / Reject]
[ ] OD-RL-18  readiness gate before permitting a locale                                        [Approve / Amend / Reject]
[ ] OD-RL-20  accept the integrity residual (§7.6, §16)                                        [Approve / Amend / Reject]
[ ] OD-RL-21  activation floor and one-way activation command                                 [Approve / Amend / Reject]
[ ] OD-RL-22  warn-mode rollout of residual-form checks                                        [Approve / Amend / Reject]
[ ] Withdraw the parent-prerequisite family rule                                               [Confirm]
[ ] Authorize implementation of: phase 1 work packages ___ through ___ (or "none yet")
[ ] Phase 2 stays unauthorized until phase 1 is accepted
Conditions / amendments: ______________________________________________
Signed: ______________   Date: ____________
```
