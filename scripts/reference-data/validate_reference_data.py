#!/usr/bin/env python3
"""Validate the C14b reference-data seed sources (stdlib only).
Usage: python -I validate_reference_data.py [<reference_data_dir>]
Exit code 0 when every check passes, 1 otherwise."""
import json, os, re, sys, unicodedata

D = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
    os.path.dirname(os.path.abspath(__file__)), "..", "..", "src", "backend", "EnterpriseForms.Infrastructure",
    "Features", "Organizations", "ReferenceData")
errors = []


def err(m):
    errors.append(m)


def load(name):
    raw = open(os.path.join(D, name), "rb").read()
    text = raw.decode("utf-8")
    if b"\r" in raw:
        err("%s: contains CR (must be LF)" % name)
    if not text.endswith("\n"):
        err("%s: missing trailing newline" % name)
    if unicodedata.normalize("NFC", text) != text:
        err("%s: not NFC normalized" % name)
    doc = json.loads(text)
    if json.dumps(doc, ensure_ascii=False, indent=2) + "\n" != text:
        err("%s: not in canonical formatting (indent 2, ensure_ascii=False)" % name)
    return doc["rows"]


def names_ok(name, rows):
    for r in rows:
        for lang in ("en", "fr"):
            v = r.get("names", {}).get(lang)
            if not isinstance(v, str) or not v.strip() or v != v.strip():
                err("%s: %s missing/blank/untrimmed %s name" % (name, list(r.values())[0], lang))
            elif any(ch in v for ch in "↑∅↓"):
                err("%s: %s %s name contains a CLDR marker (%r)" % (name, list(r.values())[0], lang, v))


def unique(name, rows, key):
    vals = [tuple(r[k] for k in key) for r in rows]
    if len(set(vals)) != len(vals):
        err("%s: duplicate %s" % (name, key))


def sorted_by(name, rows, key):
    if rows != sorted(rows, key=key):
        err("%s: rows not in deterministic sorted order" % name)


regions = load("geographic_regions.json")
countries = load("countries.json")
divs = load("administrative_divisions.json")
zones = load("time_zone_catalog.json")
maps = load("time_zone_geographic_mappings.json")
langs = load("supported_languages.json")
dates = load("date_format_presets.json")
nums = load("number_format_presets.json")
affs = load("option_geographic_affinities.json")

for n, rows in (("regions", regions), ("countries", countries), ("divisions", divs), ("zones", zones), ("languages", langs),
                ("dates", dates), ("numbers", nums)):
    names_ok(n, rows)

region_codes = {r["region_code"] for r in regions}
unique("regions", regions, ["region_code"])
unique("countries", countries, ["country_code"])
for c in countries:
    if not re.fullmatch(r"[A-Z]{2}", c["country_code"]):
        err("country code format %s" % c["country_code"])
    if c["geographic_region_code"] not in region_codes:
        err("country %s unknown region" % c["country_code"])
codes = {c["country_code"] for c in countries}
if sorted(c["display_sort_order"] for c in countries) != list(range(1, len(countries) + 1)):
    err("country sort orders not 1..n")
if len(countries) != 19:
    err("expected 19 countries, got %d" % len(countries))

unique("divisions", divs, ["division_code"])
for d in divs:
    if not re.fullmatch(r"[A-Z]{2}-[A-Z0-9]{1,3}", d["division_code"]):
        err("division code format %s" % d["division_code"])
    if d["country_code"] not in codes:
        err("division %s unknown country" % d["division_code"])
    if not d["division_code"].startswith(d["country_code"] + "-"):
        err("division %s prefix != country" % d["division_code"])
    if not d["division_type_name"]:
        err("division %s no type" % d["division_code"])
CAN = {"AB", "BC", "MB", "NB", "NL", "NS", "NT", "NU", "ON", "PE", "QC", "SK", "YT"}
if {d["division_code"][3:] for d in divs if d["country_code"] == "CA"} != CAN:
    err("Canadian divisions are not exactly the 13 provinces and territories")
counts = {cc: sum(1 for d in divs if d["country_code"] == cc) for cc in ("CA", "US", "MX")}
if counts != {"CA": 13, "US": 57, "MX": 32}:
    err("division counts %s" % counts)
for cc in codes - {"CA", "US", "MX"}:
    if any(d["country_code"] == cc for d in divs):
        err("unexpected divisions for %s" % cc)
for cc in ("CA", "US", "MX"):
    orders = [d["display_sort_order"] for d in divs if d["country_code"] == cc]
    if orders != list(range(1, len(orders) + 1)):
        err("division sort orders for %s not 1..n in row order" % cc)


def strip(s):
    return "".join(c for c in unicodedata.normalize("NFD", s) if not unicodedata.combining(c)).casefold()


sorted_by("divisions", divs, lambda d: ([c["country_code"] for c in countries].index(d["country_code"]),
                                        strip(d["names"]["en"]), d["division_code"]))

zone_ids = {z["iana_time_zone_id"] for z in zones}
unique("zones", zones, ["iana_time_zone_id"])
if len(zones) != 321:
    err("expected 321 zones (38 existing + 283 tzdb 2026f), got %d" % len(zones))
