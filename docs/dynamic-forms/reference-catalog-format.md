# `reference-catalog/v1` — canonical digest of the global reference catalogues (C14b)

**Status:** implemented in Development/Test (C14b WP-A2); not independently reviewed. Decision: OD-C14b-1 A (C-234), design
`PHASE_C14B_WP0_ORGANIZATION_CATALOGUES_PROPOSAL.md` §3.1.

The global reference catalogues (regions, countries, administrative divisions, supported languages, IANA time zones and their
geographic mappings, date and number presets, localized names) are relational, seeded tables. Their trust anchor is the signed build:
the seed generator compiles one digest per table into `ReferenceCatalogSeed.Digests`; the server loads the rows once into an immutable
snapshot, recomputes every digest and fails closed (`CATALOG_INTEGRITY_UNVERIFIED`) on any difference. No decision reads the live tables.

## Encoding

Conventions of `row-integrity-format.md` (big-endian integers, `UUID16` in RFC 4122 network order, typed tags), with the G21 rule that
texts are **refused** when not NFC (never normalized on read). Digests are unkeyed SHA-256: the anchor is the compiled value, not a key.

```text
table_digest = SHA-256(
     UInt16BE(len) || ASCII("EnterpriseForms/ReferenceCatalog/v1")
  || UInt16BE(len) || ASCII(table_name)
  || UInt32BE(row_count)
  || for each row, ascending by UUID16(primary_key):
       UUID16(primary_key) || UInt32BE(column_count)
       || for each designated column, ascending by column name (ordinal):
            UInt16BE(len) || ASCII(column_name) || tag || value )

combined_digest = SHA-256( ASCII("EnterpriseForms/ReferenceCatalog/v1/combined") || UInt32BE(n)
  || for each table, ascending by name: UInt16BE(len) || ASCII(table_name) || table_digest )
```

| Tag | Kind | Value bytes |
|---|---|---|
| `0x00` | NULL | none |
| `0x01` | Boolean | one byte, `0x00`/`0x01` |
| `0x02` | Int32 | four bytes, two's complement |
| `0x03` | Int64 | eight bytes, two's complement |
| `0x07` | Uuid | `UUID16` |
| `0x08` | Text | `UInt32BE(byte_len) || UTF-8` (NFC required; the empty text is distinct from NULL) |

## Designated columns and row selection

The primary key is the row key, not a column. Audit columns (`created_on`, `created_by_user_id`, `modified_on`, …) are excluded.

| Table | Rows | Columns |
|---|---|---|
| `geographic_regions` | all | `display_sort_order` Int32, `is_region_active` Boolean, `legacy_region_code` Text, `region_code` Text, `top_level_choice_sort_order` Int32? |
| `countries` | all | `country_code` Text, `display_sort_order` Int32, `geographic_region_id` Uuid?, `is_country_active` Boolean, `top_level_choice_sort_order` Int32? |
| `administrative_divisions` | all | `country_id` Uuid, `display_sort_order` Int32, `division_code` Text, `division_type_name` Text, `is_division_active` Boolean |
| `supported_languages` | all | `display_sort_order` Int32, `is_interface_language` Boolean, `is_language_active` Boolean, `language_code` Text, `native_language_name` Text |
| `time_zone_catalog` | all | `iana_time_zone_id` Text, `is_time_zone_active` Boolean, `time_zone_sort_order` Int32 |
| `time_zone_geographic_mappings` | all | `country_id` Uuid?, `geographic_region_id` Uuid?, `mapping_sort_order` Int32, `mapping_source_name` Text, `time_zone_catalog_id` Uuid |
| `date_format_presets` | all | `date_format_preset_key` Text, `date_hour_cycle_code` Text, `date_month_style_name` Text, `display_sort_order` Int32, `intl_locale_tag` Text, `is_preset_active` Boolean |
| `number_format_presets` | all | `display_sort_order` Int32, `intl_locale_tag` Text, `is_preset_active` Boolean, `number_example_text` Text, `number_format_preset_key` Text |
| `reference_catalog_names` (the names digest) | all | `administrative_division_id`, `catalog_type_key` Text, `country_id`, `date_format_preset_id`, `geographic_region_id`, `language_code` Text, `localized_display_name` Text, `number_format_preset_id`, `supported_language_id`, `time_zone_catalog_id` (references Uuid?) |
| `option_geographic_affinities` | `tenant_id IS NULL` | the eight entry references above plus `option_list_item_id` (Uuid?), `catalog_type_key` Text, `affinity_basis_text` Text?, `affinity_country_id` Uuid?, `affinity_geographic_region_id` Uuid?, `affinity_priority` Int32, `affinity_revision` Int64, `tenant_id` Uuid? |
| `option_lists` | `list_scope_name = 'Global'` | `global_list_key` Text?, `lifecycle_status` Text, `list_scope_name` Text, `option_list_description` Text, `option_list_name` Text, `option_list_revision` Int64, `tenant_id` Uuid? |
| `option_list_items` | items of the global lists | `administrative_division_id` Uuid?, `country_id` Uuid?, `is_active` Boolean, `option_display_text` Text, `option_key` Text, `option_list_id` Uuid, `option_sort_order` Int32 |
| `list_option_dependencies` | `tenant_id IS NULL` | `child_option_list_item_id` Uuid, `dependency_revision` Int64, `dependency_sort_order` Int32, `parent_option_list_item_id` Uuid, `row_version_state_name` Text, `tenant_id` Uuid? |

A loader must select rows exactly as listed. A global row moved to an organization (tenant set), a deleted, inserted or edited row, or a
list item re-pointed to another list changes a digest and fails closed.

## Implementations and vectors

- C#: `EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog.ReferenceCatalogCanonicalV1` and `ReferenceCatalogDigests`.
- Python reference: `scripts/integrity/reference_catalog_v1.py`.
- Vectors: `trust_authority/reference-catalog-v1.test-vectors.json` (generated by `scripts/integrity/generate_reference_catalog_vectors.py`;
  `--check` verifies the Python reference), checked by the C# test `C14bReferenceCatalogDigestTests`.
- Seed and compiled digests: `scripts/reference-data/generate_reference_catalog_seed.py` → `ReferenceCatalogSeed.g.cs` (`--check` detects
  drift); the C# test recomputes every compiled digest from the seeded rows.
- Seed identifiers are deterministic UUID version 7 values (timestamp 2026-12-02T00:00:00Z; 74 bits from
  `SHA-256("EnterpriseForms/ReferenceCatalogSeed/v1" 0x00 table 0x00 natural_key)`), so regeneration never changes an existing id.
