# BL-LANG-02 — Regional Language Variants and Language Pack Architecture: investigation and architecture proposal

- **Status:** proposed (C-249, provisional number), **not approved**. Investigation and architecture design only: no application code, schema, Authority
  state, language entitlement, catalogue, translation or environment was changed. Nothing here authorizes implementation or C19.
- **Owner assignment:** 2026-12-05, High; to be reconciled before C19. Runs in parallel with BL-DOCSEC-01 (PR #128, untouched).
- **Baseline:** `origin/main` `6a1eb88a` (after BL-LANG-01 #125, BL-UX-02 #126, BL-UX-02a #127). Read-only repository investigation; every claim
  below cites a file. Linguistic reference sources are named but were **not** fetched in this assignment; WP-1 must confirm each before use.
- **Review status:** AI design review only (§15). Not an independent human review.

## 0. Summary and recommendation

The owner requires five independently selectable interface locales: `en-CA`, `en-GB`, `en-US`, `fr-CA`, `fr-FR`.

**Finding.** Today the product has exactly **two interface text packs** (`en`, which *is* Canadian English, and `fr`, which *is* Canadian French,
C-229) and **ten language families** for preferences, form content and entitlements. Anything `fr-*` renders the `fr` pack and everything else
renders `en` (`renderedInterfaceLanguage`). Regional formatting is already independent of language (`en-GB`, `en-US` and `fr-FR` already appear
as date and number preset locale tags). The language set is hard-coded in at least seven places, and the BL-LANG-01 rule *no entitlement row ⇒ every
supported language permitted* would **silently grant any new language to every existing organization**.

**Recommendation (the simplest architecture that satisfies the requirements).**

1. **Option C — reuse the Canadian packs as the inheritance bases and add sparse, reviewed regional overlays.** `en-CA` and `fr-CA` stay the complete
   source and base packs. `en-GB` and `en-US` are overlays on `en-CA`; `fr-FR` is an overlay on `fr-CA`. Measured on today's catalogues, an overlay
   is about 4–10 % of the messages (§3.3), so about 1.5 new full-pack equivalents of text instead of three.
2. **Three separate concepts stay separate:** *interface locale* (which text pack; five canonical tags), *form-content language* (the ten
   families, **unchanged**), and *regional formatting* (country, zone, date, number, currency; **unchanged and never implied by the locale**).
3. **No data migration of stored identifiers.** The stored catalogue keys `en` and `fr` keep their meaning and gain the canonical locale tag
   `en-CA` / `fr-CA` as an attribute; the three new locales are new rows with canonical keys `en-GB`, `en-US`, `fr-FR` (OD-RL-1).
4. **Entitlement:** the existing Authority row, revisions and awaiting-enablement model are reused. Two changes are required to honour "do not
   automatically grant": the row-less default is **frozen to the original ten**, and the supported set grows to thirteen (§6).
5. **Resolved packs are validated, not trusted:** every enabled locale resolves, at test time, to a complete merged pack with parameter parity, no
   residual forms of another regional spelling, and no fallback into another language family (§3.5, §14).

Estimated implementation: about 24 / 40 / 64 agent-hours, about 10 / 16 / 26 hours elapsed with two or three lanes (§14).
Outstanding owner decisions: OD-RL-1…OD-RL-11 (§16).

## 1. Backlog reconciliation

| Source | Finding |
|---|---|
| GitHub issues | #43–#47 only (deployment, licensing, billing, browser encryption, large files). No language item. No duplicate created. |
| `docs/decisions/PHASE_C_DECISION_LOG.md` | C-245 (BL-LANG-01), C-246/C-247 (BL-UX-02/02a) are the only language backlog entries. C-245 states: *no new language packs, no new interface languages*. |
| `docs/architecture/BL_LANG_01_LANGUAGE_ENTITLEMENTS.md` §header | Confirms BL-LANG-01 is availability/entitlement only over the existing ten. BL-LANG-02 is its natural follow-up, not a duplicate. |
| `docs/architecture/PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md` §3.1, §3.6, I-C14-2, OD-C14-5 | Two interface packs; the other eight languages deliberately render the English interface; form content in any of the ten; base-or-regional matching by primary subtag. Regional interface variants were never in scope. |
| `docs/governance/CANADIAN_LANGUAGE_STANDARD.md` (C-229, C-233) | `en` and `fr` catalogues **are** `en-CA` and `fr-CA`; AI linguistic review, no mandatory human review. |
| `docs/testing/C19_DEFERRED_VERIFICATION_REGISTER.md` | C19-V-05, V-32 cover bilingual review; nothing regional. |

**Registration (this PR):** **BL-LANG-02**, *Regional Language Variants and Language Pack Architecture*, High, reconcile before C19. Recorded as decision
log entry C-249 (provisional number; PR #128 holds C-248), a roadmap row before Phase C18 (a different hunk from PR #128's row), and one deferred
verification row C19-V-35. Status in all three: **proposed, not approved**.

## 2. Current implementation assessment

### 2.1 Three notions that already exist (they do not share one mechanism)

| Notion | Where | Identifiers | Mechanism |
|---|---|---|---|
| **Interface language** (which text pack renders) | `src/frontend/packages/i18n/src/language.ts` (`INTERFACE_LANGUAGES = ["en","fr"]`, `renderedInterfaceLanguage`), `text.ts` (`createText({ en, fr })`, typed `Translation<typeof en>` parity), `source.ts`, `document.ts` | generic `en`, `fr` | 48 `en` + 48 `fr` catalogue files, ≈9 000 messages each; typed parity; one language source per application |
| **Language preference / entitlement / catalogue** | `UserPreferences/PreferenceHandlers.cs`, `RegionalCatalog.cs` (ten), `Organizations/Catalogues/**`, Authority `OrganizationLanguageEntitlementRow.cs` | the ten family codes | per-user mode+code; org default; C14b `LANGUAGE` policy; BL-LANG-01 permitted/awaiting |
| **Form-content language** | `FormDefinitionTranslation.cs` (`FormLanguages.All`), `FormDefinitionEntityConfigurations.cs` (`FormLanguageSql`, CHECK), layout v3 codec, `packages/form-renderer/src/translations.ts`, `packages/i18n/src/fallback.ts` | the ten family codes, exact case-sensitive | per-text chain: display language → same primary subtag → `en` → source |
| **Regional formatting** | `packages/ui/src/formatting.ts`, `RegionalCatalog.cs` presets, `RegionalPreferencesCard.tsx` | preset keys with locale tags `en-CA`, `en-GB`, `en-US`, `fr-CA`, `fr-FR`, `de-DE`, … | Intl with `{ timeZone, datePreset, numberLocale, language }`, four independent settings |

### 2.2 Where generic and regional identifiers appear

- **Generic only:** `SUPPORTED_LANGUAGES`, `NATIVE_LANGUAGE_NAMES`, `INTERFACE_LANGUAGES`; `supported_languages.json` (`is_interface_language` true only for `en`, `fr`);
  `FormLanguages.All`; Authority `SupportedLanguageCodes` and the DB CHECK `cardinality(permitted_language_codes) BETWEEN 1 AND 10 AND … <@ {ten} AND 'en' = ANY(…)`
  (`OrganizationCatalogConfigurations.cs` lines 114–125); Platform Console `parseConsoleLanguage` (exactly `en`/`fr`, rejects regional tags by design).
- **Regional already:** formatting presets (`RegionalCatalog.cs` DateList `en-GB`/`en-US`, NumberList `en-ca`, `fr-ca`, `en-us`, `fr-fr`), `FALLBACK_SETTINGS` (`en-CA`),
  console `formattingLocale` (`fr-CA`/`en-CA`), import number presets (`mappingModel.ts`), `selectByFallbackChain` (accepts and matches regional tags).
- **Regex that rejects a region subtag:** `ck_supported_languages_code` and `ck_reference_catalog_names_language` use `^[a-z]{2,3}(-[A-Z][a-z]{3})?$`
  (script subtag only). `en-GB` would **fail** both until relaxed.

### 2.3 Hard-coded two-interface-language assumptions (all additive to change)

`InterfaceLanguage` is referenced in 14 files / 98 places; `getRenderedLanguage`/`useRenderedLanguage` in 36 files / 91 places; `createText(` in 30 files / 38 places;
`textIn(` in 12 files / 52 places; `renderedInterfaceLanguage`/`matchSupportedLanguage` in 7 files / 29 places. `SUPPORTED_LANGUAGES` serves **two roles**: it validates language *preferences* and organization defaults (`formatting.ts` ≈247–265) and it *is* the form-content set (`FORM_LANGUAGES = SUPPORTED_LANGUAGES`, `packages/form-renderer/src/layout.ts:53`; `SourceLanguageSelect.tsx:22,27`). Concrete consequences:

1. `<html lang>` is `en` or `fr` (`document.ts`), never a regional tag; a few dozen unit and Playwright files assert it (a loose search finds 33–89 depending on the pattern; the `e2e/c14-*` language specs assert `lang="fr"`).
2. `packages/ui/src/formatting.ts:354,404` format the long date and zone names with the **family** (`en`/`fr`), not a locale; `regionalNames.tsx` does the same for `Intl.DisplayNames`; further `Intl` sites are `form-renderer/src/languageMarks.tsx:102` (`ListFormat`), `form-renderer/src/validationCatalog/index.ts:28` (`PluralRules`) and `SourceLanguageSelect.tsx:10` (`DisplayNames`); `text.ts:46` special-cases `language === "fr"` for plurals and must accept locale tags.
3. `matchSupportedLanguage` maps any `en-*` to `en` and any `fr-*` to `fr`: `en-GB` and `fr-FR` browsers are indistinguishable from Canadian ones.
4. Business seam (`OrganizationCatalogState.cs` 104–112): `LanguageEntitlement is null ⇒ every language permitted`; the literal `"en"` is special-cased as always permitted.
5. Authority `FallbackLanguageCode = "en"`; **every row-less branch of the Authority treats "no row" as "all supported"** (§6.1 lists them).
6. `LanguageEntitlementSetTests.cs` (architecture pin) fixes the supported set at exactly ten and `en` first.

### 2.4 Coverage by surface (what a new locale inherits automatically)

| Surface | Mechanism today | Inherits a new locale? |
|---|---|---|
| Web shell, shared components, features (48 catalogue pairs) | `createText`, rendered language | **No** — needs overlays + runtime change |
| Platform Console (own `i18n/{en,fr}.ts`, own switcher) | independent Console language, localStorage `ef-console-language` | No, and **should not** (§5) |
| Server-produced text (errors, reasons, audit actions, notifications, history) | codes + parameters rendered by the client (OD-C14-3 A; `UserNotification` kinds) | **Yes** — once the client pack exists |
| Form Designer / PG-036 / renderer | ten-family form content; interface chrome via `createText` | content: yes by chain; chrome: needs overlays |
| Built-in validation messages | `packages/form-renderer/src/i18n` (ten-language) | partly (§10) |
| Help and knowledge (C18) | 12 article pairs `help/content/r2026_12/*.{en,fr}.ts` (≈1 250 lines) | No — overlay or inherit (OD-RL-6) |
| Reference catalogue names (countries, divisions, zones) | seed `names.en`/`names.fr` + `Intl.DisplayNames` | Names: inherit family; Intl names: use the locale tag (§9) |
| Export and import | invariant labels with `labelLanguage` = source family; migration packages carry family codes | **Yes, unchanged** (§11) |
| Accessibility announcements | same catalogues (`aria-live` text) | follows the pack |

## 3. Language and locale architecture

### 3.1 Concepts

```
interface locale (5)   en-CA | en-GB | en-US | fr-CA | fr-FR     → which application text pack renders; <html lang>; Intl names/plurals
language family (10)   en fr es it zh-Hans de pt ar hi ru          → form content, entitlement family, native names (UNCHANGED)
regional formatting    country · zone · date · number · currency   → independent, never implied (§9)
```

An **interface locale belongs to exactly one family** (`en-GB` → `en`). A **catalogue row** gains two attributes: `parentLanguageCode` (null for the ten
family rows) and `localeTag` (the canonical BCP 47 tag; `en-CA`, `fr-CA` for the two legacy-key rows, equal to the key for new rows). Standards used:
BCP 47 tags; CLDR `parentLocales` and plural/date/number data through the browser's `Intl` (no new library: OD-C14-2 A keeps the in-house catalogue
engine); .NET globalization is not needed because server text is codes and parameters.

### 3.2 Identifier strategy (OD-RL-1)

| Option | Effect | Risk |
|---|---|---|
| **A (recommended) — keep stored keys, add the canonical tag as an attribute** | `en` ≡ interface locale `en-CA`, `fr` ≡ `fr-CA`; new rows `en-GB`, `en-US`, `fr-FR`. `lang`, `Intl` and resource lookup always use the canonical tag. | The key `en` means both *the English family* (form content) and *the Canadian locale* (interface). Resolved by one rule: family availability = any member locale effective (§6.1). |
| B — re-key `en`→`en-CA`, `fr`→`fr-CA` | Fully canonical stored identifiers. | Rewrites Authority entitlement arrays and CHECKs, frozen onboarding statements, user and organization preference rows, `LANGUAGE` policy rows and journal evidence; collides with form content in family `en` (signed layouts and digests use `en`). Rejected. |

Aliasing is **not** added to APIs. `en-CA`/`fr-CA` are accepted only as browser tags and as display identifiers; API requests use catalogue keys.

### 3.3 Language pack options

Measured on `main`: 9 028 English and 8 973 French messages in 48 file pairs. Messages containing a Canadian-only spelling (per `canadian-spelling.json`
variants): **393 (4.4 %)** — this is the `en-US` delta. Messages containing an `-ize/-yze` form: **730 (8.1 %)** — the `en-GB` delta under `-ise`
(OD-RL-5). Either: 889 (9.8 %). French: "fiche" appears in 947 messages and is kept (OD-RL-7); the identified Canadian-specific terms (*courriel*,
*téléverser*, …) touch roughly 100–200 messages. These are indicative counts from a script (scratchpad `count.py`/`countfr.py`), not review results.

| Criterion | A. Five complete independent packs | B. Neutral base + five overlays | **C. Canadian bases + three overlays (recommended)** |
|---|---|---|---|
| Messages to author and keep | ≈45 000 | ≈18 000 + five overlays; the current Canadian text is first rewritten into a base | ≈18 000 + ≈2 500 overlay messages |
| Implementation complexity | Low runtime, very high authoring | Highest: re-baselines every catalogue | Low–medium: one resolver, overlays optional per owner |
| Maintenance (a new key) | five edits | one edit + overlay audit | one edit; overlay only if locale-sensitive |
| Duplication | ≈70 % identical text copied | none | none |
| Fallback | none needed; drift risk | overlay → neutral base | overlay → Canadian base **inside the family only** |
| Runtime cost | five bundles | one base + overlays | overlays are small; load on selection |
| Completeness | per-pack typed | resolved pack tested | resolved pack tested (§3.5) |
| Linguistic accuracy | independent | neutral base reads wrongly in every locale | Canadian text stays exactly as accepted (C-229); regional text only where it differs |
| Security terminology | five places to drift | one base | one base; terms locked (§4.3) |
| Backward compatibility | rewrites existing catalogues | rewrites existing catalogues | **none required**: `en`/`fr` files and keys unchanged |
| Future language expansion | each language ×N regions | requires a neutral base per family | same pattern: a family base plus overlays |

**Not selected, with reasons:** *runtime transform* of Canadian text (find-and-replace) — rejected: ambiguous words (`license`/`licence`, `program`,
`practice`, `check`/`cheque`) and the owner's no-indiscriminate-replacement rule; *a message-format library* — rejected by OD-C14-2 A and not needed.

### 3.4 Pack and resolution model

- `en-CA` is the typed source (`E`). `fr-CA` stays `Translation<E>` (complete, parity-checked at compile time). `en-GB`, `en-US` are `Overlay<E>` =
  a partial map over the same keys with the **same placeholder set**; `fr-FR` is `Overlay` over `fr-CA`. `createText({ en, fr, overlays? })` — the new
  third property is optional, so every existing call stays valid.
- **Resolution per message:** locale overlay → family base (`en-CA` or `fr-CA`). The existing rule that a key missing from `fr-CA` shows the `en-CA` source text (`text.ts` `messageFor`) is kept; it can only trigger if `fr-CA` is incomplete, which the typed parity forbids, and the §3.5(4) test guards it. A regional overlay never falls back to a different overlay and never to another family.
- **Two constants replace the one overloaded list** (mandatory): `INTERFACE_LOCALES` (the five; preferences, organization default, pickers, `lang`) and `FORM_LANGUAGE_FAMILIES` (the ten; form source and translation languages, `FORM_LANGUAGES`, native names, `languageChoices` for forms). Growing `SUPPORTED_LANGUAGES` itself would silently make `en-GB`, `en-US`, `fr-FR` authorable form languages that the backend `FormLanguageSql` CHECK then rejects.
- **Additive runtime API** (the existing family API is unchanged, which bounds the diff): `InterfaceLocale` type; `getRenderedLocale()` / `useRenderedLocale()`;
  `interfaceFamily(locale)`; `textIn(locale | family)` (a family maps to its Canadian base). `getRenderedLanguage()` keeps returning the family.
- **A base pack is never a selectable language by itself.** Selectable locales are exactly the catalogue rows with `isInterfaceLanguage = true`; the five
  are those rows. There is no neutral `en` pack to select: `en` *is* en-CA.
- **Authoring aid, not runtime:** a script may *propose* overlay entries from the per-locale lexicon (whole-word matches only, protected terms
  excluded) and write them to committed overlay files that are then reviewed message by message. The committed overlay is the artefact.

### 3.5 Missing-override and fallback detection (resolved-pack validation)

Run for every interface locale over the **resolved** pack: (1) key completeness and parameter parity against the family base (existing
`catalogParityProblems`); (2) overlay keys ⊆ base keys and each overlay value differs from its base value (no redundant overrides); (3) **residual
forms:** the resolved `en-US` pack contains none of the Canadian-only forms, `en-GB` none of the `-ize` forms (modulo an explicit allowlist), `fr-FR`
none of the terms the fr-FR lexicon marks Canadian-only — this is what detects a *missing* override, including for newly added messages; (4) no
cross-family leakage: an `fr-*` resolved pack has no message equal to its English source unless allowlisted (existing English-leakage test extended);
(5) plural categories valid for the locale's `Intl.PluralRules`; (6) security-terminology set (§4.3). At runtime a missing overlay silently
resolves to the family base; **dev builds log it once**, production does not.

## 4. Regional terminology strategy

### 4.1 Illustrative differences (not exhaustive)

| Concept | `en-CA` (base) | `en-GB` | `en-US` |
|---|---|---|---|
| organization / authorization / localization | `organization` | `organisation`, `authorisation` (OD-RL-5) | `organization` |
| catalogue, centre, colour, behaviour | `catalogue`, `centre`, `colour`, `behaviour` | same | `catalog`, `center`, `color`, `behavior` |
| cancelled, labelled, modelling | `cancelled`… | same | `canceled`, `labeled`, `modeling` |
| enrol, fulfil | `enrol`, `fulfil` | same | `enroll`, `fulfill` |
| licence (noun) | `licence` | `licence` | `license` |
| grey, defence, cheque | `grey`, `defence`, `cheque` | same | `gray`, `defense`, `check` |
| dialogue (prose) | `dialogue` | `dialogue` | `dialog` |
| cell phone / mobile | `cell phone` | `mobile phone` | `cell phone` |
| postal/ZIP | `postal code` | `postcode` | `ZIP code` |

| Concept | `fr-CA` (base) | `fr-FR` (candidates; to be confirmed against the sources below) |
|---|---|---|
| email | *courriel* | *courriel* is in official French usage; *e-mail* and *mél.* also occur — decide in WP-1 |
| upload / download | *téléverser* / *télécharger* | *téléverser* is recognized; *importer*/*envoyer* are common |
| mobile phone | *téléphone cellulaire* | *téléphone portable* |
| weekend | *fin de semaine* | *week-end* |
| record (product term `fiche`) | *fiche* | *fiche* is usable in France; *enregistrement* is the database sense — keep `fiche` (OD-RL-7) |
| typography | no space before `? ! ;`; non-breaking space before `:` and inside « » | narrow no-break space before `? ! ;`, non-breaking space before `:` and inside « » |

### 4.2 Sources (to be verified in WP-1, then recorded with versions in the glossary)

`en-CA`: Canadian Oxford Dictionary, *The Canadian Style*, TERMIUM Plus (existing standard, unchanged). `en-GB`: a named UK style (for example the GOV.UK
style guide) plus a UK dictionary, and CLDR `en_GB`. `en-US`: Merriam-Webster and a named US style guide, and CLDR `en_US`. `fr-CA`: OQLF and
TERMIUM Plus (unchanged). `fr-FR`: the Académie française dictionary, FranceTerme (DGLFLF) and the Imprimerie nationale typography code, and CLDR `fr_FR`.
CLDR release `release-49` is already the project's pinned data source (`ReferenceData/PROVENANCE.md`).

### 4.3 Glossaries and locked security terminology

`src/frontend/packages/i18n/GLOSSARY.md` becomes one glossary with a **base section (en-CA ↔ fr-CA, unchanged)** and one short **variance section per
overlay locale** listing only differing terms, by area: navigation; forms and records; security and governance; document management; administration;
validation messages; help; accessibility. Security terms (*passkey*, *FIDO2*, *step-up verification*, *passphrase*, *legal hold*, document
security levels, *authority* roles) are **locked**: a regional overlay may change spelling of a locked term, never its wording or meaning, and a test
asserts the locked term set per locale. Canadian terminology is never replaced globally by American or British terminology: every difference
lives in an overlay.

## 5. Platform Console — own language

The Console keeps its own `en`/`fr` switcher and packs (`apps/platform-console/src/i18n/language.ts`, `parseConsoleLanguage`). Operators are the vendor's staff; the
Console language is **independent of any organization's entitlements** (BL-LANG-01 already states this). Recommendation: unchanged (OD-RL-4 A). Console
*pages that manage entitlements* must show the thirteen rows grouped by family (§6.4) in the Console's own language.

## 6. Entitlement design (Platform Console → Authority → business)

### 6.1 Can the existing model do it? Yes, with four bounded changes

The permitted set, awaiting set, revisions, audit on the organization stream, platform-plane write, delegated accept command and the single business seam
(`OrganizationCatalogState` LANGUAGE) are all keyed by language code and need no new concept. Changes:

1. **Supported set: ten → thirteen** (the ten, then `en-GB`, `en-US`, `fr-FR` as sort orders 11–13; the ten keep their orders). Updated in the Authority constant,
   the business `ReferenceCatalogSeed`/`supported_languages.json` (catalogue version bump, digests regenerated), `RegionalCatalog.Languages`, and the
   pin test `LanguageEntitlementSetTests` (now thirteen, order and parents pinned). `FormLanguages.All` and layout codecs stay at ten.
2. **Row-less baseline frozen to the original ten — in every row-less branch, from one constant** (`LegacyBaselineLanguageCodes`). Paths to change, found by the design review: Authority `OrganizationLanguageEntitlementService.cs` previous-permitted at lines 68 and 93, `Wire` at 264 and `View` at 266–270 (without this, the Console GET would show `en-GB`, `en-US`, `fr-FR` as permitted for every legacy organization and an operator PUT echoing the view would permit them), the *restricted* flag at 270 (compared with the supported count); `OrganizationLanguageEntitlementRow.cs` `IsPermitted`/`IsEffective` (`row is null ⇒ IsSupported`) and `NextAwaiting`; `OrganizationCatalogService.cs` `ForHeads` (null for a row-less organization) and the default-language effective check that is skipped without a row (so the Authority must itself refuse a row-less organization defaulting to `en-GB`); business `OrganizationCatalogState.cs` 65–70 and 104–112 (non-entitled languages are disabled only `if (languageEntitlement is not null)`), `CatalogueLookupHandlers.cs:172`, `CataloguePolicyHandlers.cs:131,282,468`, `RegionalSettingsHandlers.cs:104`. Consequence: **no Authority data is rewritten**, no existing organization gains a variant, and permitting one later puts it in *awaiting enablement*. **Required test:** a legacy (row-less) organization sees exactly the ten in the Console GET, the lookup, the policy list and the default-language validation, and is refused `en-GB` everywhere.
3. **Authority DB CHECKs relaxed** (`cardinality … BETWEEN 1 AND 13`, `<@ thirteen`, English rule per OD-RL-3) and the two business regexes relaxed to allow a region
   subtag. Relaxations only; every existing row stays valid. Authority and business migrations ship before any variant is permitted ("expand, then enable").
4. **The catalogue row means *locale only*; the family is derived.** The `LANGUAGE` policy and entitlement rows keyed `en`/`fr` govern the **interface locales `en-CA`/`fr-CA`** (and, for the eight other families, the family itself). A **form-content family** is available for authoring, translation targets, display and imports iff at least one of its interface locales is effective (eight single-row families: the row). Consequences, stated so none is left implicit: disabling or withdrawing `fr` removes `fr-CA` from the interface pickers but does **not** remove French as a form-content family while `fr-FR` is effective, and permitting `fr-FR` without `fr` is allowed; an organization default language may be any effective locale (including `fr-FR`); the Authority default-language invariant (`OrganizationCatalogBodies.cs:81`) and the C14b option policies keep operating on locale keys. **Consumers that must move to the family predicate:** `SourceLanguageSelect`, form translation-target and source-language validation (`FormDesigner` translations handlers, `FormNameLocalization`), the PG-036 language list, the form display-language offer, import/export label-language checks, and publish-impact language completeness. Consumers that stay on the locale: preference pickers, organization default, `lang`, `Intl`, text packs.

### 6.2 Independent permitting, defaults and mandatory fallback

Each locale is independently permitted, awaiting, enabled. Example: permitted `{en-CA, fr-CA, en-GB}` ⇒ `en-US`, `fr-FR` are absent from every picker and
cannot be enabled by an organization manager (`LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION`, existing).
The existing invariant is "`en` is always permitted and never awaiting". Interpretation today: **generic `en`, which is Canadian English** (`FallbackLanguageCode`,
`OrganizationLanguageEntitlementRow.cs:44`; seam `OrganizationCatalogState.cs:104–109`; DB CHECK). With several English locales, three behaviours are possible
(OD-RL-3):

- **A (recommended for v1).** `en` (`en-CA`) stays always permitted and never awaiting. Zero change to existing invariants; the variants are purely additive.
  An organization cannot exclude `en-CA`.
- **B.** *At least one English locale* is permitted and effective; `en-CA` itself becomes optional. Honours "independently permitted" for `en-CA` fully, at the cost
  of relaxing the CHECK and four code paths (Authority `Check`, `NextAwaiting`, business seam, onboarding forced-on). The technical fallback pack (`en-CA`) always ships
  in the bundle either way.
- **C. French-only organizations.** Not representable under A or B (an English locale is always effective). Supporting it means the English family is only a technical
  fallback for untranslated form content and diagnostics, with no English picker choice. Presented as an owner decision (OD-RL-3); not silently changed.

Default language: must be effective (existing invariant 3) — unchanged. Withdrawing the default is refused — unchanged.

### 6.3 Onboarding, awaiting enablement, revisions, recovery, migration

- **Onboarding:** the Console checklist lists thirteen grouped rows; the default language and the mandatory English row are forced on; variants default to unchecked;
  frozen into the onboarding statement as `PermittedLanguageCodes` (omitted ⇒ the legacy ten, i.e. **today's meaning**). New contract values are additive; OpenAPI regenerated.
- **Awaiting enablement / revisions / concurrency / staged save:** unchanged; the rule `awaiting' = (awaiting ∩ permitted') ∪ (permitted' ∖ permitted)` with the frozen
  baseline gives the correct result for the first permitting of a variant.
- **Authority integrity:** the entitlement row stays outside the security-command journal (documented BL-LANG-01 residual). BL-LANG-02 does not change that and
  adds one exposure: an AuthorityDb restore from an older backup would lose variant permits (narrowing, not an authorization rollback; user preferences naming a
  withdrawn variant fall back with a notice). Journal replay for the row remains the production item; the signed catalogue **head** verification is unaffected
  because heads carry organization policies, not the reference set — **to be confirmed in WP-2** by reading how a reference catalogue version bump interacts with
  verified heads (the reference snapshot is verified against the seed digests in `ReferenceCatalogDigests.cs`, not by the Authority).
- **Existing organizations:** no row writes, no head rewrite. Their effective languages are bit-for-bit the same.
- **Recovery and restore:** old business backup + new Authority: harmless (no variant preferences). New business + old Authority: variant preferences are non-effective ⇒ fallback with a notice.

### 6.4 Console and Organization surfaces

Reuse `OrganizationLanguagesCard.tsx`, `LanguageChecklist.tsx` and the `CheckboxGroup` shared control, grouped under family headings (§13). No new components except a
group heading.

## 7. Organization language configuration (PG-044 Languages)

Reuse the BL-UX-02 workspace `Catalogues and Availability → Languages` (section link, compact rows, availability switch, state in words, server-side search,
Enabled/Disabled/Awaiting filters, staged save with review, justification, revision and concurrency). Changes: (1) rows grouped under **English** and **Français**
headings, each row `native name (region)` + canonical tag + state; (2) the other eight families stay single rows; (3) the default selector lists only effective
locales; (4) an optional one-line **preview** per selected row (§13). Each locale is independently switched; enabling a not-permitted locale remains impossible; existing
organizations see no new row until the platform permits it, and a newly permitted row appears as *Awaiting enablement*.

## 8. Individual user preferences

- **Picker:** `RegionalPreferencesCard.tsx` lists effective locales grouped by family, each with its native name marked with its own `lang`/`dir`. Only supported ∧ permitted ∧
  enabled values are offered; a stored value that is no longer effective is shown as a read-only historical value (existing BL-LANG-01/C14b behaviour).
- **Initial default and migration:** missing row = `OrganizationDefault` (unchanged). Existing `Explicit en`/`fr` stay and render the Canadian packs. No preference row is rewritten.
- **Browser matching** (`matchInterfaceLocale`, replaces the family-only match for locale choice): exact tag among the *effective* locales → CLDR-parent-based family-mate
  among the effective locales (`en-AU`, `en-NZ`, `en-IE`, `en-IN`, `en-ZA` → `en-GB`; `en-US`, `en-PR` → `en-US`; `fr-BE`, `fr-CH` → `fr-FR`; OD-RL-8). This mapping is a **product policy**, not CLDR derivation: CLDR gives `en-AU` and `en-NZ` the same parent `en-001` as `en-GB`, and `fr-BE`/`fr-CH` the parent `fr` → bare family tag → the organization
  default if in that family, else the first effective locale of the family in catalogue order → **no match in any effective locale ⇒ the organization default with the existing
  notice**. A browser tag is a request, never an entitlement: it cannot select a locale that is not effective.
- **Withdrawal or disablement of an explicit choice:** (1) a same-family effective locale (the organization default if it belongs to the family, else first in order);
  (2) only if the family has no effective locale, the organization default **with a visible notice** (never silent, never a different family without a notice). The stored
  preference is untouched and takes effect again when re-enabled.
- **Organization switching, session refresh, cross-tab:** unchanged mechanisms (AC-C14-25 re-resolution on organization switch; `BroadcastChannel` preference messages
  AC-C14-02; head revision refresh). Entitlement changes apply at the next catalogue-state refresh, as today.

## 9. Language versus regional formatting

Four settings stay independent (`formatting.ts`): time zone, date format, number format, **language**. Rules:

1. Choosing a locale writes **nothing** to country, zone, currency, date preset, number preset, address validation or jurisdiction. `en-GB` ≠ GBP/UK/London; `fr-FR` ≠ France rules.
2. The locale tag is used only for *language-dependent text*: `Intl.DisplayNames`, month and weekday names inside the long date, zone generic names, plural rules, `lang`. Today
   these use the family (`en`/`fr`); they move to the locale tag. For `en-CA`/`fr-CA` the output is expected to match today's; this is **unverified** (CLDR zone names can differ between `fr` and `fr-CA`), so WP-3 adds a snapshot test of the long date and zone generic names before and after.
3. Date order, hour cycle and digit grouping continue to come from the *preset* the user or organization chose (`datePreset.intlLocaleTag`, `numberLocale`), not from the language.
4. **Suggestions, never overwrites** (OD-RL-9): when a user or organization first selects a locale and has no explicit setting, the settings page may *offer* the matching preset
   (en-GB → `dmy-24h`; en-US → `mdy-12h`/`en-us`; fr-FR → `fr-fr`) with a preview; an explicit existing preference is never changed.
5. Currency remains an organization/field attribute (ISO 4217), never inferred from locale.

## 10. Form Designer and form translations

- **Form-content languages stay the ten families (OD-RL-2 A, recommended).** Source language, translation targets, preview language, record display language, labels, dropdown labels,
  descriptions and validation messages keep family codes. The existing chain already matches regional preferences by primary subtag (`selectByFallbackChain`, `fallbackChain`),
  so an `en-GB` or `fr-FR` viewer is shown the form's `en` or `fr` text with **no** fallback flag, and the text is shown exactly as the owner authored it. No owner-authored content,
  published version, translation, digest or Authority evidence is touched.
- **Regional form translation targets (OD-RL-2 B, not recommended now):** would add `en-GB`, `en-US`, `fr-FR`, `fr-CA`, `en-CA` as authorable codes. Cost: `FormLanguages.All`, the
  `FormLanguageSql` CHECK, layout v3 codec allowlists and test vectors, form-renderer types, entitlement (family vs locale), publish impact completeness, G21 digest vectors.
  Benefit: an author could ship `en-GB` wording in one form. Defer until a customer needs it; the chain already supports the lookup.
- **Chrome and built-in validation messages** (`packages/form-renderer/src/i18n`, ten languages): the `en`/`fr` rows are interface packs. When the form display language is in the
  same family as the viewer's interface locale, built-in messages use the viewer's locale overlay (consistent with surrounding UI); otherwise the family base. Other eight languages unchanged.
- **Existing approved form-content languages:** unchanged; their entitlement is the unchanged `LANGUAGE` policy. Nothing is removed.

## 11. Application-wide localization impact

| Area | Inherited automatically | Explicit work |
|---|---|---|
| Navigation, shared components, 48 feature catalogues | no | overlays for `en-GB`, `en-US`, `fr-FR`; runtime resolver |
| Organization administration, Form Designer, records, documents, security and governance | no (same catalogues) | included above |
| Notifications, errors, reasons, audit action labels, history kinds | **yes** (codes + parameters rendered by the client) | none beyond the client packs |
| Accessibility announcements, `aria-label`s | follow the pack | `lang` becomes the canonical locale tag |
| Help and knowledge | no | overlays or inherit (OD-RL-6) |
| Export labels | **yes**, invariant by decision (OD-C14-8 A); `labelLanguage` = source family | none |
| Import / migration packages | **yes**; family codes; the existing ten | none; packages with a regional form-content code are refused as today |
| Localized catalogues (names of countries, divisions, zones, list options) | family names | `Intl.DisplayNames` with the locale tag; seed `names` overlays deferred (small CLDR `en_GB`/`en_US` differences; residual) |
| Platform Console | n/a | unchanged (§5) |

Adding three identifiers to a picker is **not** complete regional support: the overlays, resolver, `lang`/Intl changes, entitlement and tests are the support.

## 12. Backward compatibility and migration

| Item | Treatment |
|---|---|
| Existing `en`/`fr` identifiers | stay; meaning documented as `en-CA`/`fr-CA`; never rewritten |
| Existing organizations / entitlement rows | unchanged; row-less = legacy ten; **no variant granted** |
| Existing user preferences, organization defaults | unchanged; render the same packs |
| Existing forms, translations, published versions, historical records | unchanged; family codes; no digest or evidence change |
| Exported archives, import/migration packages | unchanged; packages remain valid; no regional language codes introduced |
| Authority integrity evidence | only the entitlement row's CHECK/constant change; no signed content changes |
| Restored databases | §6.3 |
| Rollback of the application image | the old image treats an unknown stored code as invalid and falls back to `en` (verified by reading `formatting.ts` 252–265 and `PreferenceHandlers.cs` 129); no data loss. Recommended rollout: migrations (relaxations) → catalogue rows and packs deployed but not permitted → platform permits per organization |
| Aliasing | none in APIs; `en-CA`/`fr-CA` accepted only as browser tags and display identifiers |

## 13. Proposed user interface

All inside the existing BL-UX-02 workspace and shared components (checkbox group, switch rows, state words); no global layout or typography change.

```
Catalogues and Availability  ›  Languages                       [ Search languages…        ]  [ All ▾ ]
Languages your platform permits for this organization. Turn each on or off; the default must stay on.

 English
   English (Canada)           en-CA    ● Enabled   ◉ Default
   English (United Kingdom)   en-GB    ○ Awaiting enablement                      [ Enable ]
   (English (United States) is not permitted for this organization and is not listed.)
 Français
   Français (Canada)          fr-CA    ● Enabled
 Español                      es       ● Enabled
 Italiano                     it       ○ Disabled by organization
 …
 Preview  (lang="en-GB")   Organisation catalogue settings  ·  Save changes  ·  This field is required.
```

Platform Console (new organization and organization page): the same grouped checklist (`CheckboxGroup`), English (Canada) and the default forced on, other rows unchecked by default, with the
existing justification and revision-conflict message. User preference card: a grouped select of effective locales with native names. Language preview is optional and low-cost
(three strings from the resolved pack); recommended because it lets an owner confirm a variant before enabling it.

## 14. Implementation work packages (proposal; estimates in agent-hours best / expected / worst; elapsed ≈ 40 % with two or three lanes)

| WP | Content | Reuses | Extends | New | Migration / Authority | Targeted verification | h |
|---|---|---|---|---|---|---|---|
| **1** | Standards and lexicons: per-locale variance sections in `GLOSSARY.md`; locale-aware spelling/term checker (`canadian-spelling.json` per-locale dictionaries; `check_canadian_spelling.py`); `CLAUDE.md` and `CANADIAN_LANGUAGE_STANDARD.md` amended; source verification | existing checker, glossary, AI review (C-233) | dictionary schema | `locales` lexicon | none | checker self-tests; lexicon vectors | 1.5 / 2.5 / 4 |
| **2** | Identity and entitlement: 13-row seed, `parentLanguageCode`/`localeTag`, catalogue version bump and digests; Authority constants, frozen baseline, CHECK relaxations; business seam family predicate; onboarding contracts and OpenAPI | BL-LANG-01 service, seam, onboarding, heads | rules, seed, regexes | derived family predicate | **Authority and business migrations (relax only)** | Authority entitlement unit tests (baseline, awaiting, no auto-grant), pin test, contract tests, migration up from `main`, `DatabaseNamingTests` | 3 / 5 / 8 |
| **3** | `packages/i18n` runtime: `InterfaceLocale`, overlay-aware `createText`, resolution, `matchInterfaceLocale`, `lang` tag, `Intl` locale use in `formatting.ts`/`regionalNames`, missing-overlay dev log | `createText`, source, broadcast | API additively | resolver, validators | none | vitest for chains, matching, no cross-family fallback | 3 / 5 / 8 |
| **4a** | English overlays (`en-GB`, `en-US`): shell, shared, errors, then features (proposal script + reviewed commits) | glossary, catalogues | per-owner overlay files | overlays | none | resolved-pack tests (§3.5) | 4 / 7 / 11 |
| **4b** | `fr-FR` overlay and typography rules | fr-CA pack | | overlay | none | resolved-pack tests, French leakage | 2 / 3.5 / 6 |
| **4c** | Help overlays or declared inheritance (OD-RL-6) | C18 content | | overlays | none | `helpContent.test.ts` | 1.5 / 3 / 5 |
| **5** | Surfaces: Console checklist/card grouping, PG-044 Languages grouping + preview, preference picker, browser/notice flow | `CheckboxGroup`, workspace, cards | grouping | group heading, preview | none | component tests, one Console and one web Playwright path | 3 / 5 / 8 |
| **6** | Verification and administration: update `lang` assertions (a few dozen files, incl. `e2e/c14-*` and plural logic in `e2e/c14-catalogs.ts`), OpenAPI and generated-client regeneration, manifest, register `canadian-spelling.json` entries for every new overlay file, Console `i18n/{en,fr}.ts` stays without overlays, contract and focused Stage B classes for entitlement and fallback, hosted CI | existing suites | | | none | below | 3 / 5 / 8 |
| **7** | Orchestration, two AI reviews, corrections, decision-log and register updates | | | | | | 2 / 3 / 5 |
| | **Total agent effort** | | | | | | **≈ 23 / 39 / 63 h** |

For scale: C14 (two languages, ten-language forms) was 44.5 / 72 / 114.5 agent-hours.

### 14.1 Verification strategy (streamlined; mandatory security and integrity retained)

- **Always, once per work package, focused:** Authority entitlement and onboarding unit classes (baseline-ten, awaiting, default and English invariants, no auto-grant, journal/heads
  untouched); architecture pin; business contract classes for catalogue state, preferences and settings; `DatabaseNamingTests`; migrations from `main`; vitest for `packages/i18n`,
  `ui` formatting, the touched features; spelling/term checker; generated-client and manifest checks; **no repeated comprehensive local runs**.
- **Once before merge:** hosted CI; the focused Stage B classes for language entitlement (existing `BlLang01LanguageEntitlementTests`) extended for variants; one Playwright path per
  surface in the dev stack, never against the owner's data (Playwright isolation rule).
- **C19 (new row C19-V-35):** all five locales across the PB-14 matrix (320/768/1440 px, 200 %/400 % zoom, axe), NVDA/VoiceOver with the correct voices for `en-GB`/`fr-FR`, long-label wrapping in French,
  visual review of every overlay-touched page, browser-language matrices, cross-tab and organization-switch behaviour, Arabic right-to-left regression, help pages.

### 14.2 Permanent standards (CLAUDE.md evolution, to propose in WP-1)

- Future user-facing features ship `en` and `fr` (the Canadian bases) **and** add an overlay only for messages whose text is regional; they never copy identical text into overlay files.
- Resolved-pack checks of §3.5 run in CI for all five locales; a failing resolved pack fails the build.
- The C-233 AI linguistic review and the glossary-consistency review stay; no mandatory human linguistic review unless an external legal or contractual requirement applies; AI
  review is never described as human certification.
- Technical identifiers (keys, codes, routes, columns, ARIA roles, brands) never follow regional spelling.

## 15. Focused review findings

One fresh-context read-only AI review (one subagent; not an independent human review) verified the claims against `origin/main`. Citations and counts were accurate except
`InterfaceLanguage` (14 files / 98 places, corrected) and the `lang`-assertion count (not reproducible; corrected to "a few dozen"). **Confirmed material defects, all corrected in this document:**

1. **Row-less baseline was listed incompletely.** Several Authority and business paths treat "no row" as "all supported" (`Wire`/`View`, previous-permitted sets, `ForHeads`, the skipped default-language check, seam lines 65–70). §6.1 item 2 now enumerates them, requires one constant in every branch, makes the Authority itself refuse a row-less organization defaulting to a variant, and adds a required test that a legacy organization sees exactly ten.
2. **`SUPPORTED_LANGUAGES` has two roles** (preferences and the form-content set). §2.3 records it and §3.4 mandates two constants, `INTERFACE_LOCALES` and `FORM_LANGUAGE_FAMILIES`, so variants never become authorable form languages.
3. **The family predicate collided with the policy keyed `fr`.** §6.1 item 4 now defines the key row as *locale only*, derives the family separately, states the consequences for disabling `fr`, permitting `fr-FR` alone and an `fr-FR` default, and lists the consumers that move to the family predicate.

Minor findings applied: fallback wording (§3.4), plural guard and the missed `Intl` sites (§2.3), unverified "identical output" now a WP-3 snapshot test (§9), CLDR mapping stated as product policy (§7/§16, OD-RL-8), new OD-RL-11 for the C-229 amendment, work-package scope gaps (§14). The reviewer's verdict: architecture sound; defects 1–3 had to be resolved before approval. They are resolved in the text, not yet proven by any test.

## 16. Outstanding owner decisions

| ID | Decision | Options | Recommendation |
|---|---|---|---|
| OD-RL-1 | Stored identifier strategy | A keep `en`/`fr` as keys with canonical tag attribute; B re-key to `en-CA`/`fr-CA` | **A** (§3.2) |
| OD-RL-2 | Form-content languages | A ten families unchanged; B regional form translation targets | **A**; B later if a customer needs it |
| OD-RL-3 | Mandatory English fallback and French-only organizations | A `en-CA` always effective; B at least one English locale; C allow French-only | **A** for v1; B or C as later relaxations |
| OD-RL-4 | Console language | A en-CA/fr-CA only; B add regional switcher | **A** |
| OD-RL-5 | `en-GB` convention | A `-ise` (UK public-sector convention); B Oxford `-ize` | **A** |
| OD-RL-6 | Help content | A overlays in the same release; B inherit Canadian text first and add overlays later | **B** if schedule matters; **A** otherwise (complete resolved pack either way) |
| OD-RL-7 | `fr-FR` terminology of `fiche` and the typographic spacing rules | A keep `fiche`, adopt the France typography rule; B dedicated terminology review | **A**, with AI review (C-233) |
| OD-RL-8 | Browser tag mapping | A product-policy family-mates (`en-AU` → `en-GB` …, informed by CLDR `en-001`); B exact tag only | **A** |
| OD-RL-9 | Formatting suggestion when a locale is first chosen | A offer matching presets; B none | **A** (suggest only) |
| OD-RL-10 | Reference catalogue name overlays (`en-GB`/`en-US` country and zone names) | A defer; B include | **A** |
| OD-RL-11 | Amendment of C-229 (permanent owner decision: Canadian standards for all human-readable product text) | A C-229 stays the standard for `en-CA`/`fr-CA` and for the Canadian bases; the new locales are explicit, scoped exceptions recorded as an amendment; B supersede C-229 | **A** (the owner must record the amendment; WP-1 only drafts wording) |

## 17. Remaining limitations

- The linguistic sources of §4.2 are named, not yet fetched or verified; the French candidates in §4.1 are indicative, not reviewed.
- Overlay percentages are script counts of existing catalogue values (heuristic regular expressions), not a translation review; real overlay volume is established in WP-4.
- No code, migration or test was run for this proposal; every behaviour statement about existing code is from reading it (cited).
- The interaction of a reference catalogue version bump with verified organization heads is a **named open check** for WP-2 (§6.3).
- Production items unchanged: the entitlement row is outside the security-command journal (BL-LANG-01 residual); AI linguistic review is not human certification.
- This design is not an approval; no implementation, merge, deployment or C19 work is authorized by it.
