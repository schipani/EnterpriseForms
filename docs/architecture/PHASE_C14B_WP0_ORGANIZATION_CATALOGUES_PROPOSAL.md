# Phase C14b WP-0 — Organization Catalogues and Availability Policies

**Status (2026-12-02, C-232; amended C-234): OD-C14b-1…9 RESOLVED under owner-delegated authority (owner assignment of 2026-12-02 §4–§5;
§9 and §15); design approved within that delegated authority subject to the fresh-context AI delta review (§16); not implemented; not an
independent human review and not a formal acceptance.**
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
- **CLAUDE.md §11** #47, #48, #49, #50, #53, #54, #55 (owned by C14b; register rows dated 2026-12-02) and #44 if OD-C14b-7 A.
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
| G21 | `docs/security/G21_SIGNED_FORM_METADATA_DESIGN.md` §4.3.3, §4.9–§4.10 | Design only, open. §4.10 binds C14b's catalogue part in principle: one Authority head per `(organization, catalogue type key)`, monotonic revision, canonical digest `organization-catalog/v1`, changed only by an OrganizationOwner-authorized prepare/commit/resolve command, verified on every lookup and every save path that validates availability; global facts verified by the signed build |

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
   design or cross-tenant authority from catalogue management (OD-C14b-9 C: field-option policies only over forms the caller may
   already read; no new read).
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
| `geographic_regions` | `geographic_region_id`, `region_code` unique, `display_sort_order`, `is_region_active` | `NORTH_AMERICA`, `EUROPE`; Europe is a region, never a country |
| `countries` | `country_id`, `country_code` (ISO 3166-1 alpha-2) unique, `geographic_region_id`, `display_sort_order`, `is_country_active` | §4F top-level choices Canada, Europe (region), Mexico, United States in that order; European countries under Europe |
| `administrative_divisions` | `administrative_division_id`, `country_id`, `division_code` (ISO 3166-2) unique per country, `division_type_name` (`Province`, `Territory`, `State`, `FederalDistrict`, …), `display_sort_order`, `is_division_active` | All 13 Canadian provinces and territories (CA-AB, CA-BC, CA-MB, CA-NB, CA-NL, CA-NS, CA-NT, CA-NU, CA-ON, CA-PE, CA-QC, CA-SK, CA-YT), US states, DC and territories, Mexican states; European countries without subdivisions initially (extendable) |
| `reference_catalog_names` | `reference_catalog_name_id`, typed entry reference (region, country, division, time zone), `language_code`, `localized_display_name` | Seeded `en` and `fr` names (for example British Columbia / Colombie-Britannique, Newfoundland and Labrador / Terre-Neuve-et-Labrador); French names are AI-drafted and reviewed under the C-233 process (CANADIAN_LANGUAGE_STANDARD.md §9; no human French review; not human-certified); other languages fall back by the §4F chain; country names may also come from `Intl.DisplayNames`, subdivision names never do |
| `supported_languages` | `supported_language_id`, `language_code` (BCP 47) unique, `native_language_name`, `display_sort_order`, `is_interface_language`, `is_language_active` | The ten; `en` and `fr` interface languages; `FormLanguages.All` and the frontend list become generated from the same seed source |
| `time_zone_catalog` | `time_zone_catalog_id`, `iana_time_zone_id` unique, `time_zone_sort_order`, `is_time_zone_active` | Display name, offset and abbreviation computed for a reference instant at read time, never stored as identity |
| `time_zone_geographic_mappings` | `time_zone_geographic_mapping_id`, `time_zone_catalog_id`, `country_id` or `geographic_region_id` (exactly one), `mapping_sort_order` | Generated from the tzdb `zone1970.tab`/`zone.tab` country lists of a pinned, recorded tzdb version; a zone may map to several countries; no inference from `America/*` prefixes |
| `date_format_presets`, `number_format_presets` | `…_preset_id`, `…_preset_key` unique, `intl_locale_tag`, `preset_format_options_json`, `display_sort_order`, `is_preset_active` | Existing keys preserved |
| `option_geographic_affinities` (§4F) | `option_geographic_affinity_id`, typed entry reference (§3.2 types), `country_id` or `geographic_region_id`, `affinity_priority`, nullable `tenant_id` | Global rows (`tenant_id` null, seeded; for example `en-ca`/`fr-ca` number presets → Canada) and §4F "optional tenant-scoped override" rows (organization-administered, §3.2) |

