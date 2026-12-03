# Phase C14b WP-0 — Organization Catalogues and Availability Policies

**Status (2026-12-02, C-232; amended C-234): OD-C14b-1…9 RESOLVED under owner-delegated authority (owner assignment of 2026-12-02 §4–§5;
§9 and §15); amended after the fresh-context AI delta review of 2026-12-02 (§16: 0 blocking, 12 material, 13 minor, every finding
dispositioned); targeted AI re-review complete; corrections applied; approved within owner-delegated authority (C-234) (§16 "Targeted
AI re-review (2026-12-02)": 0 blocking, 3 material, 7 minor, every finding dispositioned); implementation obligations in §17; 28 acceptance
criteria (§6); not implemented; not an independent human review and not a formal acceptance.**
- **Integration (2026-12-03, C-237):** implemented and integrated into `main` `fa750ed7` (PR #113, squash pinned to `89fe5b89`, tree identical; signed history `archive/c14b-final-head-89fe5b89`); formal acceptance pending; not production-ready; remaining obligations §18.9 and §18.10a.
- **Implementation (2026-12-02/03, C-236):** implemented in Development/Test on `c14b/integration` (`9c839b56`), AI-reviewed only, not
  accepted, not production-ready; integration pending its conditions. Implementation record and acceptance-criteria reconciliation: §18.
- Original status (C-232): proposed; owner decisions open; not to be merged. Superseded by the owner assignment of 2026-12-02, which
  delegates the nine decisions and authorizes conditional integration of this design PR.
- Authorized by the owner assignment of 2026-12-01 §11 ("C14 final closure, Canadian language standards, integration and C14b WP-0
  design"), after the C14 integration (C-231; `main` `efd8b32e`, closeout `919b6394`).
- Corrected after one fresh-context AI design review (§14: one blocking, twelve material and eight minor findings, all incorporated); not
  an independent human review.
- **Baseline:** `main` `919b6394`. Inventory performed read-only against that tree (§1).
- **What this is not:** an implementation, a production-readiness statement, an acceptance of C10–C14, or a change of any binding
  requirement. C14b is the authorized subdivision of the original C14 scope (OD-C14-1 A, C-227); it is **not a reduction of
  requirements**.

Normative sources:
- **CLAUDE.md §2.1** (`OrganizationSettings` one-to-one with the tenant; "initial organization creation requires an explicit country and
  validated defaults, with an editable preview and auditable updates"; OrganizationOwner administers *only its own organization's*
  settings and dependent-list associations), **§4E** (preference modes; stable server-validated preset keys), **§4F** (role and permission
  keys; precedence; geography; reference tables; ordering rule `(context_priority, database_sort_order, stable_option_key)`; time-zone
  geographic mappings; affinities; default precedence; dependent selectors; API shape; audit events), **§4G** (organization-scoped
  enable/disable for every organization-governed catalogue, "countries/regions" included; disabling is not deleting; absent policy row =
  enabled; atomic defaults; historical values shown as unavailable and **save blocked** while an actively validated disabled value remains;
  read endpoints return "a localized safe display label and explicit disabled/invalid status"; nine acceptance scenarios), **§4H**
  (projections and disabled options), **§4C** non-inference.
- **CLAUDE.md §11** #44, #47, #48, #49, #50, #53, #54, #55 (owned by C14b; register rows dated 2026-12-02; #44 by OD-C14b-7 A).
- **Screen catalogue:** PG-044 "Organization catalogs and availability" (`/app/organization/catalogs`) and PG-045 "Organization-dependent
  mappings" (`/app/organization/catalogs/dependencies`), both owned by the `organizations` frontend feature (`CLAUDE-DESIGN.MD` L1152–1162,
  L1423–1424); PG-043 (regional settings) "Cannot set disabled default".
- **Roadmap row C14b:** organization-managed catalogues; §4G availability enforced on every applicable save path; PG-044; PG-045;
  administrative subdivisions; geographic time-zone mappings; contextual ordering; **D9-9b** (version comparisons cover
  organization-disabled catalogue values, C-179); organization language availability for form languages; **the catalogue part of G21**
  (§4.10 of `docs/security/G21_SIGNED_FORM_METADATA_DESIGN.md`).
- **C13 contract:** AC-C13-21 — imports use the same option validator hook (`FieldValueCodec.ValidateOption`); OPT-4G1-1…4 (C-222).
- **C-179 D9-4:** counts only over records the caller may discover; no counts of sensitive field values.
- **C-229:** Canadian English (`en-CA`) and Canadian French (`fr-CA`) for every new text; "Catalogue"/"Catalogues" in English interface
  text; technical identifiers keep CLAUDE.md's spelling (§7).
- **ADR-ARCH-001** (one feature owner per table, endpoint and page), **ADR-PB-006** (RFC 9457, ETag/`If-Match` 428/412, idempotency),
  **ADR-PB-007** (one request coordinator, independently refreshing cards), **ADR-PB-009** (latency targets), **ADR-PB-014** (WCAG 2.2 AA at
  320/768/1440 px and 200%/400% zoom).

## 1. Existing capability assessment (read-only, `main` `919b6394`)

### 1.1 What exists

| Capability | Where | State |
|---|---|---|
| Built-in reference catalogues | `RegionalCatalog` (`Application/Features/UserPreferences/RegionalCatalog.cs`, version `2026.11.1`) | **Code only.** 19 countries (CA, US, MX, 16 European), region as a string (`NorthAmerica`/`Europe`), 38 IANA zones with an inline country list, 10 languages, 6 date and 7 number presets; every sort order a code constant; global, never tenant data. Languages duplicated in `FormLanguages.All` and the frontend `SUPPORTED_LANGUAGES` |
| Catalogue read API | `GET /api/v1/catalog/{countries,time-zones,languages,date-formats,number-formats}` (`OrganizationEndpoints.cs:125-141`, feature owner `UserPreferences`) | Authenticated only; full global lists; `time-zones?organizationContext=true` orders by two tiers (organization country, then the rest) |
| Organization settings | `organization_settings` (C8 M3); `GET/PUT /api/v1/organization/settings` (`RegionalSettingsHandlers`) | Country, zone, language, date and number defaults; revision with `If-Match` (428/412); owner via the Authority's `manage_configuration`; a business-only write; audit `ORGANIZATION_SETTINGS_UPDATED`; **no `default_region_id`**; a missing row returns system defaults (CA, `America/Toronto`, `en`, `iso-24h`, `en-ca`) |
| User preferences | `user_preferences` (unsigned); `GET/PUT /api/v1/me/preferences` (`PreferenceHandlers`, business-only) | Four mode/value pairs; Explicit values validated against `RegionalCatalog` only; every PUT rewrites all four (so an unchanged Explicit value is re-validated); audit `USER_PREFERENCES_UPDATED` (modes only) |
| Client resolution | `resolveFormatting` (`packages/ui/src/formatting.ts`), `FormattingSync`, C14 `@enterpriseforms/i18n` | Explicit > BrowserDefault > organization > fallback per setting; organization-scoped cross-tab channel |
| Designer option deactivation (OPT-4G1) | `FieldValueCodec.ValidateOption` (`FormRecords/Values/FieldValueCodec.cs:308-322`); `CandidateBuilder.Carry` / `EnforceHeldUnavailableOptions` (lines 577-590, 733-749); `SharedFieldWriteBuilder.EnforceHeldUnavailableOptionsAsync` (204-246); `OptionUnavailableException` → `ORGANIZATION_OPTION_DISABLED` 422 with `unavailable_options` (field key, option id, reason) | **The one availability validator.** It knows only `FieldOption.IsActive` (designer deactivation). Held historical values are kept; the save is refused only when the held value is in the effective editable submission scope; references only for fields the caller may edit |
| Write paths through that validator | create (incl. related child), owner update (incl. repeating groups), contributor update, submit, restore (C6; restoring an inactive option is refused), import dry run, import execution (validated three times) | Consistent; options read from live (unsigned) `field_options` |
| Paths that copy rows verbatim | reopen/archive (`RecordLifecycleHandler`), document and upload-session writes (`CloneValue`), protection migration and reconciliation (`CreateStoredRow`) | No availability check — system operations that do not edit values |
| Shared option lists (C2) | `option_lists`, `option_list_items` (tenant-owned; edited by designers under `DesignForm`; EF mapping under `Infrastructure/Features/FormDesigner`); `FieldDefinition.OptionListId`; copy-on-bind into `field_options` with `OptionListItemId`; explicit `…/options/sync` | Stored values reference `FieldOptionId`; list changes reach fields only by explicit sync |
| Dependent dropdowns (C3) | `LayoutOptionFilter` in layout JSON; `FormRules.DependentOptionViolation`; contributor writes rely on eligibility rule R1 (every rule input readable, `SharedFieldWriteBuilder.cs:150-187`) | Layout-level, per form; not relational; design time checks key existence, not activity |
| Publish snapshot and comparison | `SnapshotLabels` (`LayoutOption` with `IsActive`); `FormLayoutComparison` aspects `OptionDeactivated`/`OptionReactivated`; publish-impact notice `OPTIONS_NO_LONGER_AVAILABLE` | Designer deactivation only. (D9-9a, translations in comparisons, was delivered by C14; D9-9b is C14b) |
| Renderer | `packages/form-renderer/src/options.ts` filters inactive options unless selected, labels "(no longer available)" from the snapshot's `IsActive`; `validation.ts` checks catalogue and snapshot | The client does not consume `unavailable_options` and cannot know an organization's availability |
| C14 localization | typed `en`/`fr` catalogues, code-keyed problems, §4F fallback chain, ten form languages, draft `optionTranslations` | Reused as is; no new framework |
| G21 | `docs/security/G21_SIGNED_FORM_METADATA_DESIGN.md` §4.3.3, §4.9–§4.10 | Design only, open. §4.10 binds C14b's catalogue part in principle: one Authority head per `(organization, catalogue type key)`, monotonic revision, canonical digest `organization-catalog/v1`, changed only by an OrganizationOwner-authorized prepare/commit/finalize command, verified on every lookup and every save path that validates availability; global facts verified by the signed build. The fresh-context AI review of G21 (2026-12-02; not independent) found its recovery and change protocol unsound as written (B1 recovery inferred from BusinessDb, B2 changes built from unverified rows, M1 no replayable bodies, M2 enforcement-mode source, M3 incident intake in the adversary's store, M7 opaque digests); C14b §3.7 adopts the corrected principles directly rather than G21 §4.3.3 as written |

**Reference seed data prepared after the inventory (lane L-REFDATA, branch `c14b/lane-refdata` `6e4fef43`; Development/Test; not yet
integrated; provenance in `src/backend/EnterpriseForms.Infrastructure/Features/Organizations/ReferenceData/PROVENANCE.md`).** Pinned sources:
IANA tzdb release `2026f` (`zone.tab`, `zone1970.tab`; tarball SHA-256 recorded) and Unicode CLDR `release-49` (subdivision, country,
language and exemplar-city names; Unicode License v3 attribution recorded), plus the official Government of Canada French names of the
provinces and territories, and `RegionalCatalog` `2026.11.1` for every existing key, code and sort order (transcribed unchanged). Result:
19 countries, 2 regions, **102 administrative divisions** (Canada 13, United States 57 — 50 states, DC, AS, GU, MP, PR, VI, UM — Mexico 32),
**321 time zones** (the full tzdb `zone1970.tab` set of canonical zones plus the `zone.tab` zones of the catalogue countries that
`zone1970.tab` merges away, such as `America/Atikokan`, `America/Blanc-Sablon`, `America/Creston` and `Europe/Busingen`; the 38 existing zones
keep their sort orders, appended zones follow from 100), **93 zone-to-country mappings** (restricted to catalogue countries; each row records
whether `zone.tab`, `zone1970.tab` or both list it), ten languages, 6 date and 7 number presets, 12 global affinities, and the §4F
top-level choice order (CA 1, EUROPE 2, MX 3, US 4). This supersedes the inventory's "38 IANA zones" for C14b: the catalogue is now the full
supported IANA set (§4E).

### 1.2 What does not exist

- No relational geography, language, time-zone or preset tables; no persisted sort orders (register #49: "order comes from a code catalog,
  not persisted DB sort"); no administrative subdivisions anywhere; no region entity or `DefaultRegionId`; no tzdb-derived zone↔country
  mapping (the inline list is hand-maintained); no French names for subdivisions.
- No organization availability policy for any catalogue, list or option; no `ListOptionDependencies`, `OptionGeographicAffinities`,
  `OrganizationListConfigurations`; no global lists.
- No §4F permission keys (`organization.settings.view/manage`, `organization.catalog.manage`, `organization.localization.manage`); no §4F/§4G
  audit events beyond `ORGANIZATION_SETTINGS_UPDATED`.
- No affinity resolver: only the two-tier time-zone code; the organization regional settings card (PG-043) re-sorts on the client by the
  draft country (a one-off React comparison that §4F forbids).
- No tenant policy check in preferences, organization settings, imports, exports or record writes. Export and import time-zone choices accept
  any IANA zone the operating system knows (`ExportDocuments.cs:139`, `ImportValueConverter.cs:31`).
- No availability status in record projections; the frontend does not consume `unavailable_options`; dependent filters do not check option
  activity at design time.
- Organization creation (Platform Console onboarding) does not ask for an explicit country (register #48).
- `option_lists`, `option_list_items`, `field_options`, `organization_settings` and `user_preferences` are unsigned; `field_options` is
  covered by the G21 design (open), the lists are not named there.

### 1.3 Three kinds of catalogue (kept distinct)

1. **Built-in reference catalogues (global facts):** regions, countries, administrative subdivisions, supported languages, IANA time zones and
   their geographic mappings, date and number format presets, global affinities. Global, identical for every organization, changed only by a
   release (migration). An organization never edits them; §4F: the owner may "not mutate canonical country codes or cross-tenant global
   catalogs".
2. **Organization availability policies and organization configuration (§4F/§4G):** per organization: enabled or disabled per catalogue
   entry, organization defaults, affinity overrides, organization-scoped dependency associations and list configurations. Administered by the
   OrganizationOwner only; they never modify a global row.
3. **Organization-defined custom catalogues:** tenant-owned reusable lists (§4F `ListDefinitions` with a `TenantId`; §4G "eligible
   organization-specific custom catalogs"; PG-045 "custom dependent-list maps"). **Supported by the binding requirements.** Their *content*
   (items, labels, order) is edited by Designers (C2); their *availability, defaults and dependencies* by the OrganizationOwner. Arbitrary new
   catalogue *types* (new kinds of reference data with their own schema) are **not** in scope. C2 shared option lists are tenant lists of this
   kind (OD-C14b-2).

Reuse first: the OPT-4G1 validator, `HeldUnavailable` scope rule and `unavailable_options` extension are extended, never duplicated; C2
lists are evolved, not paralleled; the C14 catalogue and code-keyed problem mechanism carries every new text; organization settings keep their
table and endpoints (their save becomes an Authority-anchored command, §3.7).

## 2. Invariants C14b must preserve

1. Stable identifiers: catalogue entry ids and keys, ISO 3166-1/3166-2 codes, IANA ids, BCP 47 tags, preset keys, `FieldOptionId`,
   `OptionKey` and existing routes are never renamed or reused; spelling never changes an identifier (C-229).
2. **The server never rewrites stored data:** policy changes, parent changes, list syncs, imports and restores never clear, remap, delete or
   re-sign a stored value; when a parent selection changes in an editor, the *client* clears an incompatible child and the server *refuses*
   an incompatible pair — it never clears one itself. Published `FormVersions` and their option snapshots stay immutable.
3. Disabling is not deleting: no physical delete of a referenced catalogue entry or policy history.
4. One availability validator (`FieldValueCodec.ValidateOption` and the OPT-4G1 held-value scope rule) for every user write path;
   system operations that do not edit values (reopen, archive, document writes, protection migration, reconciliation) keep copying rows
   without availability checks.
5. No hidden-field disclosure and no inference: refusals, availability statuses and counts name or count only what the caller may see; no
   count, label or existence of an unauthorized field, option, record or other organization leaks through a policy error, a picker response,
   a projection or an impact report (§4C, D9-4).
6. Tenant isolation: policies, defaults, affinities, dependencies and lists of one organization never affect or reveal another's.
7. Integrity (G21 §4.10 principles): Authority anchor, no business-only digests, fail closed, ids not text; global facts verified against
   the signed build.
8. Authorization unchanged: availability is not an access right; it never grants or widens access; OrganizationOwner gains no record,
   design or cross-tenant authority from catalogue management (OD-C14b-9 C: field-option policies only over forms on which the caller
   holds the Authority permission `design` or `create_record` through a direct user grant; a `create_record`-only caller sees only the
   current published version's options; no new read, §3.2).
9. Preferences: `BrowserDefault` is never silently replaced by organization values; an organization change never overwrites an Explicit
   choice; the stored mode is preserved when a browser value is disabled.
10. C14 behaviour: multilingual forms, the §4F fallback chain, code-keyed problems and stable identifiers unchanged; every new string has
    `en` and `fr` entries.

## 3. Design

### 3.1 Built-in reference catalogues become relational, seeded and build-verified (OD-C14b-1)

**Recommended (OD-C14b-1 A).** Global tables owned by feature `Organizations`, seeded by a migration from the reviewed `RegionalCatalog`
source data (which becomes the seed generator and test oracle, not a second runtime source):

| Table (snake_case) | Key columns (descriptive, multiword) | Notes |
|---|---|---|
| `geographic_regions` | `geographic_region_id`, `region_code` unique, `display_sort_order`, `top_level_choice_sort_order` (nullable), `is_region_active` | `NORTH_AMERICA`, `EUROPE`; Europe is a region, never a country |
| `countries` | `country_id`, `country_code` (ISO 3166-1 alpha-2) unique, `geographic_region_id`, `display_sort_order`, `top_level_choice_sort_order` (nullable), `is_country_active` | §4F top-level choices Canada, Europe (region), Mexico, United States in that order, **persisted** in `top_level_choice_sort_order` on both tables (CA 1, EUROPE 2, MX 3, US 4; null for every other row, m8): the top-level geography picker shows exactly the rows with a non-null value, ordered by it; European countries (null) appear only under Europe; `display_sort_order` (CA 1, US 2, MX 3, …) stays the order inside country lists. Seed field `top_level_choice_order` maps to this column |
| `administrative_divisions` | `administrative_division_id`, `country_id`, `division_code` (ISO 3166-2) unique per country, `division_type_name` (`Province`, `Territory`, `State`, `FederalDistrict`, `FederalEntity`, `OutlyingArea`), `display_sort_order`, `is_division_active` | 102 rows: all 13 Canadian provinces and territories (CA-AB, CA-BC, CA-MB, CA-NB, CA-NL, CA-NS, CA-NT, CA-NU, CA-ON, CA-PE, CA-QC, CA-SK, CA-YT), 57 US entries (50 states, DC, AS, GU, MP, PR, VI, UM), 32 Mexican entities (three-letter codes, `MX-CMX`); European countries without subdivisions initially (extendable) |
| `reference_catalog_names` | `reference_catalog_name_id`, typed entry reference (region, country, division, time zone), `language_code`, `localized_display_name` | Seeded `en` and `fr` names. Official proper names are **reference data, not translation** (m6): they are generated from pinned authoritative sources — Unicode CLDR `release-49` subdivision, country and exemplar-city names, and the official Government of Canada French names of the provinces and territories (for example British Columbia / Colombie-Britannique, Newfoundland and Labrador / Terre-Neuve-et-Labrador) — recorded in `PROVENANCE.md`; the C-233 AI linguistic review (CANADIAN_LANGUAGE_STANDARD.md §9; not human-certified) is a supplementary check of the generator's listed judgement calls only; other languages fall back by the §4F chain; country names may also come from `Intl.DisplayNames`, subdivision names never do |
| `supported_languages` | `supported_language_id`, `language_code` (BCP 47) unique, `native_language_name`, `display_sort_order`, `is_interface_language`, `is_language_active` | The ten; `en` and `fr` interface languages; `FormLanguages.All` and the frontend list become generated from the same seed source |
| `time_zone_catalog` | `time_zone_catalog_id`, `iana_time_zone_id` unique, `time_zone_sort_order`, `is_time_zone_active` | 321 zones: the full tzdb `2026f` `zone1970.tab` set plus the `zone.tab` zones of catalogue countries merged away by `zone1970.tab` (§1.1); the 38 existing zones keep their sort orders. Display name, offset and abbreviation computed for a reference instant at read time, never stored as identity |
| `time_zone_geographic_mappings` | `time_zone_geographic_mapping_id`, `time_zone_catalog_id`, `country_id` or `geographic_region_id` (exactly one), `mapping_source_name` (`zone.tab`, `zone1970.tab`, `zone.tab+zone1970.tab`), `mapping_sort_order` | 93 rows generated from the tzdb `2026f` country lists, restricted to catalogue countries; a zone may map to several countries; no inference from `America/*` prefixes. **Only mappings whose source includes `zone.tab` (each country's own zones) create context affinity (m9)**; `zone1970.tab`-only multi-country mappings (for example `America/Phoenix` → CA through Creston, `Europe/Berlin` → DK/NO/SE) are stored as facts but never place a zone in a country's tier, so `America/Panama`, `America/Phoenix` and `America/Puerto_Rico` are not in the Canadian tier |
| `date_format_presets`, `number_format_presets` | `…_preset_id`, `…_preset_key` unique, `intl_locale_tag`, `preset_format_options_json`, `display_sort_order`, `is_preset_active` | Existing keys preserved |
| `option_geographic_affinities` (§4F) | `option_geographic_affinity_id`, typed entry reference (§3.2 types), `country_id` or `geographic_region_id`, `affinity_priority`, nullable `tenant_id` | Global rows (`tenant_id` null, seeded; for example `en-ca`/`fr-ca` number presets → Canada) and §4F "optional tenant-scoped override" rows (organization-administered, §3.2) |

- **Integrity — every consumer uses the verified snapshot.** The seed generator computes a canonical digest per table
  (`reference-catalog/v1`, G21 encoding rules: typed ids, codes, flags and sort orders; names in a separate digest over
  `reference_catalog_names`); the digests are compiled into the release. The server loads the global tables once into an immutable
  in-memory snapshot, recomputes the digests and compares them with the compiled ones; a mismatch fails closed for catalogue reads and every
  path that validates against them (`CATALOG_INTEGRITY_UNVERIFIED`, 503) and emits a nonsensitive security event. **No decision ever reads
  the live reference tables** (no SQL join against them for validation, ordering or availability): foreign keys exist only for referential
  integrity of stored identifiers; every lookup, ordering and validation uses the verified snapshot. A row changed by a hostile BusinessDb
  after load is therefore never served, and is detected at the next load. The reference digests also cover the **global lists** (§3.3:
  `option_lists`/`option_list_items` rows with null `tenant_id`) and the **global** `list_option_dependencies` and
  `option_geographic_affinities` rows (null `tenant_id`) (m12); copy-on-bind from a global list reads the verified snapshot, never the live
  rows.
- **G21 amendment (recorded for PRD-7):** G21 §4.10 places global facts "compiled into the code … verified by the signed build"; OD-C14b-1 A
  moves them into the database while keeping the trust anchor in the signed build (compiled digests). The G21 document receives a §4.10 note
  in the implementation PR; the independent review (PRD-7) covers it.
- **Existing references stay valid:** `organization_settings.default_country_code`, preset keys and zone ids keep their natural-key columns;
  natural-key FKs to the reference tables are added (non-breaking); `default_region_id` is added (nullable; §4F "if the user really wants
  Europe as the selected organization geography", with a concrete country still required for country-specific rules).
- **Alternative B (non-compliant):** keep the code catalogue and add only policy tables. It fails register #49 and §4F (database-defined
  `DisplaySortOrder`, "extendable by migration/administration") and forces subdivisions into code. Listed for completeness, like OD-3 C.

### 3.2 Organization availability policies (§4G) with typed references

- `organization_catalog_option_policies` (CLAUDE.md's `OrganizationCatalogOptionPolicies`): `organization_catalog_option_policy_id` UUID v7,
  `tenant_id`, `catalog_type_key`, one typed FK column per catalogue type (`geographic_region_id`, `country_id`,
  `administrative_division_id`, `time_zone_catalog_id`, `supported_language_id`, `date_format_preset_id`, `number_format_preset_id`,
  `option_list_item_id`, `field_option_id`) with a CHECK that exactly the column matching `catalog_type_key` is set, `is_option_enabled`,
  `policy_reason_text`, `policy_modified_on`, `policy_modified_by_user_id`, `policy_revision`. Unique per `(tenant_id, catalog_type_key,
  <typed id>)` via partial unique indexes — §4G's "typed policy FKs": no polymorphic GUID can point at a nonexistent entry.
- **Absent row = enabled if globally active**; no allowlist mode. The migration creates no rows, so every existing organization starts with
  everything enabled.
- **Catalogue types (closed set, `catalog_type_key`):** `REGION`, `COUNTRY`, `ADMINISTRATIVE_DIVISION`, `TIME_ZONE`, `LANGUAGE`,
  `DATE_FORMAT`, `NUMBER_FORMAT`, `LIST_OPTION` (items of global and organization lists, §3.3), `FIELD_OPTION` (field-bound dropdown options;
  §4G names them; management per OD-C14b-9 C, below). A disabled `REGION` disappears from region pickers and cannot be an organization's
  default region; its countries keep their own policies (disabling a region does not cascade).
- **`FIELD_OPTION` policy overlay (OD-C14b-9 C, owner boundary of 2026-12-02 §5).** A `FIELD_OPTION` row is an organization policy
  *overlay*, never an edit of the form definition, a draft or a published version: (a) it may be created, changed or listed only for forms
  the caller may **already read** under existing form grants. "May read" is defined precisely (M1, M2): the caller holds the Authority
  permission `design` **or** `create_record` on the form (the Authority has no separate form read permission) **through a direct user grant**
  — team-derived grants do not count, exactly as C12 exporters and C13 importers are users-only — evaluated **by the Authority** at its
  current authorization revision on list, prepare and commit (never from BusinessDb grant rows). A caller holding only `create_record`
  sees, and may restrict, only the options present in the form's **current published version snapshot** (labels from that snapshot);
  options that exist only in a draft or are not yet published (designers create live `field_options` rows before publication) are visible
  only with `design`. The read condition applies to **every form whose rows the candidate changes relative to the Authority's committed
  `FIELD_OPTION` body** (the Authority derives that set because it holds the bodies; unchanged restrictions on other forms, including
  orphans, never block a change), and for a `create_record`-only caller **the Authority** checks the changed option ids against its
  registered `PublishedFieldEntry` option snapshot of the form's current published version (re-review m-1). Forms the caller cannot read
  are neither listed nor counted — except the organization's own policy-row count of the orphan bullet below (M3) — and a request naming
  one is refused exactly like a nonexistent id (same status, code and timing class; no existence signal); (b) it requires
  `manage_organization_catalog` on
  the organization, checked by the Authority; (c) it can only **narrow**: effective availability = designer-active AND organization-enabled,
  so an overlay can never re-enable an option the designer deactivated (enabling such an option only removes the organization's own
  restriction; the designer's deactivation still applies); (d) published snapshots, `FieldOptionId`s, option keys and record values are
  never touched; (e) audited, `If-Match`/head-revision protected and Authority-headed (`FIELD_OPTION` head, §3.7) with the same recovery
  semantics as every other type; (f) it grants no form-design authority and no access to protected form metadata beyond what the existing
  read grant already shows. Options of forms the owner cannot read remain controlled by designers or through the lists they are bound to.
- **Residual of the read condition (M2, stated):** an OrganizationOwner's pre-existing power to manage team membership (the Authority
  schema records that "an Organization Owner can change team membership") is unchanged and **not widened** by C14b; because only direct
  user grants satisfy the overlay condition, joining a team that holds `form_user` or `designer` does not let an owner manage that form's
  options.
- **Orphaned restrictions (M3).** A `FIELD_OPTION` restriction stays effective when no current OrganizationOwner satisfies the read
  condition for its form (for example the restricting owner lost the grant or left): narrowing is fail-safe and is never silently lifted.
  PG-044 shows each owner the **number of the organization's own `FIELD_OPTION` policy rows on forms the caller cannot read** — a count of
  the organization's policy rows only; no form names, ids, option labels or record data — with guidance that lifting them requires read
  access obtained through normal governance (a direct `design` or `create_record` grant from the form's designers). Every change, including
  the eventual lift, is audited.
- **Organization defaults:** in `organization_settings` (country, region, zone, language, date, number) and in
  `organization_list_configurations` (`organization_list_configuration_id`, `tenant_id`, `option_list_id`, `default_option_list_item_id`,
  `is_list_enabled`, `list_configuration_revision`). `is_list_enabled = false` hides a list from list pickers and **new bindings** — a
  designer binding a field to a disabled list is refused (`LIST_DISABLED_BY_ORGANIZATION`, m11) — but never erases per-option policies;
  fields already bound keep their options, whose availability stays governed by the per-item `LIST_OPTION` policies ("list item available"
  means globally active AND not disabled by a `LIST_OPTION` policy).
- **Effective availability** of an entry for an organization = globally active AND not disabled by the organization AND (for a field option)
  not deactivated by the designer AND (for a list-bound field option) its list item available AND parent-compatible where a dependency
  applies. Designer deactivation, organization disabling and parent incompatibility stay distinguishable for labels and audit, but share the
  one validator and the one error code `ORGANIZATION_OPTION_DISABLED`. **`unavailable_options[].reason` stays literally
  `ORGANIZATION_OPTION_DISABLED`** (§4G; today's value, `BusinessProblemHandler`); a **new** field `cause` carries `DISABLED_BY_ORGANIZATION`,
  `DESIGNER_DEACTIVATED` or `INCOMPATIBLE_WITH_PARENT` (m2; `UnavailableOptionReference` gains it, and `CandidateBuilder.Carry` classifies held
  values by effective availability, not `IsActive`).
- **Mandatory non-empty catalogues:** at least one enabled country, time zone, date preset and number preset; `en` always enabled as the
  translation fallback (§4G "ideally require English enabled"); a policy batch that would leave a mandatory catalogue empty, or disable a
  configured organization default without replacing it in the same command, is refused (`CATALOG_WOULD_BE_EMPTY`,
  `ORGANIZATION_DEFAULT_DISABLED`).
- **Required fields keep an available option (M10).** A `FIELD_OPTION` or `LIST_OPTION` policy batch that would leave a required field of the
  **current published version of any form in the organization** with no available option is refused (`REQUIRED_FIELD_WOULD_HAVE_NO_OPTION`).
  The refusal names the field (and form) only if the caller may read the form under the §3.2 (a) condition; otherwise it states only "a form
  you cannot read" — no ids, counts or labels. This one-bit disclosure (some unreadable form has a required field fed by the batch's options)
  is an **accepted minimal disclosure**, recorded here and in §4.

### 3.3 Organization lists: C2 option lists become the §4F list catalogue (OD-C14b-2)

**Recommended (OD-C14b-2 A).** The tenant-owned C2 `option_lists`/`option_list_items` are §4F's tenant `ListDefinitions`/`ListOptions`
(documented name mapping in the schema record; the physical tables keep their names, identities and EF owner `FormDesigner` — no data copy,
no second list store). C14b adds:
- **global lists** generated from reference catalogues (for example "Countries", "Canadian provinces and territories", "US states") with
  `list_scope_name` `Global`, null `tenant_id` and items referencing the geographic entity (`country_id`/`administrative_division_id`); seeded
  and build-verified like §3.1; organizations cannot edit them, only set availability, defaults and dependency associations;
- `list_option_dependencies` (`list_option_dependency_id`, `parent_option_list_item_id`, `child_option_list_item_id`, nullable `tenant_id`
  for organization-scoped associations, `dependency_sort_order`, `dependency_revision`): parent and child in different lists of the same
  scope; cycles, cross-tenant links and self references refused; global dependencies (country → subdivisions) seeded, organization-scoped
  dependencies managed in PG-045 (including "reorder options" as `dependency_sort_order`);
- §4F `FieldListBindings` is the existing `field_definitions.option_list_id` plus the per-option `option_list_item_id` link (documented as the
  §4F binding; the persisted record value stays `FieldOptionId`).
- **Global rows (m12):** global `option_lists`, `option_list_items` and `list_option_dependencies` rows (null `tenant_id`) are covered by the
  build-compiled reference digest (§3.1), use `NULLS NOT DISTINCT` uniqueness so a null tenant cannot duplicate a global key, and are listed
  for PRD-5 with an RLS read policy that admits them to every organization while organization rows stay tenant-scoped.
- **Removal is a lifecycle change, not a runtime delete (m12):** removing an organization dependency in PG-045, or any other headed row,
  produces a new committed candidate set without that row (§3.7); the superseded row is retained as non-current. The runtime identity may
  physically DELETE only the staged candidate rows of an **abandoned** command, and only through that command's handler; WP-A chooses either
  that path or tombstoning those rows with a descriptive multiword state column, and documents the choice.
- **Alternative B:** new `list_definitions`/`list_options` tables beside C2 lists — two list systems, migration of existing bindings,
  duplicated designer UI (CLAUDE.md §4F: "not silent duplication"). Not recommended.

### 3.4 Catalogue-bound form fields, defaults and dependent selectors in forms (OD-C14b-3)

**Recommended (OD-C14b-3 A, copy-on-bind).** A designer binds an Option field to a global or organization list exactly as C2 binds shared
lists: options are copied into `field_options` with their `option_list_item_id`; the record stores `FieldOptionId`; the published snapshot
freezes labels and order. For global lists the bind also copies the seeded `fr` (and other available) names into the draft
`optionTranslations` (C14), where the designer may edit them like any translation; organization list labels are copied as stored. At write
time the validator resolves each `field_option` through its list link to the list item's organization availability and the relational
dependency, in addition to the existing layout `LayoutOptionFilter`. Sync stays explicit and audited; a newly seeded subdivision reaches a
field only through sync.
- **Dependent selection:** the child field declares its parent field (layout v3 `optionDependency: { parentFieldDefinitionId }`, additive,
  validated at publish: parent bound to the parent list, child bound to a list with dependencies from it). The server derives the allowed
  child options from `list_option_dependencies` (global plus the organization's own, minus disabled ones) and the parent's stored option's list
  item; conditional rules unchanged. **Placement (m10):** the parent and child must be in the same group occurrence (both top level, or both
  in the same repeating group), or the child must be in a descendant occurrence of the parent's group (for example a top-level Country with a
  Province inside a repeating Address group, resolved through the child occurrence's ancestor chain); every other placement (parent inside a
  repeating group with the child outside it or in a sibling group) is refused at publish. A historical incompatible pair (stored before
  a mapping was disabled) is preserved, labelled and blocks only a save that keeps it in the effective editable scope.
- **Contributor writes:** `SharedFieldEligibility.Closure` includes the `optionDependency` parent exactly like a `LayoutOptionFilter` parent
  (rule R1): a contributor may edit a dependent field only if the parent is readable to them, so `DEPENDENT_OPTION_INVALID` never reveals a
  parent value the contributor cannot see. Negative test required (AC-C14b-18).
- **Default for new records (§4F precedence):** "existing saved record value > explicit user selection > applicable organization default
  (when in filtered options) > form-specific validated default > empty". For a list-bound field without a saved value, the renderer preselects
  the organization's list default (`organization_list_configurations.default_option_list_item_id`, mapped to the field's copied option) when
  it is available and compatible with the parent, else the form default; the server validates whatever is submitted like any value (a
  preselection is not stored until saved).
- **Alternative B:** a new "catalogue reference" storage type storing catalogue ids directly — new typed value table, encryption, search,
  export, import and Merkle leaf kinds (manifest v2+). **Alternative C (non-compliant):** no catalogue-bound fields — leaves §4F "Country
  Canada -> Canadian provinces and territories" dependent selectors unmet.

### 3.5 Contextual ordering resolver

One server resolver for every picker (regions, countries, subdivisions, zones, languages, presets, lists): filter **globally active AND
organization-enabled AND authorized AND parent-compatible**, then order by `(context_priority, database_sort_order, stable_option_key)`.
`context_priority` tiers: 0 = affinity to the organization's country (`organization_settings.default_country_code`), 1 = affinity to the
organization's region, 2 = everything else; affinities come from `option_geographic_affinities` (global plus the organization's overrides) and
the `zone.tab`-sourced rows of `time_zone_geographic_mappings` only (§3.1, m9), never from display text, IP address, browser location or
`America/*` prefixes. The top-level geography picker (Canada, Europe, Mexico, United States) orders by the persisted
`top_level_choice_sort_order` (m8). Lists without geographic
affinity keep database sort order. Each zone appears once. The organization default is preselected but never moved above its tier. Responses
(`effectiveOptions`): `id`, `key`, localized label, `databaseSortOrder`, `contextPriority`, `contextReason` (`ORGANIZATION_COUNTRY`,
`ORGANIZATION_REGION`, `OTHER`), `effectiveSortOrder` (the position in this response's order, §4F), `isDefault`, plus `policyRevision` and
`catalogVersion`. Paging (cursor, PB-06) preserves this order and exposes every authorized option. The client never re-sorts; the PG-043
card's local re-sort is removed.

### 3.6 Enforcement on every write path (§11.2 of the assignment)

| Path | C14b behaviour |
|---|---|
| Record creation (incl. related child records) | `CreateRow` → `ValidateOption` with the effective availability (§3.2): a disabled option is refused (`ORGANIZATION_OPTION_DISABLED`, reason `DISABLED_BY_ORGANIZATION`); dependent selections validated against the relational dependency |
| Record update (owner), repeating groups | OPT-4G1 unchanged in structure: held values carried; the save is refused while an actively validated, held, disabled value remains in the effective editable submission scope, **even when only another field changed**; values outside that scope never block |
| Contributor (shared) writes | `SharedFieldWriteBuilder` same rule, limited to the caller's editable shared fields; dependency parents in the eligibility closure (§3.4) |
| Submit | as update (held values in scope block) |
| Restore (C6) | restoring a disabled option is a change and is refused; restore of other values carries held values as today |
| Imports (C13) | dry run and execution use the same validator (AC-C13-21); invalid parent/child combinations are row issues (`DEPENDENT_OPTION_INVALID`); the import interpretation time zone must be an enabled zone — **the import API refuses a disabled zone server-side** (m5; `ImportValueConverter` accepts any operating-system zone today), not only the picker; a policy change between dry run and execution is caught by the execution revalidation and the Authority commit fence (§3.7; fence set includes `TIME_ZONE` for import execution) |
| Form publication | default options must be effectively available (`DEFAULT_OPTION_INACTIVE` with reason); a required field whose every option is unavailable is refused (`REQUIRED_WITHOUT_ACTIVE_OPTION`); `optionDependency` placements other than those of §3.4 refused (m10); publish impact and comparison report organization-disabled options (D9-9b, §3.9); the snapshot freezes labels, never policy |
| Designer list binding and sync | binding a field to a list whose `is_list_enabled = false` is refused (`LIST_DISABLED_BY_ORGANIZATION`, m11); existing bindings and explicit syncs unaffected by list enablement (§3.2) |
| Form translations and source language (designer, M9) | adding or editing a translation in an organization-disabled language is refused (`LANGUAGE_DISABLED_BY_ORGANIZATION`) on every API (`PUT …/name-translations`, draft `optionTranslations` and other translation saves); existing translations in that language are **retained unchanged**, shown read-only in PG-036 and never block a draft save; a form's source language cannot be **set** to a disabled language, but a form whose source language is already disabled keeps it and may still be published; publication never drops retained translations |
| Preferences (`/me/preferences`) | Explicit values must be enabled; because every PUT rewrites all four values, a still-held disabled Explicit value blocks the save until replaced (§4G "even when the user changed only another field"), with a per-setting field path; switching a setting away from Explicit is always allowed; `BrowserDefault` stored unchanged. Reads return each stored Explicit value with its `availabilityStatus`; a disabled one is shown as "Disabled by organization" with an instruction, and formatting uses the organization default meanwhile (the stored value is not changed) |
| Organization settings (PG-043) | defaults must be enabled and parent-consistent (region contains country); the save is an Authority-anchored command on the `ORGANIZATION_DEFAULTS` head that carries the expected revisions of **every head it validated against** (the defaults head plus the `REGION`, `COUNTRY`, `TIME_ZONE`, `LANGUAGE`, `DATE_FORMAT` and `NUMBER_FORMAT` heads of the defaults it sets; multi-head CAS, M6, §3.7); an optional reason is carried and audited (m11); changing the country re-resolves tiers |
| Policy, default, dependency and affinity changes (PG-044/045) | Authority-anchored batch commands, atomic, multi-head revision-checked (every validated head, M6), audited; never touch stored values. Bulk-update payload (m11): a list of `{catalogTypeKey, entryId, isOptionEnabled}`, a reason, the expected head revisions and an idempotency key; a batch that disables a default carries the replacement default in the same command; `FIELD_OPTION`/`LIST_OPTION` batches checked against required published fields (M10, §3.2) |
| System operations | reopen, archive, document and upload writes, protection migration, reconciliation: copy rows verbatim, no availability check (they do not edit values); a future background *edit* that sets values would use the validator with origin `System` and the same rule |
| Exports | values exported raw with ids and keys; the export time-zone picker offers enabled zones only and **the export API refuses a disabled zone server-side** (m5; `ExportDocuments` accepts any operating-system zone today); existing jobs unaffected |
| Search builder | per OD-C14b-5 |

**Business-only checks and pending heads (re-review m-2).** Five paths validate availability without ending in an Authority command that
carries a fence: preference saves, designer translation and source-language saves, designer list binding, publication default and required
checks, and export-zone checks. Each reads the heads it validates against (with their state, §3.7.3) and **refuses with
`CATALOG_POLICY_PENDING` (409, retryable) while any of those heads is `Committed` but not `Finalized`**. The residual race is stated for
**all five paths**, not only preferences (§11 #55): a policy change committed in the instant between the check and the business commit is
not fenced, after which the saved value or configuration simply holds a now-disabled value (shown as such and blocking the next validating
save; publication's own default and required checks run again at the next publication).

**Availability in projections (§4G "explicit disabled/invalid status").** The authorized view and edit projections carry, for every stored
option value of a field inside the caller's projection, `availabilityStatus` (`Available`, `DisabledByOrganization`, `DeactivatedByDesigner`,
`IncompatibleWithParent`) — nothing for fields outside the projection. **`IncompatibleWithParent` is emitted only when the
`optionDependency` parent field is also inside the caller's projection (M4)**; otherwise no incompatibility status is emitted and the value
carries only its other status, if any, so a status never reveals a hidden parent value. Save refusals stay limited to the editable scope, and
the eligibility closure (§3.4) guarantees that the parent of an editable dependent field is readable. The renderer uses the status (not the
snapshot alone) for the marker and the instruction, and maps `unavailable_options` refusals (with their `cause`, §3.2) to field errors.
Refusals list only fields in the caller's editable scope (as today); the policy revision in errors is the caller's own organization's.

**Reads when a head cannot be verified (m3).** A record read still returns the stored values (never rewritten); for the affected catalogue
type the projection omits availability statuses and carries `catalogIntegrityUnverified: true` for that type (never `Available`); saves that
need that type fail closed (`CATALOG_INTEGRITY_UNVERIFIED`, §3.7).

### 3.7 Integrity, concurrency and recovery (G21 §4.10 for organizations; corrected protocol)

This section follows the authority-first protocol of `trust_authority/CROSS_SYSTEM_CONSISTENCY_PROTOCOL.md`, the C-188…C-191 lessons (a
pending change is never superseded; uncertainty fails closed) and the principles of the fresh-context AI review of G21 of 2026-12-02 (B1
recovery from the Authority only, B2 verify before change, M1 journaled bodies, M2 enforcement state from the Authority, M3 independent
incident intake, M7 Authority-computed digests). It is consistent with the corrected G21 §4.3.3 (2026-12-02; the earlier
BusinessDb-inferred recovery and the original G21-OD-03 recommendation were withdrawn there). Designer list content is covered by G21's
option-list heads (G21 §4.12), not by these heads.

**One vocabulary (re-review X-1; the same table is in G21 §4.10).** This document uses the Authority-side states below; G21's names for the
same points are mapped explicitly, never assumed identical.

| C14b (this document) | Meaning | G21 equivalent |
|---|---|---|
| `Prepared` | body journaled at the Authority; head not advanced; staged rows invisible | `Prepared` (§4.3.3 step 2) |
| `Committed` | the Authority CAS advanced the head — **the only commit point** | `Registered` (change state recorded at the commit, G21 §4.3.3 step 4; head `Committed`) |
| `Finalized` | the business switched its rows, wrote the finalize marker, and the Authority confirmed the marker (replaces this document's earlier "resolve"/`Registered`) | "finalized" (G21 §4.3.3 step 5; marker `form_metadata_finalized_operation_id`; G21 records no Authority-side state for it) |
| `Abandoned` | prepare expired or abandoned on the Authority side **before** commit | `Abandoned` |
| `RecoveryBlocked` | committed, but neither the staged candidate nor the current rows verify against the committed digest | `RecoveryBlocked` (§4.3.5) |
| Provenance `Command` | head registered by an authorized typed command (onboarding, owner command, empty-set bootstrap) | `Command` (G21 §4.3.6; formerly named `Registered` there) |
| Provenance `Attested` | baseline accepted through the G21 §6 evidence comparison with two distinct approvers with step-up | `Attested` (G21 §6) |
| Provenance `TrustOnFirstUse` | baseline taken from BusinessDb without evidence comparison; **Development/Test only**, recorded per environment (§3.7.6) | not used (G21 Development/Test republishes instead, provenance `Command`) |

**Deliberate pending-read divergence (X-1, recorded in both documents).** During `Prepared`, and during `Committed` before the business
switch, catalogue reads serve the last finalized state: candidate rows are invisible, the previous digest still verifies them, and writes
are fenced (§3.7.3), so the reads are safe and **organization-wide catalogue availability is preserved**. G21 instead fails closed for form
metadata during its pending window (`FORM_METADATA_PENDING`, G21-OD-02), which is form-scoped and retryable. Both are fail-closed for
writes, and neither ever undoes a committed operation. Recovery differs only before the commit point: C14b recovery always abandons an
uncommitted operation, whereas G21 recovery may commit an unexpired `Prepared` change whose staged candidate is complete (G21 §4.3.3, m-5);
both outcomes precede the commit point and the commit rechecks permission.

#### 3.7.1 Heads and what they cover (M5)

Heads cover **only OrganizationOwner-administered rows**. One Authority head per `(organization, head key)`; the head keys form a closed set:

| Head key | Covers (organization rows only) | Permission checked by the Authority (§3.8) |
|---|---|---|
| `REGION`, `COUNTRY`, `ADMINISTRATIVE_DIVISION`, `TIME_ZONE`, `DATE_FORMAT`, `NUMBER_FORMAT`, `LIST_OPTION` | `organization_catalog_option_policies` rows of that `catalog_type_key` | `manage_organization_catalog` |
| `LANGUAGE` | `LANGUAGE` policy rows (interface and form languages) | `manage_organization_localization` |
| `FIELD_OPTION` | `FIELD_OPTION` overlay rows; **one organization-wide head** (m4) | `manage_organization_catalog` plus the §3.2 (a) read condition for every form whose rows the candidate changes relative to the Authority's committed body, and for `create_record`-only callers the published-snapshot limit, both enforced by the Authority (re-review m-1) |
| `ORGANIZATION_DEFAULTS` | `organization_settings` defaults (country, region, zone, language, date, number) and `organization_list_configurations` (default item, `is_list_enabled`) | `manage_organization_settings`; the default language `manage_organization_localization`; list configurations `manage_organization_catalog` |
| `LIST_DEPENDENCY` | organization-scoped `list_option_dependencies` rows (tenant rows) | `manage_organization_catalog` |
| `OPTION_AFFINITY` | organization affinity overrides in `option_geographic_affinities` (tenant rows) | `manage_organization_catalog` |

- Each head has a monotonic revision, the canonical digest `organization-catalog/v1` (G21 encoding: typed ids, enabled flags, default ids,
  dependency, affinity and list-configuration rows; never display text) **computed by the Authority** from the canonical body journaled
  with the command (G21 review M7; the business never supplies a digest the Authority trusts), the finalized and committed revisions with
  their digests and the committed operation id (§3.7.2) and a provenance (`Command`, `Attested` or `TrustOnFirstUse`; vocabulary table
  above).
- **Not in these heads:** global facts (build-compiled digests, §3.1) and **designer-edited list content** (C2 items, labels, order), which
  changes under `DesignForm` without an owner command and is designed as G21 option-list heads (G21 §4.12); unimplemented; residual until
  G21 is implemented (stated in §4; re-review X-1).

#### 3.7.2 Commands, order and state machine (M6, M7)

Every change to a headed row is an Authority command, idempotent by operation id and canonical request digest; one command may move several
heads atomically (for example disabling a default and replacing it). The order is fixed:

1. **Verify before change.** The command handler reads the Authority heads it will move or validate against, loads the current finalized
   rows and verifies them against the finalized digests (a head that is `Committed` but not `Finalized` refuses the command with
   `CATALOG_POLICY_PENDING`, below). A mismatch refuses the command (`CATALOG_INTEGRITY_UNVERIFIED`) and raises an
   incident (§3.7.5). The candidate is built only from verified rows plus the validated request, so a legitimate edit can never re-anchor
   earlier tampering (G21 review B2).
2. **Prepare.** The business sends, for every head it moves, the canonical candidate body, and the expected revision of **every head it
   validated against**, moved or not (multi-head CAS, M6; for example a policy batch carries its type head and `ORGANIZATION_DEFAULTS`; a
   settings save carries `ORGANIZATION_DEFAULTS` and the type heads of each default it sets), with operation id, idempotency key and reason.
   The Authority checks the permission of each moved head, the `FIELD_OPTION` read condition (for every form whose rows the candidate
   changes relative to its committed body, with the published-snapshot limit for `create_record`-only callers, m-1), the single-pending rule
   and the cross-head invariant that no organization default references an entry disabled by **the resulting bodies together with the
   Authority's current bodies of every validated, unmoved head** (re-review m-4); it computes the digests and journals the bodies. The
   business stages the candidate rows keyed by operation id, **invisible to every read**. The remaining validations are business-side:
   existence in the verified reference snapshot and non-empty mandatory catalogues against verified data; the M10 check
   (`REQUIRED_FIELD_WOULD_HAVE_NO_OPTION`) runs against published versions that are **unverified until G21-TA is implemented**, so until
   then a hostile BusinessDb administrator can only cause a wrong or missed M10 refusal — an availability effect, not an integrity effect
   (residual, §4; m-4).
3. **Authority commit — the only commit point.** The Authority re-checks, at its current authorization revision, the permission of each
   moved head and the `FIELD_OPTION` read condition (a grant revoked between prepare and commit refuses the commit, m-1), then CAS on all
   expected revisions; the heads advance to the Authority-computed digests and record the committed operation id; the bodies are durably
   journaled (G14 item 2).
4. **Business switch.** The business verifies its staged candidate rows against the Authority's committed digest and, in one transaction,
   makes them current (the previous rows become non-current, §3.3) and writes, for each moved head, the untrusted **finalize marker**
   `catalog_finalized_operation_id` = the committed operation id (re-review CM-1; G21's `form_metadata_finalized_operation_id` pattern). A
   mismatch or missing candidate row → `RecoveryBlocked`.
5. **Finalize.** The business reports the switch; the Authority confirms that the marker names its committed operation id and marks the
   operation `Finalized`; the finalized revision and digest become the committed ones.

| State | Meaning | Lookups and reads | Record and import commit fence | New command on the same head |
|---|---|---|---|---|
| `Prepared` | body journaled, head not advanced | last finalized state, verified against the finalized digest; staged rows invisible | accepted when the validated revision equals the committed revision | refused, `CATALOG_POLICY_PENDING` (409, retryable) |
| `Committed` | head advanced; business not yet finalized | the Authority returns the committed and the previous (finalized) digest with the committed operation id; a reader verifies against the **committed** digest when the finalize marker equals the committed operation id (rows already switched: the new state), and against the **previous** digest otherwise (the last finalized state); exactly one digest is chosen by the marker, never both silently, and a mismatch against the chosen digest fails closed (CM-1). A forged or cleared marker only produces a mismatch | a commit validated against the previous (older) revision is refused, `CATALOG_POLICY_PENDING` (retryable after finalize); business-only checks refuse with `CATALOG_POLICY_PENDING` (§3.6, m-2) | refused, `CATALOG_POLICY_PENDING` |
| `Finalized` | switched, marker confirmed by the Authority | the new state, verified against the committed digest | normal | allowed |
| `Abandoned` | prepare expired or abandoned **on the Authority side before commit** (never after a commit) | unchanged | normal | allowed once the handler has removed the staged rows (§3.3) |
| `RecoveryBlocked` | committed, but neither the staged candidate nor the current (switched) rows verify against the committed digest | the affected type fails closed (`CATALOG_INTEGRITY_UNVERIFIED`; record reads per §3.6 m3) | refused | refused until reconciled (§3.7.4) |

- **At most one pending (`Prepared` or `Committed`) command per head.** A new command touching a head with a pending command is refused; it
  never supersedes it (C-191).
- A pending command has a bounded age (configured, alerted). Past it, recovery drives it to an outcome: a `Prepared` command expires to
  `Abandoned` on the Authority side; a `Committed` command can only finalize or become `RecoveryBlocked` — a committed change is never
  undone (§4N); a correction is a new command.

#### 3.7.3 Verification, enforcement state and the commit fence

- **Verification:** every catalogue lookup and every validating save loads the organization's current headed rows, recomputes the digest
  and compares it with the digest the Authority's head read designates — the finalized digest, or while a head is `Committed` the digest
  chosen by the finalize marker (§3.7.2 state table, CM-1) (one batched head read per request; the per-request cache is keyed by head
  revision, never a bare "valid" flag). Mismatch, unknown head, absent head after bootstrap or Authority unavailable → fail closed **for the
  affected catalogue type** (lookups of that type and saves that validate against it; other types and unrelated saves continue) with
  `CATALOG_INTEGRITY_UNVERIFIED` (503) and an incident; record reads per §3.6 (m3); no silent repair. Budget (PB-09): one extra batched
  Authority round trip per request that validates availability, within the p95 targets (record write < 2 s, dashboard card < 2 s); measured in
  C14b verification.
- **Enforcement state from the Authority (G21 review M2):** C14b has no `Off` or `ReportOnly` mode. The only organization-level state —
  whether the organization's heads are bootstrapped (§3.7.6) — is returned by the Authority with the head read and never read from
  BusinessDb; an unknown state fails closed.
- **Commit fence (OD-C14b-4 A, M5):** the record content commit and the import execution commit — the two writes that already end in an
  Authority command — carry the revisions of the heads consulted by validation. **Fence set:** `FIELD_OPTION` and `LIST_OPTION` (always, when
  any option field is validated), `LIST_DEPENDENCY` (when a dependent field is validated), `ORGANIZATION_DEFAULTS` (when list enablement is
  consulted), plus `TIME_ZONE` for import execution (the interpretation zone). `OPTION_AFFINITY` affects ordering only and is never fenced.
  The Authority refuses the commit if a fenced head advanced (`CATALOG_POLICY_CHANGED`, 409, retryable after revalidation) or is `Committed`
  but not `Finalized` and the commit was validated against the previous revision (`CATALOG_POLICY_PENDING`).
- **Organization-wide `FIELD_OPTION` head (m4, accepted and recorded):** a `FIELD_OPTION` change on any form makes in-flight saves that
  validated against the old revision retry once; members observe only that a revision advanced, never which form or option.
- **Organization settings saves** are themselves head commands (`If-Match` on the `ORGANIZATION_DEFAULTS` revision, 428/412, plus the
  multi-head CAS above). **Preference saves remain business-only** (no Authority command exists for them; adding one is out of proportion
  for a display preference): they revalidate against a freshly verified head inside the save transaction and refuse with
  `CATALOG_POLICY_PENDING` while that head is `Committed` but not `Finalized`; the residual is a concurrent policy change committed in the
  instant between validation and commit, after which the saved value is simply a held disabled value (shown as such, blocking the next
  save). The same rule and the same stated residual apply to every business-only check of §3.6 (designer translations and source language,
  list binding, publication default and required checks, export zone; re-review m-2).
- **Caches:** the server snapshot is keyed by `(organization, head key, head revision)`; client TanStack Query keys include the policy
  revision; a write carrying a stale revision is revalidated server-side (the client revision is advisory only).

#### 3.7.4 Recovery (G21 review B1, M1; m13)

- **Decided only from the Authority journal and head**, never inferred from what BusinessDb rows look like (BusinessDb rows are only verified
  against the committed digest, never used to choose between committed and abandoned), and with **no BusinessDb attestation** (unlike the C-191 publication attestor, whose residual the G21 review records for PRD-7). For each pending operation: if the
  Authority reports it not committed, the Authority abandons it and the handler removes the staged rows (`Abandoned`; C14b recovery always
  abandons an uncommitted operation); if committed:
  - when the current rows already verify against the committed digest (the business switched before a crash, whether or not the finalize
    marker survived), the business rewrites the marker and **finalizes without operator action** — no incident, no reconciliation (CM-1);
  - otherwise, when the staged candidate rows verify against the committed digest, the business switches to exactly the journaled body and
    finalizes;
  - `RecoveryBlocked` only when **neither** the current rows **nor** the staged candidate verify against the committed digest (a reverted
    committed change with its staged rows removed or altered, or tampered switched rows).
- **Recovery lock per `(organization, head key)`:** recovery, reconciliation and new prepares on one head are serialized; while the lock is
  held, saves that validate against that type fail closed and new commands are refused (`CATALOG_POLICY_PENDING`).
- **Reconciliation and anti-rollback:** a BusinessDb restored with older rows, and every `RecoveryBlocked` operation, fails verification
  until the headed rows are rebuilt from the Authority's **journaled bodies** of the committed revision (a missing body quarantines that type;
  never a fallback to older rows, never re-signing or registering current rows). Reconciliation runs **only through the existing Authority
  recovery/operator path with step-up and two distinct approvers** (§4R item 6, m13); it is audited (PRD-5 inventory addition).
- Heads and journal bodies join the G14/DR inventory.

#### 3.7.5 Incidents (G21 review M3)

A digest mismatch, an unknown or absent head and every `RecoveryBlocked` operation emit a nonsensitive incident to the **independent intake**
(an Authority-side incident report command) in addition to the business triage store, so a BusinessDb administrator cannot delete the
evidence. The observation carries organization, head key, head revision and operation id (no values); its deduplication key is
`(organization, head key, head revision)`.

#### 3.7.6 Bootstrap (M8)

- **Command and invoking identity (re-review CM-2).** `BootstrapOrganizationCatalogueHeads` is a typed Authority command invoked by the
  **business worker's Authority workload identity** at the first startup after the migration, once per existing organization (organizations
  enumerated from the Authority's organization registry), **before any catalogue validation for that organization**. The Authority accepts
  it **only when it holds no catalogue heads for that organization** and refuses it otherwise; it is idempotent by operation id and canonical
  request digest (a repeat returns the original outcome and changes nothing). Bodies are journaled and digests computed by the Authority.
- **Empty-set heads are registered without reading BusinessDb.** Every head whose organization row set is known to be empty — the nine
  policy heads of §3.7.1 for every existing organization today (the migration creates no policy rows and no command can run before
  bootstrap), and `LIST_DEPENDENCY` and `OPTION_AFFINITY` when no organization rows exist for them (the migration creates none) — is
  registered by the Authority as the canonical empty set with provenance `Command`; the command carries no rows for them. Any row present in
  BusinessDb for such a head then fails verification closed.
- **`ORGANIZATION_DEFAULTS`** (and `LIST_DEPENDENCY` or `OPTION_AFFINITY` if organization rows exist for them) of an existing organization —
  the existing settings row and list configurations or, where no settings row exists, the system defaults the API returns today (`CA`,
  `America/Toronto`, `en`, `iso-24h`, `en-ca`; revision 0):
  - **Development/Test:** trust-on-first-use is permitted: the body is taken from the BusinessDb rows without evidence comparison, recorded
    per environment, with provenance **`TrustOnFirstUse`**, distinguishable in diagnostics and evidence and never reported as "verified
    authentic" (§4L.6's clean-baseline comparison is not performed; stated).
  - **Production:** requires the G21 §6 evidence comparison (the row compared with the onboarding records and the
    `ORGANIZATION_SETTINGS_UPDATED` audit-archive records) and an attestation with **two distinct approvers with step-up**, provenance
    `Attested`; or a recorded deviation for PRD-7 with owner acceptance. This is an **open production obligation**: no production bootstrap
    is performed in C14b.
- **Not bootstrapped fails closed.** The bootstrap state is returned by the Authority with every head read (never read from BusinessDb,
  §3.7.3). While the Authority reports an organization as not bootstrapped (any head of §3.7.1 not yet registered) or the state is unknown,
  catalogue lookups and validating saves for that organization fail closed (`CATALOG_INTEGRITY_UNVERIFIED`).
- New organizations get every head at onboarding (Platform Console, explicit country, §3.12) with provenance `Command`.
- After bootstrap, an absent head fails closed for that type.

### 3.8 Permissions, roles, audit and counts

- **Authority permissions:** SpiceDB permissions on the organization, derived from `organization_owner` exactly as `manage_configuration`
  today: `view_organization_settings` (any member), `manage_organization_settings`, `manage_organization_catalog`,
  `manage_organization_localization` (OrganizationOwner) — the §4F keys `organization.settings.view`, `organization.settings.manage`,
  `organization.catalog.manage`, `organization.localization.manage` map to these relations (SpiceDB names cannot contain dots). `…localization`
  gates the organization's default language and every `LANGUAGE` policy, including form-language availability; `…catalog` every other policy,
  default list, dependency and affinity; `…settings` the other defaults. No record, design or cross-tenant authority; SystemAdministrator gets
  none of them implicitly. Designers keep list *content* editing (C2, `DesignForm`).
- **Audit events** (canonical catalogue; codes and ids only, no record values): `ORGANIZATION_CATALOG_OPTION_DISABLED`,
  `ORGANIZATION_CATALOG_OPTION_ENABLED`, `ORGANIZATION_OPTION_POLICY_UPDATED` (batch: type, changed ids, previous/new states, counts, reason,
  head revision), `ORGANIZATION_LIST_DEFAULT_CHANGED`, `ORGANIZATION_LIST_DEPENDENCY_UPDATED`, `ORGANIZATION_OPTION_AFFINITY_UPDATED`,
  `ORGANIZATION_SETTINGS_UPDATED` (existing); refused changes are audited as refusal outcomes (register #47 obligation).
- **Impact counts (D9-4):** record counts only over records the OrganizationOwner may discover (usually few or none — the screen says so);
  **no value counts for fields classified Confidential or Restricted** (their values are encrypted and cannot be counted without decryption);
  form bindings counted only for forms the owner may read (OD-C14b-9, §3.2 (a) condition); the one exception is the count of the
  organization's own `FIELD_OPTION` policy rows on forms the caller cannot read (M3, §3.2), which counts policy rows only; member preference
  usage counted as organization administration data.
  Counts over unverified projections are labelled approximate. No other tenant's data contributes.

### 3.9 D9-9b — comparisons and publish impact

Organization availability is not versioned with a form, so comparisons annotate **current** availability: the version comparison and the
publish impact list options of the compared versions that are now disabled by the organization (`OptionDisabledByOrganization` aspect, with
`reason` codes), and the publish impact warns when a default or required field would have no available option. Published snapshots are not
changed. Partial readers see no annotations for fields outside their projection (C14 AC-09 rules).

### 3.10 Organization language availability (form languages and interface)

`LANGUAGE` policies (gated by `manage_organization_localization`) apply to the ten form languages and to language pickers: a disabled language
disappears from the user language picker, the form source-language picker, PG-036 "add translation" and (per OD-C14b-6) the form
display-language selector; existing translations are retained unchanged and shown read-only in PG-036 with "Disabled by organization";
re-enabling restores them. `en` cannot be disabled; `fr` cannot be disabled while it is the organization's default language. **Designer
saves (M9, §3.6):** adding or editing a translation in a disabled language is refused server-side; retained translations never block a draft
save or a publication and are never dropped by publishing; a source language cannot be set to a disabled language, while a form whose
source language is already disabled keeps it and may be published.

### 3.11 Frontend (feature `organizations`; C14 catalogues; `packages/ui` controls)

- **PG-044 `/app/organization/catalogs`** (the catalogued route is a stable identifier and is kept, C-229; English page title "Organization
  Catalogues and Availability"; French « Catalogues et disponibilité de l'organisation »). Sections, each an independently loading and
  refreshing card: regions and countries, subdivisions, time zones, languages, date formats, number formats, organization lists, and field
  options (per OD-C14b-9). Each: searchable list, enable/disable toggles with keyboard and bulk selection, filter by region/country, impact
  counts (§3.8), picker preview, audit reason, revision-conflict handling, "cannot disable the default" guidance. The field-options section
  lists only forms satisfying the §3.2 (a) condition (published options only for `create_record`-only callers) and shows the count of the
  organization's restrictions on forms the caller cannot read, with guidance (M3); a pending command shows a retryable "change in progress"
  state (`CATALOG_POLICY_PENDING`).
- **PG-045 `/app/organization/catalogs/dependencies`:** country → subdivision and region → country views (global, read-only except
  availability), organization list dependency editor (create, update, remove, reorder), cycle and cross-list errors, preview of a dependent
  picker, disabled child options marked.
- **PG-043 (regional settings, existing):** region picker (`default_region_id`), enabled-only default pickers, server-ordered preview, an
  optional save reason (m11); the local re-sort removed.
- **Pickers everywhere** (preferences, organization settings, designer list binding, renderer dependent selectors, import mapping and zone,
  export zone) consume `effectiveOptions`; historical disabled values render as read-only text or a disabled selected chip with "No longer
  available" / « N'est plus disponible » or "Disabled by organization" / « Désactivé par l'organisation » and an instruction; the client maps
  `unavailable_options` to field errors; `BrowserDefault` resolving to a disabled value, and a disabled Explicit value, show a notice and the
  organization default.
- Strings: every new string in `en` and `fr` (Canadian; "Catalogue", « catalogue »); WCAG 2.2 AA at 320/768/1440 px and 200%/400% zoom;
  keyboard-operable bulk selection; no CSS `order`.

### 3.12 Platform Console onboarding (register #48; OD-C14b-8)

Organization onboarding asks for an explicit country (and optionally region), shows the derived defaults (zone, language, date, number) in an
editable preview, validates them against the verified reference snapshot and records them through the existing onboarding command (C8),
which also registers **every** head of §3.7.1 for the new organization (the defaults head from the confirmed defaults, every other head as the
canonical empty set; provenance `Command`, M8). For Canada the preview proposes `CA`, `America/Toronto`, the `en-CA` date and number presets
and English, with every other Canadian zone selectable and the defaults editable before confirmation (§11 #48); the confirmed values are
audited.

## 4. Security and privacy review

- Availability is organizational policy, not authorization; it can only narrow choices. A forged or replayed request, a stale cache, an
  import, a background edit, a nested group or a browser default cannot submit a disabled value through the application (server validation on
  every path; §3.6).
- **Hostile BusinessDb — what C14b detects:** a changed, inserted, deleted or rolled-back row of the global reference tables, of an
  organization's policies, defaults, dependencies, affinities or list configurations (digest mismatch against the compiled digest or the
  Authority head → fail closed for that type); a record or import commit validated against an older or pending head (Authority fence); a
  rewrite of staged candidate rows (switch verification → `RecoveryBlocked`); a forged or cleared finalize marker (the reader verifies
  against the digest the marker selects; a mismatch fails closed, §3.7.2, CM-1); a reverted committed change or forged pending rows (recovery
  is decided from the Authority journal only, never from BusinessDb rows, §3.7.4); tampering followed by a legitimate change (verify before
  change, §3.7.2). Detection evidence goes to the independent intake (§3.7.5).
- **What C14b does not detect (residual, stated):** `field_options` and C2 list content are unsigned until G21 is implemented (G21-TC; §4.9
  open). A DBA can re-point `field_options.option_list_item_id`, flip `field_options.is_active` or rewrite list items and so escape a
  `LIST_OPTION` or `FIELD_OPTION` disable for new writes; `user_preferences` is unsigned, so a DBA can store a disabled Explicit value
  directly (it is then shown as disabled on read, §3.6, and blocks the next save). A DBA can deny service (fail closed) and can read policy
  rows (not secret). The option-list template gap (a tampered list item copied into `field_options` by a legitimate sync) is the same
  residual and is routed to G21: designed as G21 option-list heads (G21 §4.12); unimplemented; residual until G21 is implemented (G21
  review M4a; re-review X-1).
- **Further stated residuals:** in Development/Test the `ORGANIZATION_DEFAULTS` bootstrap trusts BusinessDb on first use (provenance
  `TrustOnFirstUse`, recorded per environment); production requires the G21 §6 evidence comparison with two distinct approvers or a recorded
  PRD-7 deviation, an open production obligation (§3.7.6, CM-2); the five business-only checks of §3.6 (preferences, designer translations
  and source language, list binding, publication default and required checks, export zone) refuse while a head is `Committed` but not
  `Finalized`, but a policy change committed in the instant between their check and their commit is not fenced (m-2); until G21-TA is
  implemented the M10 check reads unverified published versions, so a hostile administrator can cause a wrong or missed
  `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION` refusal — availability, not integrity (m-4); the
  organization-wide `FIELD_OPTION` head makes saves retry once after any field-option change and lets members observe that a revision
  advanced (m4, §3.7.3); a `FIELD_OPTION`/`LIST_OPTION` batch refused by `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION` discloses to the owner that
  "a form you cannot read" has a required field fed by those options (accepted minimal disclosure, M10, §3.2); orphaned field-option
  restrictions are counted (policy rows only) but cannot be lifted without obtaining read access (M3); an OrganizationOwner's pre-existing
  team-management power is unchanged and not widened, because only direct grants satisfy the overlay read condition (M2).
- No cross-tenant side channel: organization A's policies, counts and lists are never visible to B; global catalogues contain no tenant
  data; counts follow D9-4 (§3.8).
- Error texts are code-keyed (C14): no label, value or hidden field name in a refusal; `unavailable_options` and `availabilityStatus` stay
  inside the caller's projection; the contributor closure covers dependency parents.
- OrganizationOwner reads no design metadata beyond what its existing direct `design` or `create_record` grant already shows (OD-C14b-9 C;
  published options only without `design`); no record content. `IncompatibleWithParent` is emitted only when the parent field is in the
  caller's projection (M4).
- Audit carries ids, codes, counts and the owner's reason text (classified Internal; length-bounded, NFC, no markup); no record values.

## 5. Schema and API summary

- **Migration (one):** reference tables, names and seeds (§3.1; owner `Organizations`); `default_region_id` on `organization_settings`;
  `organization_catalog_option_policies`, `organization_list_configurations`, `option_geographic_affinities`, `list_option_dependencies`
  (owner `Organizations`); global-list support on `option_lists`/`option_list_items` (`list_scope_name`, nullable `tenant_id`, referenced
  geographic ids, `NULLS NOT DISTINCT` uniqueness; EF owner stays `FormDesigner`); `top_level_choice_sort_order` on `countries` and
  `geographic_regions`; `mapping_source_name` on `time_zone_geographic_mappings`; staged-candidate and current/non-current state columns for
  headed rows; the untrusted per-head finalize marker `organization_catalog_finalize_markers` (`organization_catalog_finalize_marker_id`,
  `tenant_id`, `catalog_head_key`, `catalog_finalized_operation_id`; written only in the switch transaction; a forged value only produces a
  mismatch, CM-1); layout v3 `optionDependency` (additive). **Grants (m12):** runtime insert/update on organization tables; runtime DELETE only of
  the staged candidate rows of an abandoned command, through that command's handler (or tombstoning with a state column — WP-A's documented
  choice); no runtime write on reference tables or global list rows. RLS joins the PRD-5 list (G08), as for every business table, including
  the read policy for global (null-tenant) list and dependency rows. Naming tests and the signed-column registry updated;
  `FEATURE_OWNERSHIP_MATRIX.md` updated (the catalogue endpoints move from `UserPreferences` to `Organizations`).
- **Authority:** catalogue head table (head keys of §3.7.1; finalized and committed revisions and digests; committed operation id; state
  `Prepared`/`Committed`/`Finalized`/`Abandoned`/`RecoveryBlocked`; provenance `Command`/`Attested`/`TrustOnFirstUse`, X-1) and journal
  bodies; commands prepare/commit/finalize/abandon with multi-head expected revisions and Authority-computed digests (finalize confirms the
  marker names the committed operation id); the per-head single-pending rule and recovery lock; `BootstrapOrganizationCatalogueHeads`
  (business worker's Authority workload identity; accepted only when the organization has no heads; empty-set heads registered without
  BusinessDb rows; CM-2) and the production `Attested` path for `ORGANIZATION_DEFAULTS` (G21 §6 evidence comparison, two approvers;
  open production obligation); the bootstrap state returned with every head read; the incident report command (independent intake); content-commit and import-commit
  fence fields (fence set of §3.7.3); SpiceDB permissions; canonical digest vectors (`organization-catalog/v1` and `reference-catalog/v1`,
  cross-language).
- **Endpoints (`/api/v1`, generated clients):** `GET /catalog/{regions,countries,administrative-divisions?countryCode=,time-zones,languages,
  date-formats,number-formats}` (now `effectiveOptions` with policy revision; `organizationContext` kept for compatibility);
  `GET /lists/{optionListId}/options?parentOptionId=`; `GET/PUT /organization/catalog-options/{catalogTypeKey}/policies` and
  `POST /organization/catalog-options/bulk-update` (§4G routes under the existing `/organization` prefix);
  `GET/PUT /organization/list-dependencies`; `GET/PUT /organization/option-affinities`; `GET/PUT /organization/settings` (adds
  `defaultRegionId`; becomes head-anchored). Error codes added to the C14 catalogues: `CATALOG_INTEGRITY_UNVERIFIED`,
  `CATALOG_POLICY_CHANGED`, `CATALOG_POLICY_PENDING`, `CATALOG_WOULD_BE_EMPTY`, `ORGANIZATION_DEFAULT_DISABLED`,
  `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION`, `LIST_DISABLED_BY_ORGANIZATION`, `LANGUAGE_DISABLED_BY_ORGANIZATION`, `DEPENDENCY_CYCLE`,
  `DEPENDENCY_SCOPE_INVALID`; `ORGANIZATION_OPTION_DISABLED` keeps `unavailable_options[].reason` = `ORGANIZATION_OPTION_DISABLED` and gains
  the `cause` field (§3.2, m2). Record projections gain `availabilityStatus` and, per type, `catalogIntegrityUnverified` (§3.6, m3).
  `bulk-update` payload per §3.6 (m11).

## 6. Acceptance criteria

| AC | Criterion | Verified by |
|---|---|---|
| AC-C14b-01 | Reference catalogues are relational, seeded with Canada, Europe (region), Mexico, United States as top-level choices in the persisted `top_level_choice_sort_order` (European countries never at top level, m8); all 13 Canadian provinces and territories with ISO 3166-2 codes and `en`/`fr` names from the pinned sources (CLDR release-49 and official Government of Canada names, m6); 102 divisions (CA 13, US 57, MX 32); ten languages; the 321 tzdb `2026f` zones with 93 tzdb-derived mappings and their source recorded; presets; persisted sort orders | migration tests, contract, Stage B |
| AC-C14b-02 | A tampered, inserted, deleted or rolled-back reference row, global list row, policy row, default, dependency, affinity or list configuration fails closed for the affected type on lookup and save, emits an incident to the independent intake (and the triage store) and is never served; a record read returns stored values with `catalogIntegrityUnverified` for that type and no availability status (m3); reconciliation from the journaled bodies through the Authority recovery/operator path (step-up, two distinct approvers) restores service | Stage B (hostile DBA), contract, Authority tests |
| AC-C14b-03 | An Ontario organization enables only `America/Toronto` and `America/Winnipeg`: future lookups show exactly those two, in database order; the default stays selected if valid (§4G scenario 1) | Stage B, Playwright |
| AC-C14b-04 | Another organization is unaffected; global catalogues unchanged (scenario 2) | Stage B |
| AC-C14b-05 | A saved disabled value keeps its stored value and historical label; the projection carries `availabilityStatus`; the renderer shows "Disabled by organization", not selectable (scenario 3); refusals keep `reason` = `ORGANIZATION_OPTION_DISABLED` and carry `cause` (m2) | Stage B, vitest, Playwright |
| AC-C14b-06 | Saving an editable entity holding a disabled value in the effective scope is refused with field path, historical option id and `ORGANIZATION_OPTION_DISABLED`, nothing changed; an unrelated-field change still fails; invisible out-of-scope values do not block (scenarios 4, 5) | contract, Stage B |
| AC-C14b-07 | Disabling a default requires atomic replacement; mandatory catalogues cannot become empty; `en` stays enabled (scenario 6); a `FIELD_OPTION`/`LIST_OPTION` batch that would leave a required field of any current published version without an available option is refused with `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION`, naming the field only for a readable form and otherwise only "a form you cannot read" (M10) | contract, Stage B |
| AC-C14b-08 | Forged ids, stale caches, imports, nested and repeating groups, related child records, dependent selections, restores and preferences cannot submit a disabled value; the export and import APIs refuse a disabled time zone server-side (m5); binding a field to a disabled list is refused (m11); `BrowserDefault` and a disabled Explicit preference show the notice and the organization default without changing the stored mode or value (scenario 7) | contract, Stage B, vitest, Playwright |
| AC-C14b-09 | Re-enabling restores normal lookup with history intact (scenario 8) | Stage B |
| AC-C14b-10 | Policy changes are audited (events of §3.8), concurrency-safe (`If-Match`, head revision) and visible in the audit explorer; refused changes audited (scenario 9; #47) | Stage B, contract |
| AC-C14b-11 | A policy change concurrent with a record save or import execution never lets a commit validated against an older or pending head succeed (`CATALOG_POLICY_CHANGED`, `CATALOG_POLICY_PENDING`; fence set of §3.7.3); a policy batch and a concurrent settings save (or list-default change) can never both commit and leave a disabled default (multi-head CAS, M6); a second command on a head with a pending command is refused, never supersedes (M7); the preference-save residual behaves as stated in §3.7.3; the business-only checks of §3.6 refuse with `CATALOG_POLICY_PENDING` while a head they validate against is `Committed` but not `Finalized` (re-review m-2) | Stage B (fault injection), Authority tests |
| AC-C14b-12 | Pickers order by `(context_priority, database_sort_order, stable_option_key)` with affinity tiers; Canadian zones first for a Canadian organization, using `zone.tab`-sourced mappings only (`America/Panama`, `America/Phoenix`, `America/Puerto_Rico` not in the Canadian tier, m9); each zone once; the default not moved; the top-level geography order persisted (m8); lists without affinity keep database order; `effectiveSortOrder` returned | contract, vitest |
| AC-C14b-13 | Country → subdivision dependent selectors work in forms (incl. repeating groups, with the child in the same or a descendant occurrence of the parent's group; other placements refused at publish, m10); the client clears an incompatible child after a parent change; the server refuses incompatible pairs and import rows; historical incompatible pairs are preserved and labelled | contract, Stage B, Playwright |
| AC-C14b-14 | Organization dependency associations and affinity overrides are tenant-safe: cycles, cross-tenant links and canonical-code mutation are refused | contract, Stage B |
| AC-C14b-15 | OrganizationOwner manages catalogues of its organization only and gains no record, form-design or cross-tenant authority; Designer, SystemAdministrator and Security Administrator cannot change availability | Stage B, Authority tests |
| AC-C14b-16 | D9-9b: comparison and publish impact report options disabled by the organization; snapshots unchanged; partial readers see no annotations outside their projection | contract, vitest |
| AC-C14b-17 | Disabled form languages disappear from new pickers; existing translations are retained and shown read-only; re-enable restores; adding or editing a translation in a disabled language and setting a source language to a disabled language are refused server-side, while retained translations never block a draft save or a publication and a form whose source language is already disabled can still be published (M9) | contract, vitest, Playwright |
| AC-C14b-18 | Policy errors, availability statuses, picker responses and impact counts disclose no hidden field, option, count, undiscoverable record or other organization; a contributor cannot learn a hidden parent through a dependent refusal; `IncompatibleWithParent` is never emitted when the parent field is outside the caller's projection (M4); no value counts for Confidential/Restricted fields | contract, Stage B |
| AC-C14b-19 | Stored record values, published snapshots and history are byte-identical before and after any policy change, list sync or dependency change | Stage B |
| AC-C14b-20 | Fresh schema and upgrade from `main` `919b6394`: migration applies; `BootstrapOrganizationCatalogueHeads` registers every head of §3.7.1 for each existing organization once (idempotent; accepted only when the Authority holds no heads for the organization; invoked by the business worker's Authority workload identity) before any catalogue validation; the nine policy heads (and `LIST_DEPENDENCY`/`OPTION_AFFINITY` without rows) are registered as the canonical empty set without reading BusinessDb, so a pre-existing policy row fails closed; `ORGANIZATION_DEFAULTS` is taken on first use only in Development/Test with provenance `TrustOnFirstUse`, recorded per environment (the production `Attested` path with two approvers is an open production obligation, not exercised); the bootstrap state is read from the Authority, and a not-bootstrapped or unknown state fails catalogue lookups and validating saves closed (`CATALOG_INTEGRITY_UNVERIFIED`); an absent head after bootstrap fails closed (M8, CM-2); new organizations get every head at onboarding; existing organizations have everything enabled; existing settings and preferences resolve unchanged; grants as §5 (runtime deletes only abandoned candidate rows through the handler; no runtime write on reference or global list rows, m12); naming and signed-column tests pass | Stage B, migration tests, Authority tests |
| AC-C14b-21 | PG-043, PG-044 and PG-045 in English and French pass axe at 320/768/1440 px and 200%/400% zoom, keyboard-operable bulk selection, independent card refresh | vitest, Playwright |
| AC-C14b-22 | Every new string has `en-CA` and `fr-CA` entries; the Canadian spelling check passes; "Catalogue" in English interface text; identifiers unchanged; the C-233 process of `CANADIAN_LANGUAGE_STANDARD.md` §9 is recorded (steps 1–10 run or listed as gaps, reviews labelled AI reviews, not human-certified, m7) | lint, catalogue parity, spelling check, process record |
| AC-C14b-23 | Organization onboarding asks an explicit country with validated defaults in an editable preview; for Canada it proposes `CA`, `America/Toronto`, the `en-CA` date and number presets and English, with other Canadian zones selectable; the confirmed values are audited and every head registered (§11 #48, §2.1, m1) | Console vitest, Playwright, Stage B |
| AC-C14b-24 | Locale-aware numeric input is unambiguous and strict for the enabled number presets; 12h/24h rendering tested (§11 #44, m1) | vitest, Playwright |
| AC-C14b-25 | Organization catalogue heads, journal bodies and Authority-computed digests: cross-language vectors; rollback of BusinessDb rows is detected; the state machine of §3.7.2 holds (commit → switch → finalize; reads serve the last finalized state while pending and, once the finalize marker names the committed operation, verify against the committed digest — never both silently; a forged or cleared marker fails closed; a crash between the switch and finalize is finalized by recovery from the switched rows with no false incident and no operator reconciliation, CM-1; verify before change refuses a command over tampered rows); recovery is decided from the Authority journal only (a reverted committed change and forged pending rows both fail closed, `RecoveryBlocked` only where neither the staged candidate nor the current rows verify against the committed digest); the recovery lock serializes recovery with new commands; recovery inventory documented | Authority tests, vectors, Stage B (fault injection) |
| AC-C14b-26 | New records preselect the organization list default when available and parent-compatible, else the form default (§4F precedence); submitted values validated | contract, vitest, Playwright |
| AC-C14b-27 | Catalogue-validating requests stay within the PB-09 p95 targets with verification enabled (measured, Development/Test) | measurement |
| AC-C14b-28 | OD-C14b-9 C boundary (M12): `FIELD_OPTION` overlays are listed, created and changed only for forms on which the caller holds `design` or `create_record` through a **direct** user grant, checked by the Authority (a team-derived grant does not qualify, M2); an unreadable form id is refused exactly like a nonexistent one (same status, code and timing class); a `create_record`-only caller sees only the current published version's options, draft-only options only with `design` (M1), and the Authority refuses such a caller's change to an option id outside its registered published snapshot; the read condition is checked only for forms whose rows the candidate changes relative to the committed body (an orphan elsewhere does not block); a commit after the caller's grant is revoked between prepare and commit is refused (re-review m-1); an overlay cannot re-enable a designer-deactivated option; the owner gains no design authority; overlays are audited and head-fenced; orphaned restrictions stay effective and PG-044 shows only their count (policy rows only, no ids, labels or form names, M3) | contract, Stage B, Authority tests, vitest |

## 7. Interpretations recorded (not owner decisions; the owner may overrule)

- **Identifier spelling:** technical identifiers keep CLAUDE.md's spelling: `organization_catalog_option_policies`, `catalog_type_key`,
  `option_geographic_affinities`, the §4G route segment `catalog-options`, digest names `organization-catalog/v1` and `reference-catalog/v1`,
  error codes `CATALOG_*`, and the screen-catalogue routes `/app/organization/catalogs…` (C-229: "stable technical identifiers … never
  changed for spelling alone"). "Catalogue" appears only in English interface and document text.
- Disabling a region does not cascade to its countries (§3.2).
- Impact counts are labelled approximate when they come from unverified projections.
- Head keys (§3.7.1) reuse the `catalog_type_key` values and add `ORGANIZATION_DEFAULTS`, `LIST_DEPENDENCY` and `OPTION_AFFINITY`; the
  Authority command name `BootstrapOrganizationCatalogueHeads` is the name fixed by the delta-review dispositions; once implemented it is a
  stable identifier and is never renamed for spelling (C-229). New columns `top_level_choice_sort_order` and `mapping_source_name` follow the
  multiword naming rule.

## 8. Technical defaults

UUID v7 keys; descriptive multiword snake_case columns; RFC 9457 problems with C14 codes; ETag/`If-Match` on every mutable resource;
idempotency keys on batch commands; cursor paging; TanStack Query keys include organization id and policy revision; tzdb version pinned and
recorded in the seed; no new runtime dependency (tzdb mapping data and subdivision names generated by a deterministic generator from pinned
authoritative sources — tzdb `2026f`, CLDR `release-49`, official Government of Canada names — with their SHA-256 and licences recorded in
`PROVENANCE.md`; no raw downloads committed; m6).

## 9. Owner decisions (genuine; recommendations marked)

**Resolved 2026-12-02 under owner-delegated authority (C-234; rationale, rejected alternatives and consequences in §15):** 1 **A**, 2 **A**,
3 **A**, 4 **A**, 5 **A**, 6 **A**, 7 **A**, 8 **A**, 9 **C** with the owner's explicit boundary (§3.2 `FIELD_OPTION` overlay). The table below
is the original question record (C-232), kept unchanged.

| OD | Question | Options | Recommendation | Binding requirement / security consequence | Estimated elapsed difference |
|---|---|---|---|---|---|
| OD-C14b-1 | Where do built-in reference catalogues live? | **A** relational seeded tables verified against build-pinned digests, every consumer on the verified snapshot (§3.1); B (non-compliant) keep the code catalogue | **A** | A meets #49 and §4F; B fails them. A amends G21 §4.10's placement of global facts (trust anchor unchanged: the signed build) | A +3–5 h |
| OD-C14b-2 | How are organization lists represented? | **A** evolve C2 option lists into §4F lists (global lists, dependencies, policies; no second store); B new `list_definitions`/`list_options` beside C2 | **A** | §4F forbids silent duplication; B needs a binding migration and two designer UIs | B +8–12 h |
| OD-C14b-3 | How do forms use catalogue values (Country → Province)? | **A** copy-on-bind through lists (§3.4); B new catalogue-reference storage type; C (non-compliant) no catalogue-bound fields | **A** | C fails §4F dependent selectors (#49/#50); B needs new value tables, encryption, search, export and Merkle leaf kinds | B +20–30 h |
| OD-C14b-4 | How is a policy change concurrent with a record or import commit made safe? | **A** Authority commit fence on head revisions (preferences keep a stated residual, §3.7); B business-side lock and revalidation only | **A** | §4G "protected from race conditions"; A holds against a hostile BusinessDb, B does not (the lock lives in the compromised store) | A +8–14 h (new Authority protocol; C-188…C-191 needed several correction rounds) |
| OD-C14b-5 | Do record search pickers offer organization-disabled options? | **A** yes, in a separate "No longer available" group, so records holding them can be found; B exclude them | **A** | §4G excludes disabled options from new pickers and lookup search; finding historical records is a different purpose (no new value is chosen); A needs an explicit owner reading | ≈0 |
| OD-C14b-6 | Does a disabled form language disappear from the form display-language selector for readers? | **A** yes for new selections; a version still renders through the §4F chain (source or another enabled language); B readers keep it | **A** | §4G "does not appear in new pickers"; A may show readers a fallback language for content that exists in the disabled one | ≈0 |
| OD-C14b-7 | Include §11 #44 (locale-aware numeric input, 12h/24h test) in C14b? | **A** include (number presets are C14b catalogues); B assign to C16 | **A** | #44 is PARTIAL with no milestone actually owning it (C-230 proposed C14b, owner to confirm) | A +3–5 h |
| OD-C14b-8 | Include explicit country at organization onboarding (§2.1, #48) in C14b? | **A** include in the Platform Console onboarding; B leave to C19 | **A** | §2.1 "requires an explicit country and validated defaults, with an editable preview" | A +2–3 h |
| OD-C14b-9 | How are field-bound dropdown options (§4G `FIELD_OPTION`) managed by the organization? | A only through lists (organizations disable list items; options of unbound fields stay designer-controlled); B the OrganizationOwner manages every form's field options, which implies reading every form's field and option labels; **C** the OrganizationOwner manages field options of forms it may already read (form use or design grant), and lists for the rest | **C** | §4G names field-bound dropdown options; §4F says the role does not imply form-design authority. A leaves unbound field options outside organization control (a narrowing that needs the owner's explicit acceptance); B adds a design-metadata read to the role; C adds no new read | A −3 h; B ≈ C |

## 10. Implementation work packages, lanes and file ownership

**One consolidated C14b product PR** (no binding requirement justifies separate integration). Lanes use isolated worktrees, independent
signed commits, single ownership of shared files, no shared `git stash`, and the orchestrator alone merges lanes and runs Docker-based
verification (never two Stage B or Playwright runs at once).

| WP / lane | Content | Owns (files and folders) | Depends on |
|---|---|---|---|
| **WP-A Contracts (orchestrator, first)** | migration and seeds (incl. `option_lists` changes), domain types, EF mappings, contracts and OpenAPI, error codes and audit event catalogue entries, `en`/`fr` catalogue key skeletons, layout v3 `optionDependency` schema, the Authority client interface for heads and fences, feature ownership matrix | `Domain/Features/Organizations/**`, `Infrastructure/Features/Organizations/**`, `Infrastructure/Features/FormDesigner/` list mappings, `Infrastructure/Persistence/Migrations/<C14b>`, `Contracts/Features/**` catalogue contracts, `Application/Common/Authority/**` (client interfaces and fence fields), `contracts/openapi/**`, `packages/api-client/src/generated/**`, audit catalogue, `FormLayout` schema addition, `docs/architecture/FEATURE_OWNERSHIP_MATRIX.md` | — |
| **L-AUTH** | Authority heads (§3.7.1), journal bodies and Authority-computed digests, prepare/commit/finalize/abandon commands with multi-head CAS, the §3.7.2 state machine and finalize marker, recovery lock and journal-only recovery, `BootstrapOrganizationCatalogueHeads`, incident intake, the `FIELD_OPTION` read-condition check, record and import commit fences, SpiceDB permissions, `organization-catalog/v1` and `reference-catalog/v1` vectors | `src/authority/**` (catalogue folders), `trust_authority/` vectors, `scripts/integrity/` additions | WP-A |
| **L-BE-CAT** | reference loader and build-digest verification, availability provider (the interface consumed by L-BE-WRITE), ordering resolver, `effectiveOptions` endpoints, organization settings command, preferences enforcement and read status, policy/dependency/affinity command handlers, impact counts | `Application/Features/Organizations/**`, `Application/Features/UserPreferences/**`, `Api/Features/Organizations/**` | WP-A, L-AUTH |
| **L-BE-WRITE** | effective availability in `FieldValueCodec`/`CandidateBuilder`/`SharedFieldWriteBuilder` (incl. eligibility closure), relational dependencies in records and imports, global lists and sync, publish checks, projection `availabilityStatus`, D9-9b comparison | `Application/Features/FormRecords/Values/**`, `…/Staging/**`, `…/SharedEdits/**`, projection builders, `Application/Features/Imports/Planning/**`, `Application/Features/FormDesigner/**` (lists, comparison) | WP-A, L-BE-CAT availability provider, L-AUTH fence |
| **L-WEB-ADMIN** | PG-044, PG-045, PG-043 changes | `apps/web/src/features/organizations/**`, its i18n files, `router.tsx` | WP-A |
| **L-WEB-PICK** | pickers on `effectiveOptions`, historical markers from `availabilityStatus`, `unavailable_options` mapping, dependent selectors and list defaults in the renderer and designer, preference notices, numeric input (OD-7) | `packages/form-renderer/**`, `apps/web/src/features/user-preferences/**`, `…/form-designer/**` (binding UI), `…/imports/**` and `…/exports/**` zone pickers, `packages/ui/src/formatting.ts` | WP-A |
| **L-CONSOLE** | onboarding country and preview (OD-8) | `apps/platform-console/**`, `src/backend/EnterpriseForms.PlatformConsole/**` onboarding | WP-A, L-AUTH (onboarding heads) |
| **L-SB** | Stage B classes (authored; run by the orchestrator) | `tests/integration/EnterpriseForms.StageBTests/Tests/C14b*` | WP-A |
| **L-PW** | Playwright specs | `src/frontend/e2e/c14b-*`, `e2e-console/c14b-*` | WP-A |

Shared files with a single owner: `stage-b-groups.json` and `canadian-spelling.json` (orchestrator), `router.tsx` (L-WEB-ADMIN),
`OrganizationEndpoints.cs` (L-BE-CAT), the audit event catalogue and `Application/Common/Authority` (WP-A).

**Estimates (actual elapsed, informed by C14's observed execution — C14's design estimated ≈ 18 / 31 / 49 h elapsed with lanes; the closure
assignment of 2026-12-01 took about 5.5 h elapsed for its correction lanes, one regression cycle and integration — and by the C-188…C-191
experience that a new Authority protocol needs correction rounds):**

| | Best | Expected | Worst |
|---|---|---|---|
| Agent effort (sum over lanes) | 50 h | 80 h | 125 h |
| Elapsed, parallel lanes (WP-A ≈ 5–7 h serial; L-AUTH on the critical path with one correction cycle; then six lanes) | 20 h | 33 h | 54 h |
| of which verification (Stage B classes, Playwright, gates; serial on one stack) | 6 h | 9 h | 15 h |
| of which review (AI delta reviews) and corrections | 3 h | 5 h | 10 h |
| External waiting (owner decisions, hosted CI) | not estimated | | |

The recommended options are included in these figures.

## 11. Verification design (implementation assignment)

- **Tenant isolation:** two organizations with conflicting policies, lists, affinities and dependencies; every lookup, save and impact count
  isolated (Stage B `C14bTenantIsolationTests`).
- **Authorization:** OrganizationOwner only, per permission; Designer, SystemAdministrator, Security Administrator, members and another
  organization's owner refused and audited (`C14bCatalogueAuthorizationTests`, Authority tests).
- **Option availability and historical values:** the nine §4G scenarios (`C14bAvailabilityScenarioTests`), projection status, byte-identical
  stored values (AC-19).
- **Every write path:** create, related child, update, repeating groups, contributor writes (incl. the dependency closure negative test),
  submit, restore, import dry run and execution, preferences, organization settings, publication; system operations copy unchanged
  (`C14bWritePathTests`, contract per path).
- **Dependent mappings:** parent change, unavailable child, historical pair, organization disabling a mapping, invalid import combination,
  list default preselection (`C14bDependentMappingTests`).
- **Concurrent policy changes:** fault-injected interleavings of a policy command with record and import commits, and the documented
  preference residual (`C14bPolicyRaceTests`; Authority fence unit tests).
- **Protection migration and restore:** a disabled option held in a protected field migrates unchanged; restore refuses re-introducing a
  disabled value.
- **Version comparisons:** D9-9b contract and vitest.
- **Canadian English and French:** catalogue parity, literal-text lint, `check_canadian_spelling.py` with the new catalogues and any new user
  documents added to its list; Playwright EN/FR on PG-043/044/045 and pickers; seeded French names checked against the pinned sources by
  `validate_reference_data.py` (CLDR release-49, official Government of Canada names), with the C-233 AI linguistic review of the
  generator's listed judgement calls as a supplementary check (m6); the C-233 §9 process record (AC-22, m7).
- **Accessibility:** axe at 320/768/1440 px and 200%/400% zoom; keyboard bulk selection; focus management in dialogues; manual NVDA/VoiceOver
  stays C19.
- **Database migrations:** fresh schema and upgrade from `main` `919b6394` (`C14bMigrationTests`), naming tests, signed-column registry,
  grants (runtime deletes only abandoned candidate rows through the handler; no runtime write on reference tables or global list rows; m12),
  head bootstrap for existing organizations, idempotency and absent-head fail-closed (M8, AC-20).
- **Authority protocol (L-AUTH, own AI delta review first):** the state table of §3.7.2 — single pending per head (no supersede), reads
  during `Prepared`/`Committed` (marker-selected digest), commit → switch → finalize, crash between switch and finalize (no incident), verify
  before change, Authority-computed digests over journaled bodies, multi-head CAS interleavings (M6), recovery from the journal only including
  "revert a committed-unfinalized change" and "forge pending rows
  for an uncommitted change" (both fail closed), `RecoveryBlocked`, the recovery lock, the operator reconciliation path with two approvers,
  incidents to the independent intake (AC-11, AC-25).
- **OD-C14b-9 C boundary:** direct versus team-derived grants, `create_record`-only published-options view, unreadable-form refusal parity,
  designer-deactivated option not re-enabled, orphan count only (AC-28).
- **Hostile database:** tamper, insert, delete and roll back reference rows, global list rows, policy rows, defaults, dependencies,
  affinities and list configurations, and staged candidate rows: each fails closed for its type with an incident to the independent intake;
  reconciliation from the journaled bodies (`C14bHostileCatalogueTests`); the stated residuals (§4) are demonstrated and documented, not
  claimed closed.
- **Audit and integrity evidence:** events with ids, codes and counts only; Authority head revisions and journal bodies; cross-language
  vectors.
- **Performance:** AC-C14b-27 measurement of catalogue-validating requests.
- **Regression:** focused Stage B classes for options and preferences (`OptionAvailabilityCorrectionTests`, `RegionalPreferencesTests`,
  `DropdownTests`, `C14LanguagePreferenceTests`, the C13 import classes touching options); one controlled English and French Playwright cycle
  using the C14 closure runner (each spec once, bounded, classified). Release-testing authorization per C-131 for every Stage B run.

## 12. Production and later-milestone dependencies

- **G21 implementation (G21-TC) and PRD-7:** verification of `field_options` and list content (closes the §4 residual); independent review
  of G21 including §4.10 as implemented, the OD-C14b-1 amendment, the C14b §3.7 protocol (aligned with the corrected G21 §4.3.3
  and §4.10) and the option-list template gap (G21 review M4a).
- **PRD-5:** RLS on the new business tables (G08); catalogue heads and journal bodies in the recovery inventory (G14).
- **PRD-1:** provider step-up for catalogue administration in staging and production.
- **C19:** NVDA/VoiceOver on PG-043/044/045. The new strings and seeded French names follow the C-233 AI linguistic quality process (CANADIAN_LANGUAGE_STANDARD.md §9: fresh-context AI French review, glossary-consistency AI review, automated key/parameter/spelling/English-leak checks); there is no human French review.
- **C15** follows C14b (C-227).

## 13. Risks

| Risk | Mitigation |
|---|---|
| Seeding ~120 subdivisions, their French names and tzdb mappings introduces data errors | generated from pinned reviewed sources; ISO code validation tests; digest vectors; C-233 AI linguistic review and automated French checks (no human review) |
| The new Authority head/fence protocol needs correction rounds (as C-188…C-191 did) | L-AUTH first on the critical path, its own AI delta review before dependent lanes integrate; estimate includes one correction cycle |
| Fail-closed verification makes a catalogue type unavailable when the Authority is down or a row is tampered with | scoped to the affected type; verified snapshot per head revision; runbook |
| Copy-on-bind leaves forms with old list copies | explicit, audited sync with impact preview (C2 behaviour); availability is resolved through the link, not the copy |
| Save blocking frustrates users holding disabled values | field-level error, unavailable marker, instruction; only the effective editable scope blocks |
| Scope growth (custom catalogue types) | out of scope (§1.3) |

## 14. Fresh-context AI design review (one Claude Code subagent; not an independent human review)

Scope: the first draft of this document against CLAUDE.md §2.1, §4E–§4G, §11, the screen catalogue, G21 §4.9–§4.10, the roadmap, the C13
OPT-4G1 record and the code it claims to reuse. Result: **1 blocking, 12 material, 8 minor; all incorporated.**

| Finding | Disposition |
|---|---|
| **B1** heads covered rows written by paths that never move a head (designer list content; organization settings) | Heads cover only OrganizationOwner-administered rows; list content belongs to the G21 form-metadata manifest; the settings save becomes a head command (§3.7, §3.6, §5) |
| M1 fence claimed for business-only saves; preferences unsigned | Fence limited to record and import commits; settings are head commands; preference residual stated; disabled Explicit value shown on read (§3.6, §3.7, §4) |
| M2 hostile-database claim too broad | Narrowed; `field_options`/list-content bypass listed as a residual until G21-TC (§4) |
| M3 impact counts disclose record content | D9-4 applied: discoverable records only, no value counts for Confidential/Restricted (§3.8) |
| M4 `FIELD_OPTION` without management surface or authorization | New owner decision OD-C14b-9 (§9); PG-044 section per its answer |
| M5 regions not disableable contradicted §4G | `REGION` policy type added (§3.2) |
| M6 §4F default precedence missing | Specified with server validation (§3.4); AC-C14b-26 |
| M7 record reads lacked availability status | `availabilityStatus` in projections, scoped (§3.6); AC-05 |
| M8 contributor closure for the new dependency | Closure includes the dependency parent; negative test (§3.4, AC-18) |
| M9 French subdivision names | `reference_catalog_names` with `en`/`fr`; bind copies into `optionTranslations` (§3.1, §3.4) |
| M10 recovery from a digest alone | Journal bodies; `Registered`/`Abandoned`/`RecoveryBlocked` per G21 §4.3.3 (§3.7) |
| M11 verification on reads and framing | Every consumer on the verified snapshot; OD-1 B marked non-compliant; G21 amendment recorded (§3.1, §9) |
| M12 unowned files, dependencies, estimates | Ownership completed (lists mapping, Authority client, ownership matrix, PG-043); dependencies corrected; estimates raised (§10) |
| Minors (D9-9a wording; invariant 2 vs AC-13; import zone; identifier spelling; SpiceDB names; PB-09 budget and fail-closed scope; `effectiveSortOrder`; `…localization` scope) | All corrected (§1.1, §2, §3.5–§3.8, §7) |

The corrections were not re-reviewed by a further review loop.

## 15. Owner-delegated decision record (C-234; owner assignment of 2026-12-02 §4–§5)

The owner, unavailable during this assignment, delegated OD-C14b-1…9 to the orchestrating Claude Code session within a fixed priority order:
(1) binding security and integrity, (2) tenant isolation and authorization, (3) historical data and immutable evidence, (4) approved
functional requirements, (5) reuse, (6) minimal architectural complexity, (7) consistency across write paths, (8) Canadian English and
French, (9) effort only when the preceding are equal. These are **owner-delegated design decisions made by an AI session**: not an
independent human review, not a security assessment, not a formal acceptance. No option narrows a binding requirement, adds a privilege
or authorizes a production change.

| OD | Decision | Rationale (priority order) | Rejected alternatives | Security / functional implications | Implementation and verification consequences |
|---|---|---|---|---|---|
| 1 | **A** relational seeded reference tables; digests compiled into the build; every consumer on the verified in-memory snapshot | Only A satisfies §4F (database-defined sort order, extendable by migration) and §11 #49 (4); trust anchor stays the signed build (1) | B (code catalogue only): fails #49/§4F | Hostile edits of reference rows are detected at load and never served; fail closed per type (`CATALOG_INTEGRITY_UNVERIFIED`); G21 §4.10 placement amended (PRD-7 reviews it) | Seed generator + digests + cross-language vectors; loader verification tests; hostile-row Stage B (AC-02, AC-25) |
| 2 | **A** evolve C2 option lists into the §4F list catalogue | §4F forbids silent duplication (4); reuse of lists, sync and copy-on-bind (5, 6) | B (new list tables): two list systems, binding migration, two designer UIs | No second store to keep consistent; list *content* stays designer-edited and unsigned until G21 (stated residual §4) | Global-list columns on `option_lists`; dependencies; list configurations; migration upgrade test (AC-20) |
| 3 | **A** copy-on-bind; record stores `FieldOptionId`; layout v3 `optionDependency` | Keeps record storage, encryption, search, export, Merkle leaf kinds unchanged (1, 3, 6); meets dependent selectors (4) | B (catalogue-reference storage type): new value tables and Merkle leaf kinds; C (no catalogue-bound fields): fails §4F/#49/#50 | Historical values never rewritten; contributor eligibility closure covers dependency parents (no hidden-parent inference) | Validator extension, publish checks, closure negative test (AC-13, AC-18) |
| 4 | **A** Authority commit fence on head revisions; preferences keep the stated residual | Only A resists a hostile BusinessDb (1); §4G "protected from race conditions" (4) | B (business-side lock): the lock lives in the compromised store | Record and import commits validated against an older head are refused (`CATALOG_POLICY_CHANGED`, retryable); preference residual documented, never hidden | New Authority protocol on the critical path with its own AI delta review; race Stage B (AC-11) |
| 5 | **A** search pickers keep organization-disabled options in a separate "No longer available" group | Finding historical records chooses no new value (4); §4G's exclusion targets new selections; preserves search semantics (3) | B (exclude): makes records holding disabled values unfindable | No disclosure beyond the caller's projection; no new value can be saved through search | Search-builder vitest + contract (AC-08) |
| 6 | **A** disabled form language removed from new display-language selections; rendering via the §4F fallback chain | §4G "does not appear in new pickers" (4); stored translations retained unchanged (3) | B (readers keep it): contradicts §4G | Readers may see the fallback language; translations never deleted; re-enable restores | AC-17 contract/vitest/Playwright |
| 7 | **A** include §11 #44 (strict locale-aware numeric input; 12h/24h tests) | #44 was PARTIAL with no owning milestone; number presets are C14b catalogues (4, 7) | B (C16): leaves a binding requirement unowned | Ambiguous numeric input is refused rather than misread (no data corruption) | AC-24 vitest/Playwright |
| 8 | **A** explicit country at organization onboarding with editable preview | §2.1 binding: "requires an explicit country and validated defaults, with an editable preview" (4) | B (C19): defers a binding requirement | Onboarding registers the organization's initial `ORGANIZATION_DEFAULTS` head | AC-23 Console vitest/Playwright |
| 9 | **C** with the owner's boundary: organization-wide policies for reference catalogues and lists; `FIELD_OPTION` as an Authority-headed policy overlay limited to forms the caller may already read (direct `design` or `create_record` grant, Authority-checked; published options only without `design`; §3.2, as refined by the delta review M1–M3) | §4G names field-bound dropdown options (4); C adds no new metadata read and no design authority (1, 2); overlay preserves published immutability (3) | A (lists only): narrows §4G without the owner's explicit acceptance; B (every form): adds a design-metadata read to the OrganizationOwner role | Overlay can only narrow (designer-active AND organization-enabled); unreadable forms are invisible and uncountable; no form-design privilege | PG-044 field-option section scoped to readable forms; negative tests: unreadable form id refused like a nonexistent id, overlay cannot re-enable a designer-deactivated option, no design authority, orphan count only (AC-15, AC-18, AC-28) |

Outside delegated authority and therefore **not** decided here: production deployment, production keys, repository protections, formal
acceptance, independent security review, removal of any functional scope.

### 15.1 Language-review supersession (C-233)

The owner's decision of 2026-12-02 removes the mandatory human Canadian French linguistic review. Seeded French reference names and every
new `fr` string are assured by the AI linguistic review and automated checks of `docs/governance/CANADIAN_LANGUAGE_STANDARD.md` §9 (not human
certification). The human review of the renderer validation messages in the other eight form languages (C14) is **not** covered by C-233 and
stays with C19, as do NVDA/VoiceOver and every other human obligation.

## 16. Fresh-context AI delta review (2026-12-02; not independent)

Scope: one read-only, fresh-context Claude Code AI design review of this document at `10491a7b` against `98c5418b` (the C-234 resolutions,
the C-233 language supersession and the code the design claims to reuse, file:line checked). **It is an AI review, not an independent human
review, not a security assessment and not an acceptance.** Result: **0 blocking, 12 material, 13 minor**; verdict "may be integrated after
the corrections". The orchestrator's binding dispositions were applied exactly as given (not re-decided). The same table records the
principles taken from the fresh-context AI review of G21 (2026-12-02; not independent) that apply to §3.7.

| Finding | Disposition (binding) | Fixed in this document | Implementation obligation (owning lane; AC) |
|---|---|---|---|
| **M1** "may read" is not an Authority permission; draft-only options would be a new read | Read condition = Authority `design` ∪ `create_record`, checked by the Authority; `create_record`-only callers see only the current published version's options; draft options only with `design` | §2 inv. 8, §3.2 (a), §3.11, §4, §15 OD-9 | IO-01 (L-AUTH, L-BE-CAT, L-WEB-ADMIN; AC-28) |
| **M2** team membership lets an owner acquire the read condition | Direct user grants only; residual stated (owner's team-management power unchanged, not widened) | §3.2 (a) and residual, §4 | IO-01 (L-AUTH; AC-28) |
| **M3** orphaned overlays | Overlay stays effective (fail-safe); PG-044 shows the count of the organization's own restrictions on unreadable forms (policy rows only) with guidance; lifting needs read access through normal governance; audited | §3.2 orphan bullet, §3.8, §3.11, §4 | IO-02 (L-BE-CAT, L-WEB-ADMIN; AC-28) |
| **M4** `IncompatibleWithParent` can disclose a hidden parent | Emitted only when the parent field is in the caller's projection; refusals stay in the editable scope; closure guarantees a readable parent | §3.6 projection paragraph, §4 | IO-03 (L-BE-WRITE; AC-18) |
| **M5** head coverage of dependencies, affinities, list configurations | Heads: nine `catalog_type_key` heads + `ORGANIZATION_DEFAULTS` + `LIST_DEPENDENCY` + `OPTION_AFFINITY`; fence set defined; `OPTION_AFFINITY` never fenced | §3.7.1, §3.7.3, §5 | IO-04 (WP-A head-key contract, L-AUTH; AC-11, AC-25) |
| **M6** cross-head race on defaults | Every command carries the expected revision of every head it validated against (multi-head CAS) | §3.6 (settings, policy rows), §3.7.2 step 2 | IO-05 (L-AUTH, L-BE-CAT; AC-11) |
| **M7** command state machine | One pending command per head, never supersede; reads serve the last registered state; commit → switch → resolve; recovery from the Authority journal only; `RecoveryBlocked`; recovery lock; verify before change; `CATALOG_POLICY_PENDING` | §3.7.2, §3.7.4, §5 | IO-06 (L-AUTH, L-BE-CAT; AC-11, AC-25) |
| **M8** head bootstrap | Idempotent `BootstrapOrganizationCatalogueHeads` per existing organization before any catalogue validation, provenance `Attested baseline` (residual declared); all heads at onboarding; absent head after bootstrap fails closed | §3.7.6, §3.12, §4, §5 | IO-07 (L-AUTH, L-BE-CAT, L-CONSOLE; AC-20, AC-23) |
| **M9** language policy on designer translation and source-language saves | Adding/editing a translation in a disabled language refused; retained translations read-only and never dropped; source language cannot be set to a disabled language; already-disabled source language kept and publishable | §3.6 new row, §3.10, §5 | IO-08 (L-BE-WRITE, L-WEB-PICK; AC-17) |
| **M10** required fields left with no available option | Batch refused with `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION`; field named only for readable forms, else "a form you cannot read"; accepted minimal disclosure recorded | §3.2, §3.6, §4, §5 | IO-09 (L-BE-CAT; AC-07) |
| **M11** decision traceability | Decision-log rows C-233 and C-234; register checkpoint; status line's §16 reference fixed | status block, this section | Done in this documentation change (no lane) |
| **M12** no AC for the OD-9 C boundary | New AC-C14b-28 | §6 AC-28, §11, §15 OD-9 | IO-01, IO-02 (L-SB, L-PW authored tests; AC-28) |
| m1 AC-23/AC-24 conditional | Conditions removed; AC-23 carries the §11 #48 content | §0 sources, §3.12, AC-23, AC-24 | IO-10 (L-CONSOLE, L-WEB-PICK; AC-23, AC-24) |
| m2 `reason` semantics | `reason` stays `ORGANIZATION_OPTION_DISABLED`; new `cause` field | §3.2, §3.6, §5, AC-05 | IO-11 (WP-A contract, L-BE-WRITE incl. `Carry` classification; AC-05) |
| m3 read behaviour when a head cannot be verified | Stored values returned; statuses omitted; `catalogIntegrityUnverified: true` for that type; saves needing it fail closed | §3.6, §3.7.3, AC-02 | IO-12 (WP-A contract, L-BE-WRITE; AC-02) |
| m4 organization-wide `FIELD_OPTION` head | Accepted and recorded (in-flight saves retry once) | §3.7.1, §3.7.3, §4 | IO-04 (L-AUTH; AC-11) |
| m5 server-side zone enforcement for exports/imports | APIs refuse a disabled zone | §3.6 imports and exports rows, AC-08 | IO-13 (L-BE-WRITE imports; exports owner per §17; AC-08) |
| m6 French reference names | Pinned CLDR release-49 + official Government of Canada names (L-REFDATA `PROVENANCE.md`); AI review supplementary | §1.1, §3.1, §8, §11, AC-01 | IO-14 (L-REFDATA done at `6e4fef43`; WP-A seeds; AC-01, AC-22) |
| m7 AC-22 process record | AC-22 requires the C-233 §9 record | AC-22, §11 | IO-15 (orchestrator / i18n QA lane; AC-22) |
| m8 top-level geography order | Persisted `top_level_choice_sort_order` on countries and regions | §3.1, §3.5, §5, §7, AC-01, AC-12 | IO-16 (WP-A column and seed mapping, L-BE-CAT resolver; AC-01, AC-12) |
| m9 tzdb source for tiers | Tiers use `zone.tab`-sourced mappings only; `zone1970.tab` multi-country mappings stored without affinity | §3.1, §3.5, AC-12 | IO-17 (WP-A `mapping_source_name`, L-BE-CAT resolver; AC-12) |
| m10 dependent selectors across group levels | Same occurrence or child in a descendant occurrence; other placements refused at publish | §3.4, §3.6, AC-13 | IO-18 (L-BE-WRITE; AC-13) |
| m11 smaller save-path gaps | Disabled list cannot be newly bound (`LIST_DISABLED_BY_ORGANIZATION`); bulk-update payload defined; PG-043 optional reason | §3.2, §3.6, §3.11, §5, AC-08 | IO-19 (L-BE-WRITE binding, L-BE-CAT payload and reason, L-WEB-ADMIN; AC-08, AC-10) |
| m12 grants, removal, global rows | Runtime deletes only staged candidate rows of an abandoned command through its handler (or tombstones, documented); global rows in the reference digest, `NULLS NOT DISTINCT`, listed for PRD-5 RLS | §3.1, §3.3, §5, AC-20 | IO-20 (WP-A migration and grants; AC-20) |
| m13 recovery identity | Reconciliation only through the Authority recovery/operator path with step-up and two distinct approvers (§4R item 6) | §3.7.4 | IO-06 (L-AUTH; AC-02, AC-25) |
| G21 review B1 (principle) | Authority head advance is the only commit point; recovery decided from the Authority journal only; no BusinessDb attestation | §3.7 preamble, §3.7.2 step 3, §3.7.4 | IO-06 (L-AUTH; AC-25) |
| G21 review B2 (principle) | Verify before change | §3.7.2 step 1, §4 | IO-06 (L-AUTH, L-BE-CAT; AC-25) |
| G21 review M1, M7 (principle) | Journaled canonical bodies; the Authority computes digests from them | §3.7.1, §3.7.2, §3.7.4 | IO-06 (L-AUTH; AC-25) |
| G21 review M2 (principle) | Enforcement state from the Authority; no `Off`/`ReportOnly`; unknown fails closed | §3.7.3 | IO-07 (L-AUTH; AC-20) |
| G21 review M3 (principle) | Incidents to the independent intake; deduplication key defined | §3.7.5 | IO-21 (L-AUTH, L-BE-CAT; AC-02) |
| G21 review M4a (cross-design) | Option-list template gap stated as a C14b residual and routed to G21 | §3.7.1, §4, §12 | Not C14b; G21 design lane and PRD-7 |

### Targeted AI re-review (2026-12-02)

One read-only, fresh-context Claude Code AI re-review of the corrections at `5eb44278` against `10491a7b` (C14b §3.2, §3.6, §3.7, §6, §16,
§17; G21 §4.3.3–§4.3.7, §4.7, §4.9–§4.14, §5, §6, §10–§13). **It is an AI review, not an independent human review, not PRD-7 and not an
acceptance.** Result: 0 blocking, 3 material, 7 minor; it confirmed M1–M12 and m1–m13 above as landed (M7 and M8 incomplete, below). The
orchestrator's binding dispositions were applied exactly; the review recommended a mechanical landing check instead of a further review loop.
With them applied the design is **approved within owner-delegated authority (C-234)**; not implemented.

| Finding | Disposition (binding) | Fixed in this document | Implementation obligation (owning lane; AC) |
|---|---|---|---|
| **CM-1** switch-to-resolve window read the old digest; a benign crash became `RecoveryBlocked` | G21 finalize-marker pattern: the switch writes `catalog_finalized_operation_id`; while `Committed`, readers verify against the committed digest when the marker equals the committed operation id, else the previous digest, never both silently; recovery finalizes without operator action when the switched rows verify against the committed digest; `RecoveryBlocked` only when neither the staged nor the current rows verify | §3.7.2 steps 4–5 and state table, §3.7.3, §3.7.4, §4, §5, AC-25 | IO-06, IO-23 (L-AUTH, L-BE-CAT; AC-25) |
| **CM-2** bootstrap "Attested baseline" had no attestation | Empty-set heads registered without reading BusinessDb; `ORGANIZATION_DEFAULTS` (and `LIST_DEPENDENCY`/`OPTION_AFFINITY` with rows) trust-on-first-use only in Development/Test, provenance `TrustOnFirstUse`, recorded per environment; production: G21 §6 evidence comparison with two approvers or a recorded PRD-7 deviation (open production obligation; no production bootstrap in C14b); business worker's Authority workload identity; accepted only when no heads exist; idempotent; not bootstrapped → `CATALOG_INTEGRITY_UNVERIFIED`; "like G21's" removed | §3.7.6, §3.7.1, §4, §5, AC-20 | IO-07 (L-AUTH, L-BE-CAT; AC-20); production attestation → PRD-7 / production milestone |
| **X-1** contradictory state and provenance vocabulary; stale cross-references | One vocabulary `Prepared` → `Committed` → `Finalized`, `Abandoned`, `RecoveryBlocked`; provenance `Command`/`Attested`/`TrustOnFirstUse`; mapping table in both documents; deliberate pending-read divergence recorded; designer list content routed to G21 §4.12 option-list heads (unimplemented, residual) | §3.7 preamble (table and divergence), §3.7.1, §3.7.2, §4, §5; G21 §4.10 | IO-06 (L-AUTH; AC-25) |
| m-1 `FIELD_OPTION` read check scope and enforcement | Read condition only for forms whose rows the candidate changes relative to the Authority's committed body; the Authority enforces the published-snapshot limit for `create_record`-only callers; a commit after a revocation between prepare and commit is refused | §3.2 (a), §3.7.1, §3.7.2 steps 2–3, AC-28 | IO-01 (L-AUTH; AC-28) |
| m-2 unfenced business-only validations | Preferences, designer translations, list binding, publication default and required checks, export zone refuse with `CATALOG_POLICY_PENDING` while a validated head is `Committed` but not `Finalized`; residual race stated for all of them | §3.6, §3.7.2 state table, §3.7.3, §4, AC-11 | IO-24 (L-BE-CAT, L-BE-WRITE, export owner per IO-13; AC-11) |
| m-3 "neither listed nor counted" vs the orphan count | Exception for the organization's own policy-row count added | §3.2 (a) | IO-02 (AC-28) |
| m-4 cross-head invariant and M10 data | Invariant includes the Authority's current bodies of validated, unmoved heads; M10 runs against unverified published versions until G21 (availability-only residual) | §3.7.2 step 2, §4 | IO-05, IO-09 (L-AUTH, L-BE-CAT; AC-07, AC-11) |
| m-5 G21 "no outcome from BusinessDb rows" | G21 wording corrected; C14b recovery always abandons uncommitted operations (recorded in the X-1 divergence note) | §3.7 preamble, §3.7.4; G21 §4.3.3 | — (G21 text) |
| m-6 G21 draft crash | G21 only: staged draft bytes with a pending marker; TS-49 extended | — | G21 lane, PRD-7 |
| m-7 G21 enforcement relaxation | G21 only: refused for organizations created `Enforced`; production requires every organization `Enforced` | — | G21 lane, PRD-7 |

## 17. Implementation obligations (carried into the C14b implementation; none is implemented by this document)

| ID | Obligation | Owning lane | AC |
|---|---|---|---|
| IO-01 | Authority-checked `FIELD_OPTION` read condition (`design` ∪ `create_record`, direct user grants only) on list, prepare and commit, only for forms whose rows the candidate changes relative to the committed body; `create_record`-only callers limited to the current published version's options, enforced by the Authority against its registered `PublishedFieldEntry` snapshot; a commit after a revocation between prepare and commit refused; unreadable form id refused like a nonexistent one (re-review m-1) | L-AUTH, L-BE-CAT, L-WEB-ADMIN | AC-28 |
| IO-02 | Orphaned `FIELD_OPTION` restrictions stay effective; PG-044 shows only their count with guidance; changes audited | L-BE-CAT, L-WEB-ADMIN | AC-28 |
| IO-03 | `IncompatibleWithParent` only when the parent field is in the caller's projection | L-BE-WRITE | AC-18 |
| IO-04 | Head-key set of §3.7.1 (incl. organization-wide `FIELD_OPTION`) and the fence set of §3.7.3 for record and import commits | WP-A, L-AUTH, L-BE-WRITE | AC-11, AC-25 |
| IO-05 | Multi-head CAS: every command carries the expected revisions of every head it validated against; the Authority's cross-head default invariant covers the resulting bodies together with its current bodies of every validated, unmoved head (re-review m-4) | L-AUTH, L-BE-CAT | AC-11 |
| IO-06 | State machine (`Prepared` → `Committed` → `Finalized`, `Abandoned`, `RecoveryBlocked`; X-1 vocabulary), order, recovery (finalize from switched rows without operator action, CM-1), recovery lock, verify before change, Authority-computed digests over journaled bodies, operator reconciliation with step-up and two approvers; L-AUTH's own AI delta review before dependent lanes integrate | L-AUTH, L-BE-CAT | AC-02, AC-11, AC-25 |
| IO-07 | `BootstrapOrganizationCatalogueHeads` (business worker's Authority workload identity; accepted only when no heads exist; idempotent; before any catalogue validation); empty-set heads without reading BusinessDb; `ORGANIZATION_DEFAULTS` `TrustOnFirstUse` only in Development/Test, recorded per environment; production `Attested` path (G21 §6, two approvers) or PRD-7 deviation left as an open production obligation; every head at onboarding; not bootstrapped, unknown or absent head fails closed; bootstrap state read from the Authority (CM-2) | L-AUTH, L-BE-CAT, L-CONSOLE | AC-20, AC-23 |
| IO-08 | Designer translation and source-language save rules for disabled languages | L-BE-WRITE, L-WEB-PICK | AC-17 |
| IO-09 | `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION` check over every current published version, with the non-disclosing message for unreadable forms; documented as reading unverified published versions until G21-TA is implemented (availability-only residual, m-4) | L-BE-CAT | AC-07 |
| IO-10 | Onboarding country and editable preview with the §11 #48 content; locale-aware numeric input and 12h/24h tests | L-CONSOLE, L-WEB-PICK | AC-23, AC-24 |
| IO-11 | `cause` field on `unavailable_options` and `UnavailableOptionReference`; `CandidateBuilder.Carry` classifies held values by effective availability | WP-A, L-BE-WRITE | AC-05 |
| IO-12 | `catalogIntegrityUnverified` per type on record reads; statuses omitted for that type | WP-A, L-BE-WRITE | AC-02 |
| IO-13 | Import and export APIs refuse a disabled time zone server-side. **Ownership gap:** `Application/Features/Exports/**` is not in any lane of §10; the orchestrator assigns the export-side validation (proposed: L-BE-CAT) | L-BE-WRITE (imports); orchestrator to assign (exports) | AC-08 |
| IO-14 | Seed the L-REFDATA reference data (`6e4fef43`) unchanged; French names from the pinned sources; AI linguistic review of the listed judgement calls only | WP-A | AC-01, AC-22 |
| IO-15 | Record the C-233 §9 process (steps 1–10 or listed gaps; AI-labelled) | orchestrator / i18n QA lane | AC-22 |
| IO-16 | `top_level_choice_sort_order` on countries and regions (seed field `top_level_choice_order`) and its use by the top-level picker | WP-A, L-BE-CAT | AC-01, AC-12 |
| IO-17 | `mapping_source_name` (seed field `source_name`); context tiers from `zone.tab`-sourced mappings only | WP-A, L-BE-CAT | AC-12 |
| IO-18 | `optionDependency` placement validation at publish (same or descendant occurrence) | L-BE-WRITE | AC-13 |
| IO-19 | `LIST_DISABLED_BY_ORGANIZATION` on binding; bulk-update payload; optional PG-043 save reason | L-BE-WRITE, L-BE-CAT, L-WEB-ADMIN | AC-08, AC-10 |
| IO-20 | Migration grants (abandoned-candidate deletion only through the handler, or documented tombstones); global rows in the reference digest; `NULLS NOT DISTINCT`; PRD-5 RLS list | WP-A | AC-20 |
| IO-21 | Incidents to the independent intake with the `(organization, head key, head revision)` deduplication key | L-AUTH, L-BE-CAT | AC-02 |
| IO-22 | Targeted AI re-review of the amended §3.2, §3.6, §3.7 and §6 before this design PR is integrated — **done** (§16 "Targeted AI re-review (2026-12-02)"; corrections applied, landing checked mechanically) | orchestrator | — |
| IO-23 | Untrusted per-head finalize marker `catalog_finalized_operation_id` written in the switch transaction; marker-selected digest during `Committed` (never both silently); Authority finalize confirms the marker; crash-between-switch-and-finalize fault test (CM-1) | WP-A (table), L-AUTH, L-BE-CAT | AC-25 |
| IO-24 | Business-only checks (preferences, designer translations and source language, list binding, publication default and required checks, export zone) refuse with `CATALOG_POLICY_PENDING` while a validated head is `Committed` but not `Finalized`; residual race documented for all five (m-2) | L-BE-CAT, L-BE-WRITE, export owner per IO-13 | AC-11 |

## 18. Implementation record (C-236; 2026-12-02/03; Development/Test; not accepted)

**Status.** C14b is implemented in Development/Test on the integration branch `c14b/integration`, head `9c839b56` (signed), built from
`main` `e34f48f7` (this design) with `main` `edcbb1e4` (C-235) merged in. It was implemented by parallel AI lanes under the owner assignment
of 2026-12-02 (owner unavailable; autonomous work within that assignment) and verified by focused Stage B (release-testing authorization of
that assignment, C-131) and Playwright on an isolated security-test stack. **Every review named below is an AI review (fresh-context
Claude Code subagents). None is independent, none is human, none is a security assessment. Nothing here is a formal acceptance, a
production-readiness statement or a staging result.** Decisions taken during implementation are owner-delegated orchestrator decisions
(AI), recorded as such. Integration into `main` is pending the conditions of the assignment (§18.10 and C-236).

### 18.1 Scope delivered per work package and lane

Every IO-01…IO-24 obligation of §17 is implemented by the lane named there; IO-13's export side was assigned to L-BE-CAT; IO-22 was done at
design time. Commits are on `c14b/integration` (merge commits name the lanes).

| WP / lane | Delivered | Main commits |
|---|---|---|
| L-REFDATA | Seed sources, deterministic generator and validator; 2 regions, 19 countries, 102 divisions (CA 13, US 57, MX 32), 10 languages, 6 date and 7 number presets, 321 tzdb `2026f` zones, 93 sourced zone mappings, 12 global affinities; CLDR inheritance-marker fix; the 55 French overrides of the AI French review in the generator (byte-identical output) | `c8f7b35a`, `6e4fef43`, `1a012b7e`, `b481af8c` |
| WP-A1 (contracts) | Catalogue contracts, routes, handler interfaces, codes, audit actions, `en`/`fr` key skeletons; layout v3 `optionDependency` codec and projection | `7faf674d`, `e617f63b` |
| WP-A2 (schema) | Domain, EF mappings, migration `BusinessC14bOrganizationCatalogues`, grants, seeds, `reference-catalog/v1` encoder, compiled digests and vectors; seed regenerations after the CLDR fix and the French review | `f22ff9d2`, `a4c8d1de`, `615a6029`, `06b50dae`, `2a61bc8e` |
| L-AUTH (+ AUTH-BLOCK) | Twelve Authority heads, journaled bodies, Authority-computed `organization-catalog/v1` digests, `Prepared` → `Committed` → `Finalized` with `Abandoned`/`RecoveryBlocked`, multi-head CAS, single pending command, fences for record and import commits, `BootstrapOrganizationCatalogueHeads` (`TrustOnFirstUse` only in Development/Test), onboarding heads from the explicit country, `FIELD_OPTION` read check, incidents, dual-approved operator reconciliation, commit-time cycle check including global edges, `CrashAfterCatalogCommandCommit` (Testing only), blocks for `CHANGE_RECORD_MISSING` and `RECONCILIATION_UNVERIFIED`; migration `AuthorityC14bOrganizationCatalogueHeads` | `550868f7`, `864aec84`, `57dd951f`, `e6d7069c`, `ca49d03c`, `458e549b`, `b6fea44d`, `82d85189`, `f4612813`, `6a15f7f3`, `4c6033c6` |
| L-BE-CAT | Reference snapshot loader and digest verification, organization state provider and effective availability provider, ordering resolver and `effectiveOptions`/picker endpoints, policy, settings (head command), list configuration, dependency and affinity commands, preferences enforcement, export zone guard, recovery, impact counts, refusal audit, on-demand bootstrap, global-row guards (migration `BusinessC14bCatalogueGlobalRowGuards`), code catalogue entries | `a88b7d13`, `ee333fa3`, `af1e8e03`, `c38df034`, `b7f41626`, `f4bde90f`, `e34da07f`, `ea9f3e6c`, `dff8ac16` |
| L-BE-WRITE | Effective availability in `FieldValueCodec`/`CandidateBuilder`/shared edits (eligibility closure includes dependency parents), relational dependencies in records and imports, designer list binding and publication rules, D9-9b comparison, projection `availabilityStatus`/`cause`, search option status, worker-hosted recovery, preference impact counts | `cac8a7b5`, `762ff3ec`, `32dd15df`, `33e9bd40`, `ee8a3267`, `f7c3294e` |
| L-BE-FIX | Fixes of the AI backend and security reviews (§18.4): new-organization materialization, unknown commit outcome, recovery exit and reconciliation rebuild (migration `BusinessC14bCatalogueCanonicalRowIds`), deterministic idempotency, connection disposal, per-organization recovery isolation, verified-state cache, global lists only from the verified snapshot, readable-only impact counts, restore-to-draft language rule, one delete behaviour (migration `BusinessC14bCatalogueTenantForeignKeysRestrict`) | `41409b54`, `53b9a7bd`, `73cf19fb` |
| L-WEB-ADMIN | PG-044 catalogue and availability cards (bulk selection, preview, impact counts, field-option card, orphan count), PG-045 dependency editor and list configuration card, PG-043 catalogue-aware defaults, review fixes | `27c80955`, `85c376b7`, `943d196d`, `266c4cb0` |
| L-WEB-PICK (+ FE-SETTINGS) | Shared `CatalogOptionPicker`, availability formatting and strict locale numeric input (`packages/ui`), renderer availability markers, dependent selectors and list defaults, record, child-record and record-version pages, preferences notices, designer binding and PG-036 language availability, D9-9b display, search "No longer available" group, import/export zone pickers, coordinator refusal-replay rule, review fixes; settings save with `If-Match` and `Idempotency-Key` | `4e981d3d`, `e39c55d1`, `9b41022b`, `c7c6da1a`, `6fb545a9`, `6ba58eec`, `91c3fd35`, `3478e1bf`, `3d319823`, `c6799524`, `6d100479`, `57b03674`, `58f705bd`, `05f7a23a`, `6ae13c76` |
| L-CONSOLE | Platform Console onboarding country step, editable regional-defaults preview validated against the verified reference snapshot, defaults carried into the signed request | `87382a8e`, `bc0b5d61`, `bb43abfa`; Console image fix `c6738da3` |
| L-I18N-QA | C-233 automated checks M1 (English leak), M2 (glossary avoid terms), M3 (plurals), M7 (French header guard) | `14765c41` |
| L-FR-REVIEW | Canadian French AI linguistic review (§18.4, §18.7) | `56d66d49` |
| L-SB (+ SB-FIX, SB-FIX2) | Twelve C14b Stage B classes (55 tests at the final run), Stage B groups `catalogues`/`catalogue-integrity`, updated onboarding and preference classes; triage fixes | `00190496`, `d94f4d70`, `5702c8ec`, `f3f876c9`, `c3c929d7`, `a2ef121c`, `79262de0`, `4f91639f`, `822c0eb3`, `dd64c2a8`, `5ec1e3bf`, `7ce8e3ba`, `86ff4965`, `95e32fe2` |
| L-PW (+ PW-FIX) | Nine C14b Playwright specs (27 web tests, 3 Console tests) and their fixes | `394edb28`, `49692d01`, `8327d228`, `d112e931`, `e62f12ba`, `8a193b7e`, `3e2ab3b4`, `9c839b56` |
| L-PD1 (+ PD-2/PD-3) | Product defects found by Playwright and Stage B (§18.5) | `2198a8cd`, `d2ae17d3`, `ef5b33f5` |

### 18.2 Reuse versus new components

- **Reused:** C2 option lists evolved into the §4F list catalogue (OD-C14b-2 A; no second list store); `FieldValueCodec.ValidateOption`
  and `CandidateBuilder` (OPT-4G1 held-value scope rule preserved) and the shared-edit eligibility closure; the C13 import planner and
  executor; the C14 code-keyed error and presentation catalogues and fallback chain; the request coordinator and work-queue executor
  (PB-07); the existing Authority command, journal, independent intake and operator dual-approval patterns; the G21-designed finalize-marker
  and staged-candidate patterns; the Platform Console onboarding request and statement; the existing regional-settings and preferences
  screens (PG-043, preferences card).
- **New:** fifteen business tables (reference catalogues, policies, list configurations, dependencies, affinities, change records, settings
  candidates, reference names), three Authority tables (heads, head revisions, commands), the `reference-catalog/v1` and
  `organization-catalog/v1` canonical encodings with cross-language vectors (`trust_authority/*.test-vectors.json`,
  `docs/dynamic-forms/reference-catalog-format.md`), the organization state provider, PG-044 and PG-045 screens, `CatalogOptionPicker`
  (also used by PG-043) and the strict locale numeric parser.
- **Documented exception:** the Platform Console BFF references the pure `EnterpriseForms.Domain` assembly for the compiled reference
  catalogue only (architecture test limits it to `OnboardingDefaultsService`); the Console image therefore contains the Domain project
  (`c6738da3`). No business logic, data access or keys.

### 18.3 Migrations and reference data

| Database | Migration | Content |
|---|---|---|
| Business | `20261202122504_BusinessC14bOrganizationCatalogues` | 15 tables: `geographic_regions`, `countries`, `administrative_divisions`, `time_zone_catalog`, `time_zone_geographic_mappings`, `supported_languages`, `date_format_presets`, `number_format_presets`, `reference_catalog_names`, `organization_catalog_option_policies`, `organization_list_configurations`, `list_option_dependencies`, `option_geographic_affinities`, `organization_catalog_changes`, `organization_setting_candidates`; global-list columns on `option_lists`; seeds; grants; guards |
| Business | `20261202190000_BusinessC14bCatalogueGlobalRowGuards` | Schema-owned guards: no role but the table owner writes a global (null-tenant) list, item, dependency or affinity (m12); SQL only |
| Business | `20261202233028_BusinessC14bCatalogueCanonicalRowIds` | Canonical identifier columns so a rebuild from an Authority body stages fresh row versions (backend review B-3) |
| Business | `20261203025419_BusinessC14bCatalogueTenantForeignKeysRestrict` | One delete behaviour (`RESTRICT`) for the catalogue tenant foreign keys (backend review minor) |
| Authority | `20261202230926_AuthorityC14bOrganizationCatalogueHeads` | `organization_catalog_heads`, `organization_catalog_head_revisions`, `organization_catalog_commands` with state-machine and immutability guards |

**Reference data provenance** (`src/backend/EnterpriseForms.Infrastructure/Features/Organizations/ReferenceData/PROVENANCE.md`): IANA tz
database `2026f` (`zone.tab`, `zone1970.tab`; SHA-256 recorded; public domain); Unicode CLDR `release-49` (subdivision and main `en`, `fr`,
`fr_CA` files; SHA-256 recorded; Unicode License v3 attribution); official Government of Canada French names of the provinces and
territories (transcribed by hand); keys, codes and sort orders transcribed from `RegionalCatalog` (`2026.11.1`). The AI French review
changed 55 French names (49 time zones, 6 date presets); they are kept as an override table in the generator so the seed stays
reproducible. `validate_reference_data.py` checks codes, counts and markers. Context tiers use `zone.tab`-sourced mappings only (m9). No raw
downloads are committed.

### 18.4 AI reviews and their dispositions

All are fresh-context, read-only Claude Code AI reviews; none ran code unless stated; none is independent or human.

| Review (record) | Subject | Result | Disposition |
|---|---|---|---|
| G21 design review | G21 design at `919b6394` | 3 blocking, 7 material, 10 minor | All dispositioned in the G21 design (C-234 addendum); principles applied to §3.7 |
| C14b WP-0 delta review | this design at `10491a7b` | 0 / 12 / 13 | §16 |
| Targeted re-review | both designs at `5eb44278` | 0 / 3 / 7 | §16 |
| C-191 B1 verification (AI analysis) | implemented C-191 attestation | Claim correct; undeclared instance of the OD-3/G21 residual, Low; not a new material vulnerability | Documented by C-235 |
| C14 residuals code review | `fix/c14-residuals` (C-235) | 1 / 1 / 6 | Recorded in C14 WP-0 §18.10 (not C14b) |
| L-AUTH security review | Authority lane at `ca49d03c` | 0 / 5 / 12 | M-1…M-4 and minors fixed (`b6fea44d`; m-12 global-edge cycle check `f4612813`); M-5 (real database) answered by Stage B `C14bAuthorityCatalogueProtocolTests` on a real AuthorityDb (11/11 at the final run) |
| C14b security review | integration at `601a07f9` | 0 / 3 / 8 | M-1 readable-only impact counts, M-2 business refusal audit, M-3 restore-to-draft language rule fixed (`dff8ac16`, `73cf19fb`); m-4 deleted change record fixed (`6a15f7f3`); m-6 (recovery enumerates organizations from BusinessDb) and m-7 (any member can read organization-list content through `/lists/{id}/options`) recorded as residual and accepted widening; remaining minors fixed per the lane report |
| C14b backend and database review | integration at `601a07f9` | 3 / 6 / 13 | B-1…B-3 and M-1…M-5 fixed (`dff8ac16`, `73cf19fb`, `6a15f7f3`, `4c6033c6`); M-6 (nothing on real PostgreSQL) answered by Stage B b1–b3; minors fixed or recorded (Authority JSON columns not changed to `jsonb`; deterministic UUID version 8 identifiers, §18.9) |
| C14b frontend review | integration at `3f9e55cf` | 1 / 7 / 14 | B-1 (unparsable numeric text) fixed `57b03674`; M-1, M-7 and minors fixed `58f705bd`, `05f7a23a`; M-2…M-6 fixed `266c4cb0`; settings `Idempotency-Key` fixed `6ae13c76`; Console adapter duplication recorded |
| Canadian French linguistic review (L-FR-REVIEW; C-233) | French strings and reference names at `601a07f9` | 46 French values changed in 11 catalogues, 55 reference names, 3 earlier QA findings resolved, 2 test-blocked corrections recommended, 8 residual uncertainties | Applied (`56d66d49`); the 2 test-blocked corrections applied later with their tests by the screen lanes; stale allowlist entries removed; uncertainties recorded (§18.9). AI-reviewed, not human-certified |

### 18.5 Product defects found by Stage B and Playwright, and their fixes

| Found by | Defect | Fix |
|---|---|---|
| L-SB authoring (before any run) | Missing on-demand bootstrap; recovery without a change record did not block; no row rebuild after reconciliation; null-tenant global rows unguarded; pre-check refusals unaudited | `dff8ac16` |
| Stage B attempt at `66f9c735` | Platform Console image lacked the Domain project (every class failed at stack build) | `c6738da3` (documented exception, §18.2) |
| Stage B b1 (four product defects) | (1) the verified-state cache deferred hostile-write detection by up to its 2-minute lifetime; (2) import approval re-planned with designer-only availability, so a dry run with a disabled option never matched its digest (`DRY_RUN_STALE`); (3) the `FIELD_OPTION` pre-check limited designers to the current published version; (4) imported content commits were not fenced on `TIME_ZONE` | (1)–(3) `5ec1e3bf` (cache reuse bound to a row-set stamp); (4) `7ce8e3ba` |
| AI backend review B-3 and security m-4, decided by the orchestrator | A `Committed` command whose change record is missing, or whose reconciliation rebuild still shows the previous digest, stayed `Committed` | Blocks with `CHANGE_RECORD_MISSING` (`6a15f7f3`) and `RECONCILIATION_UNVERIFIED` (`4c6033c6`) |
| Playwright (PD-1) | Re-saving or reordering dependencies wedged `LIST_DEPENDENCY`: the switch superseded and activated in one `SaveChanges`, a partial unique index failed when activation ran first, the failure was mapped to `CATALOG_POLICY_PENDING` and recovery retried forever | Two-phase switch (supersede, flush, activate) for all four headed tables; store-error classification; recovery blocks after 3 deterministic switch failures (`SWITCH_FAILED`) (`2198a8cd`) |
| PD-1 follow-up | A blocked change kept its staged rows and retirement marks, so the operator reconciliation rebuild collided | Rows tombstoned and marks released when the Authority confirms the block; `SWITCH_FAILED` named in the Authority summary (`d2ae17d3`) |
| Playwright (PD-2) | Built-in list names shown in English in the French interface | `globalListKey` with localized names (`ef5b33f5`) |
| Playwright (PD-3) | The Console onboarding request page did not show the confirmed regional defaults | Shown from the signed statement (`ef5b33f5`) |

Test defects (eleven in b1, four in b2, and Playwright selector and timing issues) were corrected in the test commits of §18.1; none
changed an assertion's intent. **Pre-existing defect found, not fixed:** the Authority platform-journal replay hits an EF identity
conflict in `AuthorityStore.cs` (reported by L-SB-FIX; outside C14b; for the owner).

### 18.6 Verification evidence (executed; Development/Test security-test stack)

**Stage B** (focused classes, `-Class`, serial, one stack):

| Run | Head | Result |
|---|---|---|
| Attempt | `66f9c735` | Stack build failed (Console image) — fixed `c6738da3` |
| b1 (fresh) | `c6738da3` | Platform Console 7/7; C14b 33/53 (20 failing tests: 4 product defects, 11 test defects; several failures shared a cause) |
| Triage reruns (bounded, reused stack) | `5ec1e3bf`…`7ce8e3ba` | Every C14b class passed on its latest rerun; Platform Console 0/7 on the reused stack (`PLATFORM_JOURNAL_BEHIND_ARCHIVE` after rebuilds; passes on fresh stacks) |
| b2 (fresh; 31 classes) | `7ce8e3ba` | Platform Console 7/7; C14b 52/53; 18 regression classes 71/74. The 4 failures were test defects (attacker SQL command line too long; global lists now listed; two stale "C13 migrations last" assertions), fixed in `86ff4965`; reruns Hostile 11/11, Dropdown 3/3, C13ImportUpgrade 1/1, C13ImportMigration 5/5 |
| PD-1 lane (reused stack) | `2198a8cd`/`d2ae17d3` | Protocol 10/10 then 11/11, Availability 6/6, DependentMapping 4/4 (new reorder/re-save test), Hostile 11/11; full contract suite (lane run at `2198a8cd`) 2,115 passed, 0 failed, 12 skipped |
| **b3 (fresh) — final** | **`d2ae17d3`** | **All green: Platform Console 7/7; all 12 C14b classes 55/55 (Migration 4, Protocol 11, Availability 6, WritePath 5, DependentMapping 4, PolicyRace 5, TenantIsolation 2, Authorization 3, Hostile 11, VersionComparison 1, LanguageAvailability 2, Performance 1); OrganizationOnboarding 6/6; Dropdown 3/3; OptionAvailabilityCorrection 2/2; RegionalPreferences 3/3 (76/76)** |

The other b2 regression classes (C13 import, C14 localization, RecordRestore, FieldSearchExecution, version comparison) were not rerun
after `7ce8e3ba`; their latest evidence is b2 (and the `86ff4965` reruns).

**Playwright** (`E2E_PORT` 5202; isolation guard verified the security-test stack each time):

| Run | Result |
|---|---|
| PW-FIX round (before PD-1…PD-3) | C14b web 23/27 (2 failed, 2 not run); Console C14b 2/3; **C14 language specs 113 passed, 1 skipped (114)**; full Console suite 64/66 (1 environment failure in a `docker compose config` call; 1 AC-23 failure = PD-3, fixed) |
| Final C14b web at `d2ae17d3` | 25 passed, 1 failed (the dependencies spec looked for the wrong catalogue key: test defect), 1 did not run (same serial spec) |
| Dependencies spec after `9c839b56` | 4/4 passed — so all 27 C14b web tests passed on their latest run |
| Final Console C14b at `d2ae17d3` | 3/3 passed |

The full Console suite rerun after PD-3 is recorded in §18.6 (b4). The English regression cycle is §18.10.

**Gates:** combined gate at `084d007c`: build, no OpenAPI or client drift, architecture 294/294, focused contract 861/861, type check, e2e
type check, spelling pass; lint 1 error (fixed); vitest 1,350/1,351 (an intermittent `PeopleDirectoryPage` cancel test, 22/22 when run
alone). Combined gate at `387b0e50`: **all green** — build with 0 errors, no OpenAPI or generated-client drift, architecture 295/295,
focused contract 869/869, type check, lint, vitest 185 files / 1,380 tests, e2e type check, Canadian spelling (35 files, 119 variants).
Lanes after `387b0e50` (BE-FIX, AUTH-BLOCK, FE-SETTINGS, SB-FIX, PD-1…PD-3) ran their own targeted .NET and vitest suites (lane reports);
**a full combined gate on the final head `9c839b56` is not evidenced in the run records** and is an integration condition.

**Final evidence round b4 (orchestrator, `46a53dd1`, images rebuilt; after PD-1/PD-2/PD-3, the blocked-change release, the hosted-CI
fixes and the regression expectation updates):** Stage B `C13ImportDryRunTests` 8/8, `C13ImportExecutionRecoveryTests` 5/5,
`C13ImportConcurrencyAndPacingTests` 2/2, `RecordRestoreTests` 11/11, `FieldSearchExecutionTests` 15/15, `PlatformConsoleStackTests` 7/7;
the full Platform Console Playwright suite **66/66** (including the PD-3 onboarding request page). Every first run passed.

**Hosted CI on PR #113** caught three issues the local gates did not cover, all fixed (`c8a33c90`, `46a53dd1`): a CodeQL high alert
(js/polynomial-redos in `packages/ui` `sameInvariantNumber`, introduced by C14b; replaced by a linear parse), drift of the Platform
Console generated client, and the Stage B group guard (a helper file under `Tests/`). The final combined gate is recorded in C-236.

**Performance (AC-27)** — `C14bPerformanceMeasurementTests` at `d2ae17d3`, verification enabled, one client, warm-up excluded:
`GET catalog/time-zones` n=40 p95 24.9 ms; `GET lists/{id}/options?parent` n=40 p95 13.8 ms; `GET policies TIME_ZONE` n=40 p95 67.6 ms;
`PATCH record` (option fields) n=20 p50 603.9 ms, p95 664.1 ms, p99 769.2 ms. All below the PB-09 2 s objectives on this stack.

### 18.7 C-233 §9 language process record (AC-22)

| Step | Done | Evidence |
|---|---|---|
| 1 Canadian French AI review | Yes | L-FR-REVIEW (§18.4) |
| 2 Glossary-consistency AI review | Yes, **inside the same AI review**, not as a separate review (gap against §9's "separate") | L-FR-REVIEW §2 method step 3 |
| 3 Key completeness | Yes (automated) | `catalogQuality.test.ts`, catalogue parity; vitest 1,380/1,380 at `387b0e50` |
| 4 Interpolation parameters | Yes (automated) | same suite; `parameters.test.ts` |
| 5 Canadian spelling | Yes (automated) | `check_canadian_spelling.py` |
| 6 English leak in French | Yes (automated, M1) | `14765c41` |
| 7 Plurals and regional formatting | Yes (automated, M3; no French `many` by product design) | `catalogQuality`, `formatting.c14b.test.ts` |
| 8 English and French browser checks | Yes | Playwright `c14b-historical-values` (en, fr), `c14b-accessibility` (en, fr), C14 language specs |
| 9 Accessible names and `lang` | Partly: `<html lang>` and no other-language text checked in both languages; accessible names of toggles; `dir` not applicable to `en`/`fr` | `c14b-accessibility.spec.ts` |
| 10 Security, privacy and authorization terminology | Yes | L-FR-REVIEW §6 |

Assurance level: AI-reviewed plus automated checks; not human-certified (C-233).

### 18.8 Acceptance criteria reconciliation

Classification is strict and refers to Development/Test evidence on the named heads. "Fully verified" means every element of the criterion
was executed and passed in Development/Test; it does not mean accepted, staged, independently validated or production-ready, all of which
remain outstanding for every criterion. A full CI-equivalent gate on the final head and hosted CI remain integration conditions for every
row.

| AC | Binding requirement | Implementation | Automated tests | Executed evidence | Result | Remaining limitation | Classification |
|---|---|---|---|---|---|---|---|
| 01 | §4F geography and reference tables; §11 #49; OD-1 A | `ReferenceData/*.json`, `BusinessC14bOrganizationCatalogues` seed, `reference-catalog/v1` | Stage B `C14bMigrationTests`; contract `C14bReferenceCatalogDigestTests`; architecture `C14bCatalogueSchemaTests`; `validate_reference_data.py` | b3 Migration 4/4; gate `387b0e50` | Pass | French names AI-reviewed (not human-certified); Government of Canada names transcribed by hand | Fully verified |
| 02 | §4L/§4M fail closed; §3.7.5; m3; m13 | state provider, `CatalogueRebuild`, Authority reconciliation service | Stage B `C14bHostileCatalogueTests`, `C14bAuthorityCatalogueProtocolTests` (reverted committed change, released blocked rows); contract `C14bCatalogueTests`, `C14bSearchProjectionAndHostingTests` | b3 Hostile 11/11, Protocol 11/11 | Pass | `catalogIntegrityUnverified` on a record read under a blocked head is asserted in contract tests only, not on the stack; operator reconciliation executes only in Development/Test (`OPERATOR_DUAL_CONTROL_UNAVAILABLE` elsewhere); §4 residuals demonstrated, not closed | Partially verified |
| 03 | §4G scenario 1 | availability provider, ordering resolver, PG-044 | Stage B `Scenario1And2…`; Playwright `c14b-catalogues-admin` (Ontario); vitest `CatalogOptionPicker`, `RegionalPreferencesCard.c14b` | b3 Availability 6/6; final Playwright | Pass | — | Fully verified |
| 04 | §4G scenario 2; tenant isolation | as 03 | Stage B `Scenario1And2…`, `C14bTenantIsolationTests` | b3 6/6, 2/2 | Pass | — | Fully verified |
| 05 | §4G scenario 3; m2 | projection `availabilityStatus` and `cause`; renderer marker | Stage B `Scenario3To5…`; contract `C14bWritePathAvailabilityTests`; vitest `EditRecordPage.c14b`, `recordModel.c14b`, `catalog.c14b`; Playwright `c14b-historical-values` (en, fr) | b3 6/6; final Playwright | Pass | — | Fully verified |
| 06 | §4G scenarios 4–5; OPT-4G1 scope | `FieldValueCodec`, `CandidateBuilder` | Stage B `Scenario3To5…`, `C14bWritePathTests`; Playwright historical values | b3 6/6, 5/5 | Pass | — | Fully verified |
| 07 | §4G scenario 6; M10 | Authority default and fallback invariants; `CatalogueValidation` | Stage B `Scenario6…`, `ARequiredFieldOfAnUnreadableForm…`, Protocol multi-head; Authority `DisablingADefaultNeedsItsReplacement…`; contract domain rules; Playwright default and English tests | b3; final Playwright | Pass | M10 reads unverified published versions until G21-TA (availability-only residual) | Fully verified |
| 08 | §4G scenario 7; §4C; m5; m11 | every write path, export zone guard, designer binding, preferences | Stage B `C14bWritePathTests` (5), `Scenario7…`; contract `ExportZoneGuard…`, `PreferencesRefuseHeldDisabled…`; vitest `NewChildRecordPage.c14b`, `RegionalPreferencesCard.c14b`, `formatting.c14b`; Playwright `c14b-preferences` (2) | b3 5/5, 6/6; final Playwright | Pass on every tested path | Preference saves and the other business-only checks are not Authority-fenced: a change committed between their check and commit is not refused (stated residual, OD-C14b-4 A); `user_preferences` unsigned (demonstrated) | Partially verified |
| 09 | §4G scenario 8 | — | Stage B `Scenario8…`; Playwright re-enable tests | b3; final Playwright | Pass | — | Fully verified |
| 10 | §4G scenario 9; §11 #47 | executor audit and refusal audit; `If-Match`, `Idempotency-Key` | Stage B `Scenario9…`; contract `RefusedCatalogueCommandsAreAuditedAsRefusalsWithCodesOnly`, `AuditExplorerTests`; Playwright conflict prompt | b3; final Playwright | Pass | Lane L-GAPS (C-236) added contract `C14bCatalogueAuditExplorerTests`, which reads the catalogue commands' events (including Denied) back through the explorer list and detail handlers (tenant-scoped, ordered, ids/codes/counts only, reason withheld; the affinity event is rendered from a synthetic row); no Stage B or browser run of the explorer over catalogue events | Partially verified |
| 11 | §3.7.2–§3.7.3; M6; M7; m-2 | Authority fence, multi-head CAS, single pending | Stage B `C14bPolicyRaceTests` (5), Protocol; Authority `OrganizationCatalogHeadTests` (21) | b3 5/5, 11/11 | Pass | The instant between a business-only check and its commit is not deterministically reproducible; only the pending-state refusals are tested | Fully verified |
| 12 | §4F ordering; m8; m9 | ordering resolver, `top_level_choice_sort_order`, `mapping_source_name` | contract `OrderingAndCursorsFollowTheRule`, `CanadianZonesComeFirstFromZoneTabOnly…`; Stage B `Scenario1And2…`, Migration, TenantIsolation; Console `OnboardingDefaultsTests` | b3; contract gate | Pass | — | Fully verified |
| 13 | §4F dependent selectors; m10 | layout v3 `optionDependency`, publish placement check, renderer | Stage B `C14bDependentMappingTests` (4), `C14bWritePathTests`; contract `C14bLayoutOptionDependencyTests`, `C14bDesignerAndImportAvailabilityTests`; vitest `catalog.c14b`; Playwright `c14b-dependencies` (4) | b3 4/4; Playwright 4/4 after `9c839b56` | Pass | — | Fully verified |
| 14 | tenant safety of dependencies and affinities | domain rules; Authority cycle check incl. global edges | Stage B `CrossTenantReferences…`; contract dependency-scope and cycle tests; Authority tests | b3 2/2 | Pass | — | Fully verified |
| 15 | §4F role limits; §4B | SpiceDB permissions; Authority owner check | Stage B `OnlyTheOrganizationOwner…`; Authority `OnlyOrganizationOwnersMayChangeCatalogues…`, `OrganizationSettingsPermissionTests` | b3 3/3 | Pass | Provider step-up for catalogue administration not exercised (PRD-1) | Fully verified |
| 16 | D9-9b | designer comparison and publish impact | Stage B `C14bVersionComparisonTests`; contract `C14bDesignerAndImportAvailabilityTests`; vitest `comparison.c14b` | b3 1/1 | Pass | — | Fully verified |
| 17 | M9; OD-6 A | designer translation, source-language and restore rules | Stage B `C14bLanguageAvailabilityTests` (2); contract restore-to-draft tests; vitest `catalog.c14b`; Playwright `c14b-languages` | b3 2/2; final Playwright | Pass | — | Fully verified |
| 18 | invariant 5; §3.8; M4; D9-4 | `FormReadability`, projection rules | Stage B `AContributorIsBlocked…`, Authorization, TenantIsolation; contract `C14bBackendFixTests` (readable-only counts), `C14bSearchProjectionAndHostingTests` | b3 | Pass | Record-reference impact counts are not produced (deferred, §18.9) | Fully verified |
| 19 | §4G "does not rewrite stored data" | — | Stage B stored-state fingerprint in `Scenario3To5`, `Scenario8`, DependentMapping, Hostile; Playwright re-enable | b3 | Pass | — | Fully verified |
| 20 | M8; CM-2; m12 | four business migrations and one Authority migration; bootstrap; grants and guards | Stage B `C14bMigrationTests` (incl. upgrade from `main` `919b6394`), `BootstrapRegistersTheTwelveHeads…`; Authority bootstrap tests incl. `TrustOnFirstUseBootstrapIsRefusedOutsideDevelopmentAndTesting`; architecture schema and naming tests | b3 4/4, 11/11 | Pass in Development/Test | The production `Attested` bootstrap (G21 §6, two approvers) or a recorded PRD-7 deviation is not implemented or exercised; no production bootstrap performed; RLS on the new tables (PRD-5) | Production verification outstanding |
| 21 | PB-14; WCAG 2.2 AA | PG-043, PG-044, PG-045 | vitest axe in jsdom (organization and preference cards and pages); Playwright `c14b-accessibility` (3 pages × en/fr at 1440/768/320 px and 200%/400% equivalents, keyboard picker, card toggles and refresh) and keyboard bulk selection | final Playwright | Pass (automated) | Zoom emulated by equivalent viewports, not browser zoom; the PG-045 listbox can extend past the viewport at 200%/400% (reachable by keyboard; manual check); NVDA and VoiceOver not done (C19) | Manual verification outstanding |
| 22 | C-229; C-233 §9 | `en`/`fr` catalogues; spelling list | vitest `catalogQuality` (parity, M1, M2, M3, M7); spelling check | gate `387b0e50`; §18.7 | Pass | AI-reviewed, not human-certified; step 2 not a separate review | Fully verified |
| 23 | §2.1; §11 #48; OD-8 A | Console onboarding defaults; Authority onboarding heads | Console `OnboardingDefaultsTests` (8), `OrganizationOnboarding.test.tsx`; Stage B `OrganizationOnboardingStackTests` (twelve heads); Authority `OnboardingRegistersTheInitialHeads…`; Playwright Console `c14b-onboarding-country` (3) | b3 6/6; final Console 3/3 | Pass | Full Console suite not rerun after PD-3 | Fully verified |
| 24 | §11 #44; OD-7 A | strict locale numeric parser; numeric control | vitest `formatting.c14b`, `catalog.c14b`; Playwright `c14b-numeric-input` (2) | final Playwright | Pass | — | Fully verified |
| 25 | §3.7; CM-1; X-1 | Authority heads, journal, digests; finalize marker; recovery | integrity `OrganizationCatalogV1VectorTests`, `verify_organization_catalog_vectors.py`; Stage B Protocol (crash windows, forged marker, reverted change), Hostile (staged candidate); Authority head tests; contract `C14bSwitchOrderingTests`, `C14bCatalogueTests` | b3 11/11, 11/11 | Pass | Recovery inventory documented (C-236, `trust_authority/COORDINATED_DISASTER_RECOVERY.md` section 14 and the operator runbook; design only, no recovery drill executed); the recovery lock is exercised only indirectly; the Authority-side crash is simulated by driving prepare and commit directly | Partially verified |
| 26 | §4F default precedence | renderer list default | Stage B `TheOrganizationListDefault…`; vitest `catalog.c14b`; Playwright dependencies | b3; Playwright 4/4 | Pass | — | Fully verified |
| 27 | ADR-PB-009 | state cache, one batched head read | Stage B `C14bPerformanceMeasurementTests` | b3 1/1; figures in §18.6 | Pass for the measured scenarios | One client, 20–40 samples, Development/Test stack, no PB-09 load envelope; import execution and policy commands not measured | Staging verification outstanding |
| 28 | OD-9 C; M1–M3; m-1 | Authority `FIELD_OPTION` read check; `FormReadability`; PG-044 field-options card | Stage B `FieldOptionOverlays…`; Authority `FieldOptionRestrictionsNeedADirectGrant…`, `ARevocationBetweenPrepareAndCommitRefusesTheCommit`; contract `FieldOptionOverlaysFollowTheOd9cBoundary`; domain `AnOrganizationOverlayCanNeverEnableADesignerDeactivatedOption`; Playwright `c14b-field-option-boundary` | b3 3/3; final Playwright | Pass | "Same timing class" is implemented (one Authority read for nonexistent ids) but not measured | Partially verified |

**Counts:** Fully verified 20 (01, 03–07, 09, 11–19, 22–24, 26); Partially verified 5 (02, 08, 10, 25, 28); Manual verification outstanding
1 (21); Staging verification outstanding 1 (27); Production verification outstanding 1 (20); Approved deferred obligation 0; Unexecuted 0;
Failed 0.

### 18.9 Remaining obligations

1. **G21 implementation and PRD-7:** `field_options` and C2 list content stay unsigned until G21-TC (a DBA can escape a `LIST_OPTION` or
   `FIELD_OPTION` disable for new writes; demonstrated by `StatedResiduals…`); the option-list template gap; M10 reads unverified published
   versions until G21-TA. PRD-7 independent review of G21 and of §3.7 as implemented.
2. **`user_preferences` unsigned:** stated residual (§4); G21 as designed does not cover it; owner to assign a closing milestone.
3. **Production attested bootstrap** (G21 §6 evidence comparison with two distinct approvers) or a recorded PRD-7 deviation; no production
   bootstrap was performed.
4. **PRD-5:** RLS for the fifteen new business tables and the global rows (G08).
5. **G14:** catalogue heads and journal bodies are now listed in the recovery inventory (C-236; not drilled); operator reconciliation outside Development/Test needs the
   privileged identity model.
6. **PRD-1:** provider step-up for catalogue administration in staging and production.
7. **Business-only check race:** preferences, designer translations and source language, list binding, publication default and required
   checks, export zone — refused while pending, not fenced against a change committed in the instant between check and commit (stated).
8. **Authority per-form access:** the Authority offers no batched form-access read; `FormReadability` makes one call per form, in parallel
   (stated residual).
9. **Verified-state cache:** reuse for up to 2 minutes is bound to the head revision and digest and to a row-set stamp read from BusinessDb
   (primary keys and row versions); its change detection is only as strong as that stamp; any head change or row write is a miss.
10. **Deterministic UUID version 8 identifiers** for catalogue change ids and rebuilt row identifiers (the `CreateFormDefinition` precedent),
    a recorded deviation from the UUID v7 key convention.
11. **Console Domain exception** (§18.2).
12. **Approved deferred obligation (owner-delegated, AI):** record-reference impact counts (`RecordReferenceCount`) are not produced (D9-4
    discoverability verification cost); preference and form-binding counts are.
13. **Security m-6 and m-7** recorded as residual and accepted widening (§18.4).
14. **Pre-existing, not C14b:** G21-F-01 (a version-behaviour change needs only the design permission; owner finding, not fixed); the
    Authority platform-journal replay EF identity conflict (§18.5).
15. **Accessibility:** PG-045 listbox overflow at 200%/400% zoom (manual check); real browser zoom; manual NVDA and VoiceOver (C19).
16. **French:** the 8 residual uncertainties of the AI French review (for example `Asia/Kolkata` as « Calcutta »; text-month date presets
    show English month abbreviations — a product question).
17. **Regression coverage:** C13, C14, RecordRestore and FieldSearchExecution Stage B classes not rerun after `7ce8e3ba`; the full Console
    Playwright suite not rerun after PD-3; full combined gate and hosted CI on the final head.
18. **Independent third-party security assessment, formal acceptance, staging and production validation** — none performed.

### 18.10 English regression cycle R1 (orchestrator; owner assignment of 2026-12-02 §18)

One controlled cycle started 2026-12-03 04:29 at `9c839b56` on the isolated `enterpriseforms-sectest` stack (images of `d2ae17d3`, b3):
61 spec files (every e2e spec except `c14b-*`, including the C14 language specs), seven chunks of ten, each spec exactly once,
`retries: 0`, a lock against duplicate runs, no API restarts, an infrastructure-signature pause rule (never triggered) and a database
connection sampler. Duration 79 minutes.

- **Result: 400 passed, 3 failed, 5 skipped, 5 did not run.** The 5 skipped are conditional gates (for example the two-organization case
  of AC-C14-25); the 5 that did not run are serial tests behind one of the failures.
- **All 3 failures classified as stale test expectations (C14b changed the product intentionally):** `dashboard.spec.ts` (Organization
  sidebar labels), `regional-preferences.spec.ts` (same list) and `organization-administration.spec.ts` (12 navigation icons) assert
  the pre-C14b Organization sidebar; C14b adds "Catalogues and Availability" and "Catalogue Dependencies" (PG-044, PG-045). The
  expectations were updated (`46a53dd1`), no assertion weakened; a targeted rerun of the three files passed **16/16** (including the 5
  tests that had not run).
- **Environment observation:** the Vite server logged one unhandled "RuntimeProvider is missing" error at 05:02 in chunk 2, at the
  moment the orchestrator merged French catalogue and test changes into the worktree the cycle was serving (hot module reload of the
  shared runtime module). No test failed from it and it did not recur.
- **Database connections:** sampled every 60 s; business 10 and Authority 9 client backends throughout, no idle-in-transaction and no
  long-idle growth: the PX-C14-1 disposal fix holds under the cycle.
- **Frontend changes merged during the cycle** were French catalogue values (glossary alignment) and tests only; the English pages under
  test were unaffected.
- **Single-run status:** the cycle itself did not pass in one run (3 stale expectations); after the expectation updates every affected
  file passed. No product regression was found.

### 18.10a Targeted AI re-review of the corrections and final fixes (2026-12-03)

One fresh-context Claude Code subagent (AI review; not independent) re-reviewed every Blocking and Material correction of the backend,
security, frontend and Authority AI reviews and the later corrections (PD-1, blocked-change release, row-set stamp, import approval,
designer restrictable options, TIME_ZONE fence, the three Authority block reasons, settings If-Match, linear number normalization).
**All earlier Blocking and Material findings were confirmed fixed.** It found one new **Material** defect introduced by a correction and
six Minor ones:

| Finding | Disposition (`04b707e9`, lane L-FINAL-FIX) |
|---|---|
| **N-1** recovery read rows and the change record in two snapshots; an API switch committing in between produced a false `CHANGE_RECORD_MISSING` block (head outage) | **Fixed:** the change state comes from the same snapshot as the rows; Registered → verify and finalize; Staged → the executor's switch; only a missing record takes the reconciliation path; the `RECONCILIATION_UNVERIFIED` variant (two worker replicas) re-reads one fresh snapshot. Orchestrator re-checked the diff. Interleaving contract tests |
| m-A identical concurrent requests collided on the deterministic change id | Fixed: the loser replays the winner's outcome (or `CATALOG_POLICY_PENDING`), never abandons it, no false incident |
| m-B row-set stamp does not cover `field_options`/`field_definitions`; stamp cost grows with history | **Recorded residual:** FIELD_OPTION tampering of designer data is detected at cache expiry (≤ 2 min), not on the next request; designer content unsigned until G21; follow-up: include referenced field-option `xmin` or never cache FIELD_OPTION, and limit the stamp to Effective/Staged rows (needs measurement) |
| m-C transient PostgreSQL server errors treated as deterministic | Fixed: classes 08, 53 and 57P01/02/03/05 are retryable; no incident, no SWITCH_FAILED count |
| m-D a store failure in the refusal audit hid the original 4xx; recovery-switched changes had no success audit | Fixed: original 4xx returned with a nonsensitive incident; success audit envelope stored at staging and emitted exactly once by the switch (new insert-only column `organization_catalog_changes.success_audit_entries_json`, migration `BusinessC14bCatalogueChangeSuccessAudit`) |
| m-E retryable rebuild failure re-blocked; a later-confirmed block never released its rows | Fixed: retried on the next pass; confirmed blocks released each pass |
| m-F settings re-materialization after a hostile delete of row and record raises no incident; settings route derives its key from the request digest (16-attempt ceiling) | **Recorded residual:** the restored state is the Authority's trusted body; follow-up: restrict materialization to the onboarding revision and report a mismatch otherwise; document the settings idempotency semantics |

Verification of the final fixes: Release build 0 warnings; full contract project 2129 passed, 0 failed, 12 environment-gated skips;
architecture 295/295; EF no pending model changes; Stage B (rebuilt stack) C14bAuthorityCatalogueProtocolTests 11/11,
C14bPolicyRaceTests 5/5, C14bHostileCatalogueTests 11/11, C14bDependentMappingTests 4/4, C14bWritePathTests 5/5. The final fresh-stack
Stage B run b5 at the integration head (`04b707e9`, fresh stack, images rebuilt): PlatformConsoleStackTests 7/7 and all twelve C14b classes 55/55 except one `C14bMigrationTests` timing race in the test (the 60 s recovery pass bootstrapped the organization while the test placed its pre-C14b rows — designed behaviour; the test now treats it as inconclusive like its earlier check, no assertion weakened); rerun 4/4.

### 18.11 What this record is not

Not a formal acceptance of C14b or of C10–C14; not an independent or human review; not a security assessment; not staging or production
evidence; not a production-readiness statement. The AI reviews and the owner-delegated decisions above are labelled as such.