if len({z["time_zone_sort_order"] for z in zones}) != len(zones):
    err("zone sort orders not unique")
EXISTING = ("America/Toronto America/Winnipeg America/Edmonton America/Vancouver America/Halifax America/St_Johns America/Regina "
            "America/Whitehorse America/Iqaluit America/New_York America/Chicago America/Denver America/Phoenix America/Los_Angeles "
            "America/Anchorage Pacific/Honolulu America/Mexico_City America/Monterrey America/Cancun America/Chihuahua America/Tijuana "
            "Europe/London Europe/Dublin Europe/Lisbon Europe/Paris Europe/Berlin Europe/Rome Europe/Madrid Europe/Amsterdam "
            "Europe/Brussels Europe/Zurich Europe/Vienna Europe/Stockholm Europe/Oslo Europe/Copenhagen Europe/Warsaw Europe/Helsinki").split()
for i, zid in enumerate(EXISTING, 1):
    if not any(z["iana_time_zone_id"] == zid and z["time_zone_sort_order"] == i for z in zones):
        err("existing zone %s must keep sort order %d" % (zid, i))
if not any(z["iana_time_zone_id"] == "Etc/UTC" and z["time_zone_sort_order"] == 99 for z in zones):
    err("Etc/UTC must keep sort order 99")
if any(z["time_zone_sort_order"] < 100 for z in zones if z["iana_time_zone_id"] not in EXISTING + ["Etc/UTC"]):
    err("appended zones must have sort order >= 100")
CANADIAN = ("America/Atikokan America/Blanc-Sablon America/Cambridge_Bay America/Creston America/Dawson America/Dawson_Creek "
            "America/Edmonton America/Fort_Nelson America/Glace_Bay America/Goose_Bay America/Halifax America/Inuvik America/Iqaluit "
            "America/Moncton America/Rankin_Inlet America/Regina America/Resolute America/St_Johns America/Swift_Current "
            "America/Toronto America/Vancouver America/Whitehorse America/Winnipeg").split()
mapped = {(m["iana_time_zone_id"], m["country_code"]) for m in maps}
for zid in CANADIAN:
    if zid not in zone_ids:
        err("Canadian tzdb zone %s missing from catalogue" % zid)
    if (zid, "CA") not in mapped:
        err("Canadian tzdb zone %s not mapped to CA" % zid)
sorted_by("zones", zones, lambda z: (z["time_zone_sort_order"], z["iana_time_zone_id"]))
for z in zones:
    if not re.fullmatch(r"[A-Za-z]+(/[A-Za-z0-9_+\-]+)+", z["iana_time_zone_id"]):
        err("zone id format %s" % z["iana_time_zone_id"])
unique("mappings", maps, ["iana_time_zone_id", "country_code"])
for m in maps:
    if m["iana_time_zone_id"] not in zone_ids:
        err("mapping unknown zone %s" % m["iana_time_zone_id"])
    if m["country_code"] not in codes:
        err("mapping unknown country %s" % m["country_code"])
    if m["source_name"] not in ("zone.tab", "zone1970.tab", "zone.tab+zone1970.tab"):
        err("mapping source %s" % m["source_name"])
sorted_by("mappings", maps, lambda m: ([z["iana_time_zone_id"] for z in zones].index(m["iana_time_zone_id"]),
                                       m["mapping_sort_order"]))
for z in zones:
    if z["iana_time_zone_id"] in EXISTING and not any(m["iana_time_zone_id"] == z["iana_time_zone_id"] and m["is_regional_catalog_country"] for m in maps):
        err("zone %s has no mapping to its RegionalCatalog country" % z["iana_time_zone_id"])

unique("languages", langs, ["language_code"])
if [l["language_code"] for l in langs] != ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"]:
    err("language list/order differs from FormLanguages.All")
unique("dates", dates, ["date_format_preset_key"])
unique("numbers", nums, ["number_format_preset_key"])
if len(dates) != 6 or len(nums) != 7:
    err("preset counts")
for p in dates + nums:
    if not re.fullmatch(r"[a-z]{2,3}-[A-Z]{2}", p["intl_locale_tag"]):
        err("locale tag %s" % p["intl_locale_tag"])
keys = {"date_format_preset": {p["date_format_preset_key"] for p in dates}, "number_format_preset": {p["number_format_preset_key"] for p in nums}}
unique("affinities", affs, ["catalog_type_key", "catalog_option_key", "country_code"])
for a in affs:
    if a["catalog_option_key"] not in keys.get(a["catalog_type_key"], set()):
        err("affinity unknown option %s" % a["catalog_option_key"])
    if a["country_code"] not in codes:
        err("affinity unknown country %s" % a["country_code"])
sorted_by("affinities", affs, lambda a: (a["catalog_type_key"], a["catalog_option_key"], a["country_code"]))

if errors:
    print("FAILED (%d):" % len(errors))
    for e in errors:
        print(" -", e)
    sys.exit(1)
print("OK: %d regions, %d countries, %d divisions (%s), %d zones, %d mappings, %d languages, %d date presets, "
      "%d number presets, %d affinities" % (len(regions), len(countries), len(divs), counts, len(zones), len(maps), len(langs),
                                           len(dates), len(nums), len(affs)))