- **Integrity — every consumer uses the verified snapshot.** The seed generator computes a canonical digest per table
  (`reference-catalog/v1`, G21 encoding rules: typed ids, codes, flags and sort orders; names in a separate digest over
  `reference_catalog_names`); the digests are compiled into the release. The server loads the global tables once into an immutable
  in-memory snapshot, recomputes the digests and compares them with the compiled ones; a mismatch fails closed for catalogue reads and every
  path that validates against them (`CATALOG_INTEGRITY_UNVERIFIED`, 503) and emits a nonsensitive security event. **No decision ever reads
  the live reference tables** (no SQL join against them for validation, ordering or availability): foreign keys exist only for referential
  integrity of stored identifiers; every lookup, ordering and validation uses the verified snapshot. A row changed by a hostile BusinessDb
  after load is therefore never served, and is detected at the next load.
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
  the caller may **already read** under existing form grants (use or design); forms the caller cannot read are neither listed nor counted,
  and a request naming one is refused exactly like a nonexistent id (no existence signal); (b) it requires `manage_organization_catalog` on
  the organization, checked by the Authority; (c) it can only **narrow**: effective availability = designer-active AND organization-enabled,
  so an overlay can never re-enable an option the designer deactivated (enabling such an option only removes the organization's own
  restriction; the designer's deactivation still applies); (d) published snapshots, `FieldOptionId`s, option keys and record values are
  never touched; (e) audited, `If-Match`/head-revision protected and Authority-headed (`FIELD_OPTION` head, §3.7) with the same recovery
  semantics as every other type; (f) it grants no form-design authority and no access to protected form metadata beyond what the existing
  read grant already shows. Options of forms the owner cannot read remain controlled by designers or through the lists they are bound to.
- **Organization defaults:** in `organization_settings` (country, region, zone, language, date, number) and in
  `organization_list_configurations` (`organization_list_configuration_id`, `tenant_id`, `option_list_id`, `default_option_list_item_id`,
  `is_list_enabled`, `list_configuration_revision`). `is_list_enabled = false` hides a list from new bindings and pickers but never erases
  per-option policies.
- **Effective availability** of an entry for an organization = globally active AND not disabled by the organization AND (for a field option)
  not deactivated by the designer AND (for a list-bound field option) its list item available AND parent-compatible where a dependency
  applies. Designer deactivation and organization disabling stay distinguishable (`reason`: `DESIGNER_DEACTIVATED` /
  `DISABLED_BY_ORGANIZATION`) for labels and audit, but share the one validator and the one error code `ORGANIZATION_OPTION_DISABLED` (the
  existing code; its `reason` parameter distinguishes the cause).
- **Mandatory non-empty catalogues:** at least one enabled country, time zone, date preset and number preset; `en` always enabled as the
  translation fallback (§4G "ideally require English enabled"); a policy batch that would leave a mandatory catalogue empty, or disable a
  configured organization default without replacing it in the same command, is refused (`CATALOG_WOULD_BE_EMPTY`,
  `ORGANIZATION_DEFAULT_DISABLED`).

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
  item; repeating groups resolve the parent in the same occurrence; conditional rules unchanged. A historical incompatible pair (stored before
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
`time_zone_geographic_mappings`, never from display text, IP address, browser location or `America/*` prefixes. Lists without geographic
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
| Imports (C13) | dry run and execution use the same validator (AC-C13-21); invalid parent/child combinations are row issues (`DEPENDENT_OPTION_INVALID`); the import interpretation time zone is chosen from enabled zones only; a policy change between dry run and execution is caught by the execution revalidation and the Authority commit fence (§3.7) |
| Form publication | default options must be effectively available (`DEFAULT_OPTION_INACTIVE` with reason); a required field whose every option is unavailable is refused (`REQUIRED_WITHOUT_ACTIVE_OPTION`); publish impact and comparison report organization-disabled options (D9-9b, §3.9); the snapshot freezes labels, never policy |
| Preferences (`/me/preferences`) | Explicit values must be enabled; because every PUT rewrites all four values, a still-held disabled Explicit value blocks the save until replaced (§4G "even when the user changed only another field"), with a per-setting field path; switching a setting away from Explicit is always allowed; `BrowserDefault` stored unchanged. Reads return each stored Explicit value with its `availabilityStatus`; a disabled one is shown as "Disabled by organization" with an instruction, and formatting uses the organization default meanwhile (the stored value is not changed) |
| Organization settings (PG-043) | defaults must be enabled and parent-consistent (region contains country); the save is an Authority-anchored command covering the defaults (§3.7); changing the country re-resolves tiers |
| Policy, default, dependency and affinity changes (PG-044/045) | Authority-anchored batch commands, atomic, revision-checked, audited; never touch stored values |
| System operations | reopen, archive, document and upload writes, protection migration, reconciliation: copy rows verbatim, no availability check (they do not edit values); a future background *edit* that sets values would use the validator with origin `System` and the same rule |
| Exports | values exported raw with ids and keys; the export time-zone picker offers enabled zones only; existing jobs unaffected |
| Search builder | per OD-C14b-5 |

**Availability in projections (§4G "explicit disabled/invalid status").** The authorized view and edit projections carry, for every stored
option value of a field inside the caller's projection, `availabilityStatus` (`Available`, `DisabledByOrganization`, `DeactivatedByDesigner`,
`IncompatibleWithParent`) — nothing for fields outside the projection. The renderer uses it (not the snapshot alone) for the marker and the
instruction, and maps `unavailable_options` refusals to field errors. Refusals list only fields in the caller's editable scope (as today);
the policy revision in errors is the caller's own organization's.

### 3.7 Integrity, concurrency and recovery (G21 §4.10 for organizations)

- **Heads cover only OrganizationOwner-administered rows.** One Authority head per `(organization, catalog_type_key)` plus one per
  `(organization, ORGANIZATION_DEFAULTS)`; monotonic revision and canonical digest (`organization-catalog/v1`, G21 encoding: typed ids,
  enabled flags, default ids, dependency, affinity and list-configuration rows; never display text). **Designer-edited list content** (C2
  items, labels, order) is **not** in these heads — it changes under `DesignForm` without an owner command and belongs to the G21
  form-metadata manifest (options section; open). Every change to a headed row is an Authority command: prepare → the business stages the
  candidate rows (invisible) → commit with the expected head revision(s) and the candidate digest → resolve; idempotent; one command may move
  several heads atomically (for example disabling a default and replacing it). The organization settings save becomes such a command on the
  `ORGANIZATION_DEFAULTS` head (it is a business-only write today). States `Registered`, `Abandoned` and `RecoveryBlocked` follow G21
  §4.3.3 (a candidate never becomes effective without a registered head; an abandoned candidate is removed by its own recorded command).
- **Replayable journal:** each command journals the canonical policy body (small) with its digest in the Authority security journal, so a
  restored BusinessDb can be reconciled from the journal (G14 item 2), never from a digest alone.
- **Verification:** every catalogue lookup and every validating save loads the organization's headed rows, recomputes the digest and compares
  it with the Authority head (one batched head read per request; the per-request cache is keyed by head revision, never a bare "valid" flag).
  Mismatch, unknown head or Authority unavailable → fail closed **for the affected catalogue type** (lookups of that type and saves that
  validate against it; other types and unrelated saves continue) with `CATALOG_INTEGRITY_UNVERIFIED` (503) and a security event; no silent
  repair. Budget (PB-09): one extra batched Authority round trip per request that validates availability, within the p95 targets (record
  write < 2 s, dashboard card < 2 s); measured in C14b verification.
- **Concurrency (OD-C14b-4 A):** the record content commit and the import execution commit — the two writes that already end in an Authority
  command — carry the head revisions they validated against; the Authority refuses the commit if a head advanced (`CATALOG_POLICY_CHANGED`,
  409, retryable after revalidation). Organization settings saves are themselves head commands (`If-Match` on the head revision, 428/412).
  **Preference saves remain business-only** (no Authority command exists for them; adding one is out of proportion for a display preference):
  they revalidate against a freshly verified head inside the save transaction; the residual is a concurrent policy change in the instant
  between validation and commit, after which the saved value is simply a held disabled value (shown as such, blocking the next save). This is
  stated, not hidden.
- **Caches:** the server snapshot is keyed by `(organization, type, head revision)`; client TanStack Query keys include the policy revision;
  a write carrying a stale revision is revalidated server-side (the client revision is advisory only).
- **Recovery:** heads and journal bodies join the G14/DR inventory (anti-rollback: a BusinessDb restored with older policy rows fails
  verification until reconciled from the journal by a recorded operator command; never by re-signing). Operator tooling is audited (PRD-5
  inventory addition).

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
  form bindings counted only for forms the owner may read (OD-C14b-9); member preference usage counted as organization administration data.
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
re-enabling restores them. `en` cannot be disabled; `fr` cannot be disabled while it is the organization's default language.

### 3.11 Frontend (feature `organizations`; C14 catalogues; `packages/ui` controls)

- **PG-044 `/app/organization/catalogs`** (the catalogued route is a stable identifier and is kept, C-229; English page title "Organization
  Catalogues and Availability"; French « Catalogues et disponibilité de l'organisation »). Sections, each an independently loading and
  refreshing card: regions and countries, subdivisions, time zones, languages, date formats, number formats, organization lists, and field
  options (per OD-C14b-9). Each: searchable list, enable/disable toggles with keyboard and bulk selection, filter by region/country, impact
  counts (§3.8), picker preview, audit reason, revision-conflict handling, "cannot disable the default" guidance.
- **PG-045 `/app/organization/catalogs/dependencies`:** country → subdivision and region → country views (global, read-only except
  availability), organization list dependency editor (create, update, remove, reorder), cycle and cross-list errors, preview of a dependent
  picker, disabled child options marked.
- **PG-043 (regional settings, existing):** region picker (`default_region_id`), enabled-only default pickers, server-ordered preview; the
  local re-sort removed.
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
which also registers the organization's initial `ORGANIZATION_DEFAULTS` head.

## 4. Security and privacy review

- Availability is organizational policy, not authorization; it can only narrow choices. A forged or replayed request, a stale cache, an
  import, a background edit, a nested group or a browser default cannot submit a disabled value through the application (server validation on
  every path; §3.6).
- **Hostile BusinessDb — what C14b detects:** a changed, inserted, deleted or rolled-back row of the global reference tables, of an
  organization's policies, defaults, dependencies, affinities or list configurations (digest mismatch against the compiled digest or the
  Authority head → fail closed for that type); a record or import commit validated against an older head (Authority fence).
- **What C14b does not detect (residual, stated):** `field_options` and C2 list content are unsigned until G21 is implemented (G21-TC; §4.9
  open). A DBA can re-point `field_options.option_list_item_id`, flip `field_options.is_active` or rewrite list items and so escape a
  `LIST_OPTION` or `FIELD_OPTION` disable for new writes; `user_preferences` is unsigned, so a DBA can store a disabled Explicit value
  directly (it is then shown as disabled on read, §3.6, and blocks the next save). A DBA can deny service (fail closed) and can read policy
  rows (not secret).
- No cross-tenant side channel: organization A's policies, counts and lists are never visible to B; global catalogues contain no tenant
  data; counts follow D9-4 (§3.8).
- Error texts are code-keyed (C14): no label, value or hidden field name in a refusal; `unavailable_options` and `availabilityStatus` stay
  inside the caller's projection; the contributor closure covers dependency parents.
- OrganizationOwner reads no design metadata beyond what its existing form read grants already show (OD-C14b-9 C); no record content.
- Audit carries ids, codes, counts and the owner's reason text (classified Internal; length-bounded, NFC, no markup); no record values.

## 5. Schema and API summary

- **Migration (one):** reference tables, names and seeds (§3.1; owner `Organizations`); `default_region_id` on `organization_settings`;
  `organization_catalog_option_policies`, `organization_list_configurations`, `option_geographic_affinities`, `list_option_dependencies`
  (owner `Organizations`); global-list support on `option_lists`/`option_list_items` (`list_scope_name`, nullable `tenant_id`, referenced
  geographic ids; EF owner stays `FormDesigner`); staged-candidate columns for headed rows; layout v3 `optionDependency` (additive). Grants:
  runtime insert/update on organization tables (no delete; candidates removed only by the recorded abandon command's owner path), no
  runtime write on reference tables. RLS joins the PRD-5 list (G08), as for every business table. Naming tests and the signed-column
  registry updated; `FEATURE_OWNERSHIP_MATRIX.md` updated (the catalogue endpoints move from `UserPreferences` to `Organizations`).
- **Authority:** catalogue head table and journal bodies, commands (prepare/commit/resolve, abandon), content-commit and import-commit fence
  fields, SpiceDB permissions, canonical digest vectors (`organization-catalog/v1` and `reference-catalog/v1`, cross-language).
- **Endpoints (`/api/v1`, generated clients):** `GET /catalog/{regions,countries,administrative-divisions?countryCode=,time-zones,languages,
  date-formats,number-formats}` (now `effectiveOptions` with policy revision; `organizationContext` kept for compatibility);
  `GET /lists/{optionListId}/options?parentOptionId=`; `GET/PUT /organization/catalog-options/{catalogTypeKey}/policies` and
  `POST /organization/catalog-options/bulk-update` (§4G routes under the existing `/organization` prefix);
  `GET/PUT /organization/list-dependencies`; `GET/PUT /organization/option-affinities`; `GET/PUT /organization/settings` (adds
  `defaultRegionId`; becomes head-anchored). Error codes added to the C14 catalogues: `CATALOG_INTEGRITY_UNVERIFIED`,
  `CATALOG_POLICY_CHANGED`, `CATALOG_WOULD_BE_EMPTY`, `ORGANIZATION_DEFAULT_DISABLED`, `DEPENDENCY_CYCLE`, `DEPENDENCY_SCOPE_INVALID`, plus
  reasons on `ORGANIZATION_OPTION_DISABLED`.

## 6. Acceptance criteria

| AC | Criterion | Verified by |
|---|---|---|
| AC-C14b-01 | Reference catalogues are relational, seeded with Canada, Europe (region), Mexico, United States; all 13 Canadian provinces and territories with ISO 3166-2 codes and `en`/`fr` names; US states; Mexican states; ten languages; zones with tzdb-derived mappings; presets; persisted sort orders | migration tests, contract, Stage B |
| AC-C14b-02 | A tampered, inserted, deleted or rolled-back reference row, policy row, default, dependency, affinity or list configuration fails closed for the affected type on lookup and save, emits a security event and is never served; reconciliation from the journal restores service | Stage B (hostile DBA), contract, Authority tests |
| AC-C14b-03 | An Ontario organization enables only `America/Toronto` and `America/Winnipeg`: future lookups show exactly those two, in database order; the default stays selected if valid (§4G scenario 1) | Stage B, Playwright |
| AC-C14b-04 | Another organization is unaffected; global catalogues unchanged (scenario 2) | Stage B |
| AC-C14b-05 | A saved disabled value keeps its stored value and historical label; the projection carries `availabilityStatus`; the renderer shows "Disabled by organization", not selectable (scenario 3) | Stage B, vitest, Playwright |
| AC-C14b-06 | Saving an editable entity holding a disabled value in the effective scope is refused with field path, historical option id and `ORGANIZATION_OPTION_DISABLED`, nothing changed; an unrelated-field change still fails; invisible out-of-scope values do not block (scenarios 4, 5) | contract, Stage B |
| AC-C14b-07 | Disabling a default requires atomic replacement; mandatory catalogues cannot become empty; `en` stays enabled (scenario 6) | contract, Stage B |
| AC-C14b-08 | Forged ids, stale caches, imports, nested and repeating groups, related child records, dependent selections, restores and preferences cannot submit a disabled value; `BrowserDefault` and a disabled Explicit preference show the notice and the organization default without changing the stored mode or value (scenario 7) | contract, Stage B, vitest, Playwright |
| AC-C14b-09 | Re-enabling restores normal lookup with history intact (scenario 8) | Stage B |
| AC-C14b-10 | Policy changes are audited (events of §3.8), concurrency-safe (`If-Match`, head revision) and visible in the audit explorer; refused changes audited (scenario 9; #47) | Stage B, contract |
| AC-C14b-11 | A policy change concurrent with a record save or import execution never lets a commit validated against an older head succeed (`CATALOG_POLICY_CHANGED`); the preference-save residual behaves as stated in §3.7 | Stage B (fault injection), Authority tests |
| AC-C14b-12 | Pickers order by `(context_priority, database_sort_order, stable_option_key)` with affinity tiers; Canadian zones first for a Canadian organization; each zone once; the default not moved; lists without affinity keep database order; `effectiveSortOrder` returned | contract, vitest |
| AC-C14b-13 | Country → subdivision dependent selectors work in forms (incl. repeating groups); the client clears an incompatible child after a parent change; the server refuses incompatible pairs and import rows; historical incompatible pairs are preserved and labelled | contract, Stage B, Playwright |
| AC-C14b-14 | Organization dependency associations and affinity overrides are tenant-safe: cycles, cross-tenant links and canonical-code mutation are refused | contract, Stage B |
| AC-C14b-15 | OrganizationOwner manages catalogues of its organization only and gains no record, form-design or cross-tenant authority; Designer, SystemAdministrator and Security Administrator cannot change availability | Stage B, Authority tests |
| AC-C14b-16 | D9-9b: comparison and publish impact report options disabled by the organization; snapshots unchanged; partial readers see no annotations outside their projection | contract, vitest |
| AC-C14b-17 | Disabled form languages disappear from new pickers; existing translations are retained and shown read-only; re-enable restores | contract, vitest, Playwright |
| AC-C14b-18 | Policy errors, availability statuses, picker responses and impact counts disclose no hidden field, option, count, undiscoverable record or other organization; a contributor cannot learn a hidden parent through a dependent refusal; no value counts for Confidential/Restricted fields | contract, Stage B |
| AC-C14b-19 | Stored record values, published snapshots and history are byte-identical before and after any policy change, list sync or dependency change | Stage B |
| AC-C14b-20 | Fresh schema and upgrade from `main` `919b6394`: migration applies, existing organizations have everything enabled and an `ORGANIZATION_DEFAULTS` head, existing settings and preferences resolve unchanged, naming and signed-column tests pass | Stage B, migration tests |
| AC-C14b-21 | PG-043, PG-044 and PG-045 in English and French pass axe at 320/768/1440 px and 200%/400% zoom, keyboard-operable bulk selection, independent card refresh | vitest, Playwright |
| AC-C14b-22 | Every new string has `en-CA` and `fr-CA` entries; the Canadian spelling check passes; "Catalogue" in English interface text; identifiers unchanged | lint, catalogue parity, spelling check |
| AC-C14b-23 | Organization onboarding asks an explicit country with an editable preview (#48) — if OD-C14b-8 A | Console vitest, Playwright |
| AC-C14b-24 | Locale-aware numeric input is unambiguous and strict for the enabled number presets; 12h/24h rendering tested (#44) — if OD-C14b-7 A | vitest, Playwright |
| AC-C14b-25 | Organization catalogue heads, journal bodies and digests: cross-language vectors; rollback of BusinessDb rows is detected; recovery inventory documented | Authority tests, vectors, Stage B |
| AC-C14b-26 | New records preselect the organization list default when available and parent-compatible, else the form default (§4F precedence); submitted values validated | contract, vitest, Playwright |
| AC-C14b-27 | Catalogue-validating requests stay within the PB-09 p95 targets with verification enabled (measured, Development/Test) | measurement |

## 7. Interpretations recorded (not owner decisions; the owner may overrule)

- **Identifier spelling:** technical identifiers keep CLAUDE.md's spelling: `organization_catalog_option_policies`, `catalog_type_key`,
  `option_geographic_affinities`, the §4G route segment `catalog-options`, digest names `organization-catalog/v1` and `reference-catalog/v1`,
  error codes `CATALOG_*`, and the screen-catalogue routes `/app/organization/catalogs…` (C-229: "stable technical identifiers … never
  changed for spelling alone"). "Catalogue" appears only in English interface and document text.
- Disabling a region does not cascade to its countries (§3.2).
- Impact counts are labelled approximate when they come from unverified projections.

## 8. Technical defaults

UUID v7 keys; descriptive multiword snake_case columns; RFC 9457 problems with C14 codes; ETag/`If-Match` on every mutable resource;
idempotency keys on batch commands; cursor paging; TanStack Query keys include organization id and policy revision; tzdb version pinned and
recorded in the seed; no new runtime dependency (tzdb mapping data and subdivision names generated at build time from pinned, reviewed copies).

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
| **L-AUTH** | Authority heads, journal bodies, prepare/commit/resolve/abandon commands, record and import commit fences, SpiceDB permissions, `organization-catalog/v1` and `reference-catalog/v1` vectors | `src/authority/**` (catalogue folders), `trust_authority/` vectors, `scripts/integrity/` additions | WP-A |
| **L-BE-CAT** | reference loader and build-digest verification, availability provider (the interface consumed by L-BE-WRITE), ordering resolver, `effectiveOptions` endpoints, organization settings command, preferences enforcement and read status, policy/dependency/affinity command handlers, impact counts | `Application/Features/Organizations/**`, `Application/Features/UserPreferences/**`, `Api/Features/Organizations/**` | WP-A, L-AUTH |
| **L-BE-WRITE** | effective availability in `FieldValueCodec`/`CandidateBuilder`/`SharedFieldWriteBuilder` (incl. eligibility closure), relational dependencies in records and imports, global lists and sync, publish checks, projection `availabilityStatus`, D9-9b comparison | `Application/Features/FormRecords/Values/**`, `…/Staging/**`, `…/SharedEdits/**`, projection builders, `Application/Features/Imports/Planning/**`, `Application/Features/FormDesigner/**` (lists, comparison) | WP-A, L-BE-CAT availability provider, L-AUTH fence |
| **L-WEB-ADMIN** | PG-044, PG-045, PG-043 changes | `apps/web/src/features/organizations/**`, its i18n files, `router.tsx` | WP-A |
| **L-WEB-PICK** | pickers on `effectiveOptions`, historical markers from `availabilityStatus`, `unavailable_options` mapping, dependent selectors and list defaults in the renderer and designer, preference notices, numeric input (OD-7) | `packages/form-renderer/**`, `apps/web/src/features/user-preferences/**`, `…/form-designer/**` (binding UI), `…/imports/**` and `…/exports/**` zone pickers, `packages/ui/src/formatting.ts` | WP-A |
| **L-CONSOLE** | onboarding country and preview (OD-8) | `apps/platform-console/**`, `src/backend/EnterpriseForms.PlatformConsole/**` onboarding | WP-A, L-AUTH (defaults head) |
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
  documents added to its list; Playwright EN/FR on PG-043/044/045 and pickers; seeded French subdivision names checked against the reviewed
  list.
- **Accessibility:** axe at 320/768/1440 px and 200%/400% zoom; keyboard bulk selection; focus management in dialogues; manual NVDA/VoiceOver
  stays C19.
- **Database migrations:** fresh schema and upgrade from `main` `919b6394` (`C14bMigrationTests`), naming tests, signed-column registry,
  grants (no delete on organization tables; no runtime write on reference tables).
- **Hostile database:** tamper, insert, delete and roll back reference rows, policy rows, defaults, dependencies, affinities and list
  configurations: each fails closed for its type with a security event; reconciliation from the journal (`C14bHostileCatalogueTests`); the
  stated residuals (§4) are demonstrated and documented, not claimed closed.
- **Audit and integrity evidence:** events with ids, codes and counts only; Authority head revisions and journal bodies; cross-language
  vectors.
- **Performance:** AC-C14b-27 measurement of catalogue-validating requests.
- **Regression:** focused Stage B classes for options and preferences (`OptionAvailabilityCorrectionTests`, `RegionalPreferencesTests`,
  `DropdownTests`, `C14LanguagePreferenceTests`, the C13 import classes touching options); one controlled English and French Playwright cycle
  using the C14 closure runner (each spec once, bounded, classified). Release-testing authorization per C-131 for every Stage B run.

## 12. Production and later-milestone dependencies

- **G21 implementation (G21-TC) and PRD-7:** verification of `field_options` and list content (closes the §4 residual); independent review
  of G21 including §4.10 as implemented and the OD-C14b-1 amendment.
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
| 9 | **C** with the owner's boundary: organization-wide policies for reference catalogues and lists; `FIELD_OPTION` as an Authority-headed policy overlay limited to forms the caller may already read | §4G names field-bound dropdown options (4); C adds no new metadata read and no design authority (1, 2); overlay preserves published immutability (3) | A (lists only): narrows §4G without the owner's explicit acceptance; B (every form): adds a design-metadata read to the OrganizationOwner role | Overlay can only narrow (designer-active AND organization-enabled); unreadable forms are invisible and uncountable; no form-design privilege | PG-044 field-option section scoped to readable forms; negative tests: unreadable form id refused like a nonexistent id, overlay cannot re-enable a designer-deactivated option, no design authority (AC-15, AC-18) |

Outside delegated authority and therefore **not** decided here: production deployment, production keys, repository protections, formal
acceptance, independent security review, removal of any functional scope.

### 15.1 Language-review supersession (C-233)

The owner's decision of 2026-12-02 removes the mandatory human Canadian French linguistic review. Seeded French reference names and every
new `fr` string are assured by the AI linguistic review and automated checks of `docs/governance/CANADIAN_LANGUAGE_STANDARD.md` §9 (not human
certification). The human review of the renderer validation messages in the other eight form languages (C14) is **not** covered by C-233 and
stays with C19, as do NVDA/VoiceOver and every other human obligation.
