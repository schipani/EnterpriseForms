#!/usr/bin/env python3
"""Generate the C14b reference-catalogue seed (C#) and its build-compiled `reference-catalog/v1` digests (WP-0 §3.1, OD-C14b-1 A).

Input: the reviewed seed sources in src/backend/EnterpriseForms.Infrastructure/Features/Organizations/ReferenceData/*.json (lane
L-REFDATA; `{catalog_version, rows}`, inline `names {en, fr}`).
Output: src/backend/EnterpriseForms.Domain/Features/Organizations/ReferenceCatalog/ReferenceCatalogSeed.g.cs, holding
  * every reference row (regions, countries, administrative divisions, languages, zones, zone mappings, presets, names),
  * the global affinities, the global lists (countries; one list of administrative divisions per country that has them), their items and
    the seeded country -> subdivision dependencies,
  * one digest per table (reference_catalog_names being the names digest) and the combined digest.

Primary keys are deterministic UUID version 7 values: a fixed timestamp (2026-12-02T00:00:00Z) and 74 bits taken from
SHA-256("EnterpriseForms/ReferenceCatalogSeed/v1" 0x00 table 0x00 natural key), so regeneration is byte-identical and ids never change
when rows are added. The C# test ReferenceCatalogSeedTests recomputes every digest with the C# encoder (cross-language agreement).

Usage: python -I scripts/reference-data/generate_reference_catalog_seed.py [--check]
  --check  exit 1 when the committed file differs from the generated text (CI drift check).
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import sys
import uuid

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))
sys.path.insert(0, os.path.join(ROOT, "scripts", "integrity"))
import reference_catalog_v1 as rc  # noqa: E402

DATA = os.path.join(ROOT, "src", "backend", "EnterpriseForms.Infrastructure", "Features", "Organizations", "ReferenceData")
OUT = os.path.join(ROOT, "src", "backend", "EnterpriseForms.Domain", "Features", "Organizations", "ReferenceCatalog", "ReferenceCatalogSeed.g.cs")

SEED_TIMESTAMP_MS = 1796169600000  # 2026-12-02T00:00:00Z
CLDR_INHERIT = "↑↑↑"  # CLDR "inherit from parent" marker; never a display name

AFFINITY_TYPES = {
    "region": "REGION", "country": "COUNTRY", "administrative_division": "ADMINISTRATIVE_DIVISION", "time_zone": "TIME_ZONE",
    "language": "LANGUAGE", "supported_language": "LANGUAGE", "date_format_preset": "DATE_FORMAT", "number_format_preset": "NUMBER_FORMAT",
}

LIST_NAMES = {
    "CA": ("administrative_divisions_ca", "Canadian provinces and territories", "The 13 provinces and territories of Canada (ISO 3166-2)."),
    "US": ("administrative_divisions_us", "United States states, district and territories", "States, the District of Columbia and territories of the United States (ISO 3166-2)."),
    "MX": ("administrative_divisions_mx", "Mexican states", "The 32 federal entities of Mexico (ISO 3166-2)."),
}

warnings: list[str] = []


def seed_id(table: str, key: str) -> str:
    digest = hashlib.sha256(b"EnterpriseForms/ReferenceCatalogSeed/v1\x00" + table.encode("ascii") + b"\x00" + key.encode("utf-8")).digest()
    value = bytearray(16)
    value[0:6] = SEED_TIMESTAMP_MS.to_bytes(6, "big")
    value[6] = 0x70 | (digest[0] & 0x0F)
    value[7] = digest[1]
    value[8] = 0x80 | (digest[2] & 0x3F)
    value[9:16] = digest[3:10]
    return str(uuid.UUID(bytes=bytes(value)))


def load(name: str):
    with open(os.path.join(DATA, name), encoding="utf-8") as handle:
        doc = json.load(handle)
    return doc["catalog_version"], doc["rows"]


def display_name(row: dict, lang: str, what: str) -> str:
    value = row["names"][lang]
    if value == CLDR_INHERIT or CLDR_INHERIT[0] in value:
        warnings.append(f"{what}: {lang} name is the CLDR inheritance marker; the English name is used")
        value = row["names"]["en"]
    if not value or value != value.strip():
        raise SystemExit(f"{what}: blank or untrimmed {lang} name")
    return value


def tzdb_version() -> str:
    text = open(os.path.join(DATA, "PROVENANCE.md"), encoding="utf-8").read()
    match = re.search(r"IANA tz database release[^|]*\|\s*`([0-9]{4}[a-z])`", text)
    if not match:
        raise SystemExit("PROVENANCE.md does not state the tz database release")
    return match.group(1)


def build():
    versions = set()
    v, regions = load("geographic_regions.json"); versions.add(v)
    v, countries = load("countries.json"); versions.add(v)
    v, divisions = load("administrative_divisions.json"); versions.add(v)
    v, languages = load("supported_languages.json"); versions.add(v)
    v, zones = load("time_zone_catalog.json"); versions.add(v)
    v, mappings = load("time_zone_geographic_mappings.json"); versions.add(v)
    v, dates = load("date_format_presets.json"); versions.add(v)
    v, numbers = load("number_format_presets.json"); versions.add(v)
    v, affinities = load("option_geographic_affinities.json"); versions.add(v)
    if len(versions) != 1:
        raise SystemExit("seed sources disagree on catalog_version")
    catalog_version = versions.pop()

    t = {}
    region_id = {r["region_code"]: seed_id("geographic_regions", r["region_code"]) for r in regions}
    country_id = {c["country_code"]: seed_id("countries", c["country_code"]) for c in countries}
    division_id = {d["division_code"]: seed_id("administrative_divisions", d["division_code"]) for d in divisions}
    language_id = {l["language_code"]: seed_id("supported_languages", l["language_code"]) for l in languages}
    zone_id = {z["iana_time_zone_id"]: seed_id("time_zone_catalog", z["iana_time_zone_id"]) for z in zones}
    date_id = {p["date_format_preset_key"]: seed_id("date_format_presets", p["date_format_preset_key"]) for p in dates}
    number_id = {p["number_format_preset_key"]: seed_id("number_format_presets", p["number_format_preset_key"]) for p in numbers}

    t["geographic_regions"] = [dict(pk=region_id[r["region_code"]], region_code=r["region_code"], legacy_region_code=r["legacy_region_code"],
                                    display_sort_order=r["display_sort_order"], top_level_choice_sort_order=r["top_level_choice_order"], is_region_active=True) for r in regions]
    t["countries"] = [dict(pk=country_id[c["country_code"]], country_code=c["country_code"], geographic_region_id=region_id.get(c["geographic_region_code"]),
                           display_sort_order=c["display_sort_order"], top_level_choice_sort_order=c["top_level_choice_order"], is_country_active=True) for c in countries]
    t["administrative_divisions"] = [dict(pk=division_id[d["division_code"]], country_id=country_id[d["country_code"]], division_code=d["division_code"],
                                          division_type_name=d["division_type_name"], display_sort_order=d["display_sort_order"], is_division_active=True) for d in divisions]
    t["supported_languages"] = [dict(pk=language_id[l["language_code"]], language_code=l["language_code"], native_language_name=l["native_language_name"],
                                     display_sort_order=l["display_sort_order"], is_interface_language=l["is_interface_language"], is_language_active=True) for l in languages]
    t["time_zone_catalog"] = [dict(pk=zone_id[z["iana_time_zone_id"]], iana_time_zone_id=z["iana_time_zone_id"], time_zone_sort_order=z["time_zone_sort_order"],
                                   is_time_zone_active=True) for z in zones]
    t["time_zone_geographic_mappings"] = [dict(pk=seed_id("time_zone_geographic_mappings", m["iana_time_zone_id"] + "|" + m["country_code"]),
                                               time_zone_catalog_id=zone_id[m["iana_time_zone_id"]], country_id=country_id[m["country_code"]], geographic_region_id=None,
                                               mapping_sort_order=m["mapping_sort_order"], mapping_source_name=m["source_name"]) for m in mappings]
    t["date_format_presets"] = [dict(pk=date_id[p["date_format_preset_key"]], date_format_preset_key=p["date_format_preset_key"], intl_locale_tag=p["intl_locale_tag"],
                                     date_month_style_name=p["preset_format_options"]["month_style"], date_hour_cycle_code=p["preset_format_options"]["hour_cycle"],
                                     display_sort_order=p["display_sort_order"], is_preset_active=True) for p in dates]
    t["number_format_presets"] = [dict(pk=number_id[p["number_format_preset_key"]], number_format_preset_key=p["number_format_preset_key"], intl_locale_tag=p["intl_locale_tag"],
                                       number_example_text=p["preset_format_options"]["example_text"], display_sort_order=p["display_sort_order"], is_preset_active=True) for p in numbers]

    names = []
    named = [("REGION", "geographic_region_id", regions, "region_code", region_id), ("COUNTRY", "country_id", countries, "country_code", country_id),
             ("ADMINISTRATIVE_DIVISION", "administrative_division_id", divisions, "division_code", division_id),
             ("TIME_ZONE", "time_zone_catalog_id", zones, "iana_time_zone_id", zone_id), ("LANGUAGE", "supported_language_id", languages, "language_code", language_id),
             ("DATE_FORMAT", "date_format_preset_id", dates, "date_format_preset_key", date_id), ("NUMBER_FORMAT", "number_format_preset_id", numbers, "number_format_preset_key", number_id)]
    for type_key, column, rows, natural, ids in named:
        for row in rows:
            for lang in ("en", "fr"):
                names.append(dict(pk=seed_id("reference_catalog_names", f"{type_key}|{row[natural]}|{lang}"), catalog_type_key=type_key, ref_column=column,
                                  ref_id=ids[row[natural]], language_code=lang, localized_display_name=display_name(row, lang, f"{type_key} {row[natural]}")))
    t["reference_catalog_names"] = names

    entry_ids = {"COUNTRY": country_id, "REGION": region_id, "ADMINISTRATIVE_DIVISION": division_id, "TIME_ZONE": zone_id, "LANGUAGE": language_id,
                 "DATE_FORMAT": date_id, "NUMBER_FORMAT": number_id}
    columns = {"REGION": "geographic_region_id", "COUNTRY": "country_id", "ADMINISTRATIVE_DIVISION": "administrative_division_id", "TIME_ZONE": "time_zone_catalog_id",
               "LANGUAGE": "supported_language_id", "DATE_FORMAT": "date_format_preset_id", "NUMBER_FORMAT": "number_format_preset_id"}
    affs = []
    for a in affinities:
        type_key = AFFINITY_TYPES.get(a["catalog_type_key"])
        if type_key is None:
            raise SystemExit("unknown affinity catalogue type " + a["catalog_type_key"])
        affs.append(dict(pk=seed_id("option_geographic_affinities", f"{type_key}|{a['catalog_option_key']}|{a['country_code']}"), catalog_type_key=type_key,
                         ref_column=columns[type_key], ref_id=entry_ids[type_key][a["catalog_option_key"]], affinity_country_id=country_id[a["country_code"]],
                         affinity_geographic_region_id=None, affinity_priority=a["affinity_priority"], affinity_basis_text=a.get("basis_text")))
    t["option_geographic_affinities"] = affs

    lists, items, deps = [], [], []
    country_list = seed_id("option_lists", "countries")
    lists.append(dict(pk=country_list, global_list_key="countries", option_list_name="Countries",
                      option_list_description="Countries of the reference catalogue (ISO 3166-1 alpha-2)."))
    country_item = {}
    for c in countries:
        country_item[c["country_code"]] = seed_id("option_list_items", "countries|" + c["country_code"])
        items.append(dict(pk=country_item[c["country_code"]], option_list_id=country_list, option_key=c["country_code"].lower(),
                          option_display_text=display_name(c, "en", "country " + c["country_code"]), option_sort_order=c["display_sort_order"],
                          country_id=country_id[c["country_code"]], administrative_division_id=None))
    for code in [c["country_code"] for c in countries]:
        own = [d for d in divisions if d["country_code"] == code]
        if not own:
            continue
        if code not in LIST_NAMES:
            raise SystemExit("no global list name for the divisions of " + code)
        key, name, description = LIST_NAMES[code]
        list_id = seed_id("option_lists", key)
        lists.append(dict(pk=list_id, global_list_key=key, option_list_name=name, option_list_description=description))
        for d in own:
            item = seed_id("option_list_items", key + "|" + d["division_code"])
            items.append(dict(pk=item, option_list_id=list_id, option_key=d["division_code"].lower().replace("-", "_"),
                              option_display_text=display_name(d, "en", "division " + d["division_code"]), option_sort_order=d["display_sort_order"],
                              country_id=None, administrative_division_id=division_id[d["division_code"]]))
            deps.append(dict(pk=seed_id("list_option_dependencies", code + "|" + d["division_code"]), parent_option_list_item_id=country_item[code],
                             child_option_list_item_id=item, dependency_sort_order=d["display_sort_order"]))
    t["option_lists"], t["option_list_items"], t["list_option_dependencies"] = lists, items, deps
    return catalog_version, tzdb_version(), t


def canonical(t):
    """The designated columns of each table (must equal ReferenceCatalogDigests.CanonicalRows in C#)."""
    ref_columns = ["administrative_division_id", "country_id", "date_format_preset_id", "geographic_region_id", "number_format_preset_id",
                   "supported_language_id", "time_zone_catalog_id"]

    def typed(row, with_list):
        cols = {c: ("uuid", row["ref_id"] if row["ref_column"] == c else None) for c in ref_columns}
        if with_list:
            cols["option_list_item_id"] = ("uuid", None)
        cols["catalog_type_key"] = ("text", row["catalog_type_key"])
        return cols

    spec = {
        "geographic_regions": lambda r: {"display_sort_order": ("int32", r["display_sort_order"]), "is_region_active": ("bool", True),
                                         "legacy_region_code": ("text", r["legacy_region_code"]), "region_code": ("text", r["region_code"]),
                                         "top_level_choice_sort_order": ("int32", r["top_level_choice_sort_order"])},
        "countries": lambda r: {"country_code": ("text", r["country_code"]), "display_sort_order": ("int32", r["display_sort_order"]),
                                "geographic_region_id": ("uuid", r["geographic_region_id"]), "is_country_active": ("bool", True),
                                "top_level_choice_sort_order": ("int32", r["top_level_choice_sort_order"])},
        "administrative_divisions": lambda r: {"country_id": ("uuid", r["country_id"]), "display_sort_order": ("int32", r["display_sort_order"]),
                                               "division_code": ("text", r["division_code"]), "division_type_name": ("text", r["division_type_name"]),
                                               "is_division_active": ("bool", True)},
        "supported_languages": lambda r: {"display_sort_order": ("int32", r["display_sort_order"]), "is_interface_language": ("bool", r["is_interface_language"]),
                                          "is_language_active": ("bool", True), "language_code": ("text", r["language_code"]),
                                          "native_language_name": ("text", r["native_language_name"])},
        "time_zone_catalog": lambda r: {"iana_time_zone_id": ("text", r["iana_time_zone_id"]), "is_time_zone_active": ("bool", True),
                                        "time_zone_sort_order": ("int32", r["time_zone_sort_order"])},
        "time_zone_geographic_mappings": lambda r: {"country_id": ("uuid", r["country_id"]), "geographic_region_id": ("uuid", None),
                                                    "mapping_sort_order": ("int32", r["mapping_sort_order"]), "mapping_source_name": ("text", r["mapping_source_name"]),
                                                    "time_zone_catalog_id": ("uuid", r["time_zone_catalog_id"])},
        "date_format_presets": lambda r: {"date_format_preset_key": ("text", r["date_format_preset_key"]), "date_hour_cycle_code": ("text", r["date_hour_cycle_code"]),
                                          "date_month_style_name": ("text", r["date_month_style_name"]), "display_sort_order": ("int32", r["display_sort_order"]),
                                          "intl_locale_tag": ("text", r["intl_locale_tag"]), "is_preset_active": ("bool", True)},
        "number_format_presets": lambda r: {"display_sort_order": ("int32", r["display_sort_order"]), "intl_locale_tag": ("text", r["intl_locale_tag"]),
                                            "is_preset_active": ("bool", True), "number_example_text": ("text", r["number_example_text"]),
                                            "number_format_preset_key": ("text", r["number_format_preset_key"])},
        "reference_catalog_names": lambda r: {**typed(r, False), "language_code": ("text", r["language_code"]),
                                              "localized_display_name": ("text", r["localized_display_name"])},
        "option_geographic_affinities": lambda r: {**typed(r, True), "affinity_basis_text": ("text", r["affinity_basis_text"]),
                                                   "affinity_country_id": ("uuid", r["affinity_country_id"]), "affinity_geographic_region_id": ("uuid", None),
                                                   "affinity_priority": ("int32", r["affinity_priority"]), "affinity_revision": ("int64", 1), "tenant_id": ("uuid", None)},
        "option_lists": lambda r: {"global_list_key": ("text", r["global_list_key"]), "lifecycle_status": ("text", "Active"), "list_scope_name": ("text", "Global"),
                                   "option_list_description": ("text", r["option_list_description"]), "option_list_name": ("text", r["option_list_name"]),
                                   "option_list_revision": ("int64", 1), "tenant_id": ("uuid", None)},
        "option_list_items": lambda r: {"administrative_division_id": ("uuid", r["administrative_division_id"]), "country_id": ("uuid", r["country_id"]),
                                        "is_active": ("bool", True), "option_display_text": ("text", r["option_display_text"]), "option_key": ("text", r["option_key"]),
                                        "option_list_id": ("uuid", r["option_list_id"]), "option_sort_order": ("int32", r["option_sort_order"])},
        "list_option_dependencies": lambda r: {"child_option_list_item_id": ("uuid", r["child_option_list_item_id"]), "dependency_revision": ("int64", 1),
                                               "dependency_sort_order": ("int32", r["dependency_sort_order"]),
                                               "parent_option_list_item_id": ("uuid", r["parent_option_list_item_id"]),
                                               "row_version_state_name": ("text", "Effective"), "tenant_id": ("uuid", None)},
    }
    return {table: [{"pk": r["pk"], "columns": spec[table](r)} for r in rows] for table, rows in t.items()}


def cs_string(value) -> str:
    if value is None:
        return "null"
    out = []
    for ch in value:
        if ch in "\\\"":
            out.append("\\" + ch)
        elif ord(ch) < 0x20 or ord(ch) > 0x7E:
            out.append("\\u%04x" % ord(ch) if ord(ch) <= 0xFFFF else ch)
        else:
            out.append(ch)
    return '"' + "".join(out) + '"'


def cs_guid(value) -> str:
    return "null" if value is None else f'new Guid("{value}")'


def cs_int(value) -> str:
    return "null" if value is None else str(value)


def cs_bool(value) -> str:
    return "true" if value else "false"


def render(catalog_version, tzdb, t, digests, combined):
    lines = []
    w = lines.append
    w("// <auto-generated>")
    w("// Generated by scripts/reference-data/generate_reference_catalog_seed.py from")
    w("// src/backend/EnterpriseForms.Infrastructure/Features/Organizations/ReferenceData/*.json. Do not edit; regenerate.")
    w("// </auto-generated>")
    w("using EnterpriseForms.Domain.Features.FormDefinitions;")
    w("")
    w("namespace EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;")
    w("")
    w("/// <summary>")
    w("/// Phase C14b (WP-0 §3.1, OD-C14b-1 A): the seeded global reference catalogue and its build-compiled <c>reference-catalog/v1</c> digests.")
    w("/// The migration seeds exactly these rows; the server compares the digests of the rows it loads with <see cref=\"Digests\"/> and fails")
    w("/// closed on any difference. <c>RegionalCatalog</c> stays the test oracle of the pre-C14b keys and sort orders.")
    w("/// </summary>")
    w("public static partial class ReferenceCatalogSeed")
    w("{")
    w(f"    public const string CatalogVersion = {cs_string(catalog_version)};")
    w("")
    w(f"    public const string TzdbVersion = {cs_string(tzdb)};")
    w("")
    w("    /// <summary>The fixed creation instant of seeded list rows.</summary>")
    w("    public static readonly DateTimeOffset SeededOn = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);")
    w("")
    w("    /// <summary>Table name → lower-case hex SHA-256 <c>reference-catalog/v1</c> digest of the seeded rows.</summary>")
    w("    public static readonly IReadOnlyDictionary<string, string> Digests = new Dictionary<string, string>(StringComparer.Ordinal)")
    w("    {")
    for table in sorted(digests):
        w(f"        [{cs_string(table)}] = {cs_string(digests[table])},")
    w("    };")
    w("")
    w("    /// <summary>The combined digest over <see cref=\"Digests\"/>.</summary>")
    w(f"    public const string CombinedDigest = {cs_string(combined)};")
    w("")

    def arr(type_name, prop, rows, body):
        w(f"    public static readonly IReadOnlyList<{type_name}> {prop} =")
        w("    [")
        for r in rows:
            w(f"        new() {{ {body(r)} }},")
        w("    ];")
        w("")

    arr("GeographicRegion", "GeographicRegions", t["geographic_regions"], lambda r:
        f"GeographicRegionId = {cs_guid(r['pk'])}, RegionCode = {cs_string(r['region_code'])}, LegacyRegionCode = {cs_string(r['legacy_region_code'])}, "
        f"DisplaySortOrder = {r['display_sort_order']}, TopLevelChoiceSortOrder = {cs_int(r['top_level_choice_sort_order'])}, IsRegionActive = true")
    arr("Country", "Countries", t["countries"], lambda r:
        f"CountryId = {cs_guid(r['pk'])}, CountryCode = {cs_string(r['country_code'])}, GeographicRegionId = {cs_guid(r['geographic_region_id'])}, "
        f"DisplaySortOrder = {r['display_sort_order']}, TopLevelChoiceSortOrder = {cs_int(r['top_level_choice_sort_order'])}, IsCountryActive = true")
    arr("AdministrativeDivision", "AdministrativeDivisions", t["administrative_divisions"], lambda r:
        f"AdministrativeDivisionId = {cs_guid(r['pk'])}, CountryId = {cs_guid(r['country_id'])}, DivisionCode = {cs_string(r['division_code'])}, "
        f"DivisionTypeName = {cs_string(r['division_type_name'])}, DisplaySortOrder = {r['display_sort_order']}, IsDivisionActive = true")
    arr("SupportedLanguage", "SupportedLanguages", t["supported_languages"], lambda r:
        f"SupportedLanguageId = {cs_guid(r['pk'])}, LanguageCode = {cs_string(r['language_code'])}, NativeLanguageName = {cs_string(r['native_language_name'])}, "
        f"DisplaySortOrder = {r['display_sort_order']}, IsInterfaceLanguage = {cs_bool(r['is_interface_language'])}, IsLanguageActive = true")
    arr("TimeZoneCatalogEntry", "TimeZones", t["time_zone_catalog"], lambda r:
        f"TimeZoneCatalogId = {cs_guid(r['pk'])}, IanaTimeZoneId = {cs_string(r['iana_time_zone_id'])}, TimeZoneSortOrder = {r['time_zone_sort_order']}, IsTimeZoneActive = true")
    arr("TimeZoneGeographicMapping", "TimeZoneGeographicMappings", t["time_zone_geographic_mappings"], lambda r:
        f"TimeZoneGeographicMappingId = {cs_guid(r['pk'])}, TimeZoneCatalogId = {cs_guid(r['time_zone_catalog_id'])}, CountryId = {cs_guid(r['country_id'])}, "
        f"GeographicRegionId = null, MappingSortOrder = {r['mapping_sort_order']}, MappingSourceName = {cs_string(r['mapping_source_name'])}")
    arr("DateFormatPreset", "DateFormatPresets", t["date_format_presets"], lambda r:
        f"DateFormatPresetId = {cs_guid(r['pk'])}, DateFormatPresetKey = {cs_string(r['date_format_preset_key'])}, IntlLocaleTag = {cs_string(r['intl_locale_tag'])}, "
        f"DateMonthStyleName = {cs_string(r['date_month_style_name'])}, DateHourCycleCode = {cs_string(r['date_hour_cycle_code'])}, DisplaySortOrder = {r['display_sort_order']}, IsPresetActive = true")
    arr("NumberFormatPreset", "NumberFormatPresets", t["number_format_presets"], lambda r:
        f"NumberFormatPresetId = {cs_guid(r['pk'])}, NumberFormatPresetKey = {cs_string(r['number_format_preset_key'])}, IntlLocaleTag = {cs_string(r['intl_locale_tag'])}, "
        f"NumberExampleText = {cs_string(r['number_example_text'])}, DisplaySortOrder = {r['display_sort_order']}, IsPresetActive = true")
    prop = {"geographic_region_id": "GeographicRegionId", "country_id": "CountryId", "administrative_division_id": "AdministrativeDivisionId",
            "time_zone_catalog_id": "TimeZoneCatalogId", "supported_language_id": "SupportedLanguageId", "date_format_preset_id": "DateFormatPresetId",
            "number_format_preset_id": "NumberFormatPresetId"}
    arr("ReferenceCatalogName", "Names", t["reference_catalog_names"], lambda r:
        f"ReferenceCatalogNameId = {cs_guid(r['pk'])}, CatalogTypeKey = {cs_string(r['catalog_type_key'])}, {prop[r['ref_column']]} = {cs_guid(r['ref_id'])}, "
        f"LanguageCode = {cs_string(r['language_code'])}, LocalizedDisplayName = {cs_string(r['localized_display_name'])}")
    arr("OptionGeographicAffinity", "GlobalAffinities", t["option_geographic_affinities"], lambda r:
        f"OptionGeographicAffinityId = {cs_guid(r['pk'])}, TenantId = null, CatalogTypeKey = {cs_string(r['catalog_type_key'])}, {prop[r['ref_column']]} = {cs_guid(r['ref_id'])}, "
        f"AffinityCountryId = {cs_guid(r['affinity_country_id'])}, AffinityPriority = {r['affinity_priority']}, AffinityBasisText = {cs_string(r['affinity_basis_text'])}, "
        f"AffinityRevision = 1, RowVersionStateName = CatalogRowVersionStates.Effective")
    arr("OptionList", "GlobalLists", t["option_lists"], lambda r:
        f"OptionListId = {cs_guid(r['pk'])}, TenantId = null, ListScopeName = OptionListScopes.Global, GlobalListKey = {cs_string(r['global_list_key'])}, "
        f"OptionListName = {cs_string(r['option_list_name'])}, OptionListDescription = {cs_string(r['option_list_description'])}, LifecycleStatus = \"Active\", "
        f"OptionListRevision = 1, CreatedOn = SeededOn, CreatedByUserId = Guid.Empty, ModifiedOn = SeededOn, ModifiedByUserId = Guid.Empty")
    arr("OptionListItem", "GlobalListItems", t["option_list_items"], lambda r:
        f"OptionListItemId = {cs_guid(r['pk'])}, OptionListId = {cs_guid(r['option_list_id'])}, OptionKey = {cs_string(r['option_key'])}, "
        f"OptionDisplayText = {cs_string(r['option_display_text'])}, OptionSortOrder = {r['option_sort_order']}, IsActive = true, CountryId = {cs_guid(r['country_id'])}, "
        f"AdministrativeDivisionId = {cs_guid(r['administrative_division_id'])}, CreatedOn = SeededOn, CreatedByUserId = Guid.Empty, ModifiedOn = SeededOn, ModifiedByUserId = Guid.Empty")
    arr("ListOptionDependency", "GlobalDependencies", t["list_option_dependencies"], lambda r:
        f"ListOptionDependencyId = {cs_guid(r['pk'])}, ParentOptionListItemId = {cs_guid(r['parent_option_list_item_id'])}, ChildOptionListItemId = {cs_guid(r['child_option_list_item_id'])}, "
        f"TenantId = null, DependencySortOrder = {r['dependency_sort_order']}, DependencyRevision = 1, CreatedOn = SeededOn, CreatedByUserId = null, "
        f"RowVersionStateName = CatalogRowVersionStates.Effective")
    w("    /// <summary>The seeded catalogue as one data set (input of <see cref=\"ReferenceCatalogDigests.Compute\"/>).</summary>")
    w("    public static ReferenceCatalogData Data => new(GeographicRegions, Countries, AdministrativeDivisions, SupportedLanguages, TimeZones, TimeZoneGeographicMappings,")
    w("        DateFormatPresets, NumberFormatPresets, Names, GlobalAffinities, GlobalLists, GlobalListItems, GlobalDependencies);")
    w("}")
    return "\n".join(lines) + "\n"


def main():
    catalog_version, tzdb, t = build()
    rows = canonical(t)
    digests = {table: rc.table_digest(table, rows[table]).hex() for table in rows}
    combined = rc.combined_digest({k: bytes.fromhex(v) for k, v in digests.items()}).hex()
    text = render(catalog_version, tzdb, t, digests, combined)
    if "--check" in sys.argv[1:]:
        current = open(OUT, encoding="utf-8").read() if os.path.exists(OUT) else ""
        if current != text:
            print("ReferenceCatalogSeed.g.cs is out of date; run generate_reference_catalog_seed.py", file=sys.stderr)
            return 1
        print("ReferenceCatalogSeed.g.cs is up to date")
        return 0
    with open(OUT, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)
    counts = {k: len(v) for k, v in t.items()}
    print(json.dumps({"catalog_version": catalog_version, "tzdb_version": tzdb, "counts": counts, "digests": digests, "combined": combined}, indent=2))
    if warnings:
        print(f"{len(warnings)} CLDR inheritance markers replaced by English names (fix at source):", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
