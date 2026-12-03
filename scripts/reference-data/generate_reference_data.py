#!/usr/bin/env python3
"""Deterministic generator for the C14b reference-data seed sources (stdlib only).

Usage: python -I generate_reference_data.py <raw_dir> <out_dir>
<raw_dir> holds local copies of: zone.tab, zone1970.tab (IANA tzdb), cldr_en.xml, cldr_fr.xml (CLDR common/subdivisions),
main_en.xml, main_fr.xml (CLDR common/main). Nothing is downloaded or sent anywhere by this script.
The keys, codes and sort orders below are transcribed from RegionalCatalog.cs (version 2026.11.1) and are stable identifiers.
"""
import json, os, re, sys, unicodedata

RAW, OUT = sys.argv[1], sys.argv[2]
CATALOG_VERSION = "2026.11.1"


def rd(n):
    return open(os.path.join(RAW, n), encoding="utf-8").read()


def nfc(s):
    return unicodedata.normalize("NFC", s)


def strip(s):
    return "".join(c for c in unicodedata.normalize("NFD", s) if not unicodedata.combining(c)).casefold()


def cldr(xml, attr, code):
    m = re.search(r'<%s type="%s"(?: (?!alt=)[^>]*)?>([^<]*)<' % (attr, code), xml)
    return m.group(1) if m else None


SUB_EN, SUB_FR = rd("cldr_en.xml"), rd("cldr_fr.xml")
MAIN_EN, MAIN_FR = rd("main_en.xml"), rd("main_fr.xml")

# ---- regions -------------------------------------------------------------------------------------------------------
REGIONS = [
    ("NORTH_AMERICA", "NorthAmerica", 1, "North America", "Amérique du Nord"),
    ("EUROPE", "Europe", 2, "Europe", "Europe"),
]
# ---- countries (RegionalCatalog.CountryList: code, English name, legacy region, sort order) -------------------------
COUNTRIES = [("CA", "Canada", "NorthAmerica", 1), ("US", "United States", "NorthAmerica", 2), ("MX", "Mexico", "NorthAmerica", 3),
             ("GB", "United Kingdom", "Europe", 4), ("IE", "Ireland", "Europe", 5), ("FR", "France", "Europe", 6),
             ("DE", "Germany", "Europe", 7), ("IT", "Italy", "Europe", 8), ("ES", "Spain", "Europe", 9),
             ("PT", "Portugal", "Europe", 10), ("NL", "Netherlands", "Europe", 11), ("BE", "Belgium", "Europe", 12),
             ("CH", "Switzerland", "Europe", 13), ("AT", "Austria", "Europe", 14), ("SE", "Sweden", "Europe", 15),
             ("NO", "Norway", "Europe", 16), ("DK", "Denmark", "Europe", 17), ("FI", "Finland", "Europe", 18),
             ("PL", "Poland", "Europe", 19)]
TOP_LEVEL = {"CA": 1, "MX": 3, "US": 4}  # section 4F top-level order Canada, Europe (region = 2), Mexico, United States
regmap = {r[1]: r[0] for r in REGIONS}

# ---- administrative divisions ---------------------------------------------------------------------------------------
CA = {  # official English / official Government of Canada French names (take precedence over CLDR)
    "AB": ("Province", "Alberta", "Alberta"), "BC": ("Province", "British Columbia", "Colombie-Britannique"),
    "MB": ("Province", "Manitoba", "Manitoba"), "NB": ("Province", "New Brunswick", "Nouveau-Brunswick"),
    "NL": ("Province", "Newfoundland and Labrador", "Terre-Neuve-et-Labrador"),
    "NS": ("Province", "Nova Scotia", "Nouvelle-Écosse"),
    "NT": ("Territory", "Northwest Territories", "Territoires du Nord-Ouest"), "NU": ("Territory", "Nunavut", "Nunavut"),
    "ON": ("Province", "Ontario", "Ontario"), "PE": ("Province", "Prince Edward Island", "Île-du-Prince-Édouard"),
    "QC": ("Province", "Quebec", "Québec"), "SK": ("Province", "Saskatchewan", "Saskatchewan"),
    "YT": ("Territory", "Yukon", "Yukon")}
US_STATES = ("AL AK AZ AR CA CO CT DE FL GA HI ID IL IN IA KS KY LA ME MD MA MI MN MS MO MT NE NV NH NJ NM NY NC ND OH OK "
             "OR PA RI SC SD TN TX UT VT VA WA WV WI WY").split()
US_OVERRIDE = {  # code: (type, en, fr); None = take CLDR
    "GA": (None, None, "Géorgie"), "HI": (None, None, "Hawaï"), "WA": (None, None, "État de Washington"),
    "DC": ("FederalDistrict", "District of Columbia", "District de Columbia"),
    "AS": ("Territory", "American Samoa", "Samoa américaines"), "GU": ("Territory", "Guam", "Guam"),
    "MP": ("Territory", "Northern Mariana Islands", "Îles Mariannes du Nord"),
    "PR": ("Territory", "Puerto Rico", "Porto Rico"),
    "UM": ("OutlyingArea", "United States Minor Outlying Islands", "Îles mineures éloignées des États-Unis"),
    "VI": ("Territory", "U.S. Virgin Islands", "Îles Vierges des États-Unis")}
MX_CODES = ("AGU BCN BCS CAM CHP CHH CMX COA COL DUR GUA GRO HID JAL MEX MIC MOR NAY NLE OAX PUE QUE ROO SLP SIN SON TAB "
            "TAM TLA VER YUC ZAC").split()
MX_OVERRIDE = {"CMX": ("FederalEntity", "Mexico City", "Ville de Mexico"), "MEX": (None, "State of Mexico", "État de Mexico"),
               "AGU": (None, "Aguascalientes", "Aguascalientes")}
divisions = []


def add_div(cc, code, typ, en, fr):
    divisions.append({"country_code": cc, "division_code": "%s-%s" % (cc, code), "division_type_name": typ,
                      "names": {"en": nfc(en), "fr": nfc(fr)}})


for c, (t, en, fr) in CA.items():
    add_div("CA", c, t, en, fr)
for c in US_STATES + ["DC", "AS", "GU", "MP", "PR", "UM", "VI"]:
    o = US_OVERRIDE.get(c, (None, None, None))
    add_div("US", c, o[0] or "State", o[1] or cldr(SUB_EN, "subdivision", "us" + c.lower()),
            o[2] or cldr(SUB_FR, "subdivision", "us" + c.lower()))
for c in MX_CODES:
    o = MX_OVERRIDE.get(c, (None, None, None))
    add_div("MX", c, o[0] or "State", o[1] or cldr(SUB_EN, "subdivision", "mx" + c.lower()),
            o[2] or cldr(SUB_FR, "subdivision", "mx" + c.lower()))
corder = {c[0]: i for i, c in enumerate(COUNTRIES)}
divisions.sort(key=lambda d: (corder[d["country_code"]], strip(d["names"]["en"]), d["division_code"]))
per = {}
for d in divisions:
    per[d["country_code"]] = per.get(d["country_code"], 0) + 1
    d["display_sort_order"] = per[d["country_code"]]

# ---- zones -------------------------------------------------------------------------------------------------------------
ZONES = [  # id, English name (RegionalCatalog), French name, countries, sort order
    ("America/Toronto", "Eastern Time (Toronto)", "Heure de l'Est (Toronto)", ["CA"], 1),
    ("America/Winnipeg", "Central Time (Winnipeg)", "Heure du Centre (Winnipeg)", ["CA"], 2),
    ("America/Edmonton", "Mountain Time (Edmonton)", "Heure des Rocheuses (Edmonton)", ["CA"], 3),
    ("America/Vancouver", "Pacific Time (Vancouver)", "Heure du Pacifique (Vancouver)", ["CA"], 4),
    ("America/Halifax", "Atlantic Time (Halifax)", "Heure de l'Atlantique (Halifax)", ["CA"], 5),
    ("America/St_Johns", "Newfoundland Time (St. John's)", "Heure de Terre-Neuve (St. John's)", ["CA"], 6),
    ("America/Regina", "Central Standard Time (Regina)", "Heure normale du Centre (Regina)", ["CA"], 7),
    ("America/Whitehorse", "Yukon Time (Whitehorse)", "Heure du Yukon (Whitehorse)", ["CA"], 8),
    ("America/Iqaluit", "Eastern Time (Iqaluit)", "Heure de l'Est (Iqaluit)", ["CA"], 9),
    ("America/New_York", "Eastern Time (New York)", "Heure de l'Est (New York)", ["US"], 10),
    ("America/Chicago", "Central Time (Chicago)", "Heure du Centre (Chicago)", ["US"], 11),
    ("America/Denver", "Mountain Time (Denver)", "Heure des Rocheuses (Denver)", ["US"], 12),
    ("America/Phoenix", "Mountain Standard Time (Phoenix)", "Heure normale des Rocheuses (Phoenix)", ["US"], 13),
    ("America/Los_Angeles", "Pacific Time (Los Angeles)", "Heure du Pacifique (Los Angeles)", ["US"], 14),
    ("America/Anchorage", "Alaska Time (Anchorage)", "Heure de l'Alaska (Anchorage)", ["US"], 15),
    ("Pacific/Honolulu", "Hawaii Time (Honolulu)", "Heure d'Hawaï (Honolulu)", ["US"], 16),
    ("America/Mexico_City", "Central Time (Mexico City)", "Heure du Centre (Mexico)", ["MX"], 17),
    ("America/Monterrey", "Central Time (Monterrey)", "Heure du Centre (Monterrey)", ["MX"], 18),
    ("America/Cancun", "Eastern Standard Time (Cancún)", "Heure normale de l'Est (Cancún)", ["MX"], 19),
    ("America/Chihuahua", "Mountain Time (Chihuahua)", "Heure des Rocheuses (Chihuahua)", ["MX"], 20),
    ("America/Tijuana", "Pacific Time (Tijuana)", "Heure du Pacifique (Tijuana)", ["MX"], 21),
    ("Europe/London", "UK Time (London)", "Heure du Royaume-Uni (Londres)", ["GB"], 22),
    ("Europe/Dublin", "Irish Time (Dublin)", "Heure d'Irlande (Dublin)", ["IE"], 23),
    ("Europe/Lisbon", "Western European Time (Lisbon)", "Heure de l'Europe de l'Ouest (Lisbonne)", ["PT"], 24),
    ("Europe/Paris", "Central European Time (Paris)", "Heure de l'Europe centrale (Paris)", ["FR"], 25),
    ("Europe/Berlin", "Central European Time (Berlin)", "Heure de l'Europe centrale (Berlin)", ["DE"], 26),
    ("Europe/Rome", "Central European Time (Rome)", "Heure de l'Europe centrale (Rome)", ["IT"], 27),
    ("Europe/Madrid", "Central European Time (Madrid)", "Heure de l'Europe centrale (Madrid)", ["ES"], 28),
    ("Europe/Amsterdam", "Central European Time (Amsterdam)", "Heure de l'Europe centrale (Amsterdam)", ["NL"], 29),
    ("Europe/Brussels", "Central European Time (Brussels)", "Heure de l'Europe centrale (Bruxelles)", ["BE"], 30),
    ("Europe/Zurich", "Central European Time (Zurich)", "Heure de l'Europe centrale (Zurich)", ["CH"], 31),
    ("Europe/Vienna", "Central European Time (Vienna)", "Heure de l'Europe centrale (Vienne)", ["AT"], 32),
    ("Europe/Stockholm", "Central European Time (Stockholm)", "Heure de l'Europe centrale (Stockholm)", ["SE"], 33),
    ("Europe/Oslo", "Central European Time (Oslo)", "Heure de l'Europe centrale (Oslo)", ["NO"], 34),
    ("Europe/Copenhagen", "Central European Time (Copenhagen)", "Heure de l'Europe centrale (Copenhague)", ["DK"], 35),
    ("Europe/Warsaw", "Central European Time (Warsaw)", "Heure de l'Europe centrale (Varsovie)", ["PL"], 36),
    ("Europe/Helsinki", "Eastern European Time (Helsinki)", "Heure de l'Europe de l'Est (Helsinki)", ["FI"], 37),
    ("Etc/UTC", "Coordinated Universal Time (UTC)", "Temps universel coordonné (UTC)", [], 99)]
catcc = {c[0] for c in COUNTRIES}
zids = {z[0] for z in ZONES}


def parse_tab(name):
    rows = []
    for ln in rd(name).splitlines():
        if not ln or ln.startswith("#"):
            continue
        f = ln.split("\t")
        rows.append((f[0].split(","), f[2]))
    return rows


Z = parse_tab("zone.tab")
Z1970 = parse_tab("zone1970.tab")
src = {}  # (zone, cc) -> set(sources)
for ccs, z in Z:
    for c in ccs:
        src.setdefault((z, c), set()).add("zone.tab")
for ccs, z in Z1970:
    for c in ccs:
        src.setdefault((z, c), set()).add("zone1970.tab")
# ---- full IANA set: 38 existing zones first, then every canonical zone.tab/zone1970.tab zone --------------------------------
import xml.etree.ElementTree as ET


def exemplars(name):
    out = {}
    for z in ET.parse(os.path.join(RAW, name)).getroot().iter("zone"):
        e = z.find("exemplarCity")
        if e is not None and e.get("alt") is None and e.text:
            out[z.get("type")] = e.text  # may be the CLDR inheritance marker; resolved below
    return out


EX_EN, EX_FR = exemplars("main_en.xml"), exemplars("main_fr.xml")
cat_index = {c[0]: i for i, c in enumerate(COUNTRIES)}
first_cc = {}
for ccs, z in Z1970 + Z:  # zone1970 first listing wins, zone.tab only fills zones zone1970 does not carry
    first_cc.setdefault(z, ccs[0])
# zone1970.tab (canonical zones, no aliases) plus zone.tab zones of catalogue countries that zone1970.tab merged away (needed so
# every mapping row has a catalogue zone; Atikokan, Creston, Blanc-Sablon, Busingen are tzdb links listed by zone.tab)
extra = {z for _, z in Z1970} | {z for ccs, z in Z if any(c in catcc for c in ccs)}
extra = sorted(z for z in extra if z not in zids)
extra.sort(key=lambda z: ((cat_index[first_cc[z]], z) if first_cc.get(z) in cat_index else (100 + ord(first_cc[z][0]) * 100 + ord(first_cc[z][1]), z)))
MARKERS = ("↑↑↑", "∅∅∅")  # CLDR inheritance (up arrows) and "not present" markers
fallback_en, fallback_fr, inherited_en, inherited_fr = [], [], [], []
EXTRA_ZONES = []
for i, z in enumerate(extra):
    seg = z.split("/")[-1].replace("_", " ")
    # CLDR inheritance: the marker (or an absent entry) means "inherit from the parent locale chain"; for exemplarCity the root
    # value is the IANA city segment with underscores replaced by spaces.
    en = EX_EN.get(z)
    if en in MARKERS:
        inherited_en.append(z)
    if not en or en in MARKERS:
        en = seg
        fallback_en.append(z)
    fr = EX_FR.get(z)
    if fr in MARKERS:
        inherited_fr.append(z)
    if not fr or fr in MARKERS:
        fr = seg
        fallback_fr.append(z)
    assert en not in MARKERS and fr not in MARKERS
    EXTRA_ZONES.append((z, nfc(en), nfc(fr), [], 100 + i))
ALL_ZONES = ZONES + EXTRA_ZONES
all_zids = {z[0] for z in ALL_ZONES}
mappings, notes = [], []
for zid, en, fr, primary, order in ALL_ZONES:
    pairs = sorted(c for (z, c) in src if z == zid and c in catcc)
    ordered = [c for c in primary if c in pairs] + [c for c in pairs if c not in primary]
    for p in primary:
        if p not in pairs:
            notes.append("%s: RegionalCatalog country %s absent from tzdb zone.tab/zone1970.tab" % (zid, p))
    for i, c in enumerate(ordered, 1):
        mappings.append({"iana_time_zone_id": zid, "country_code": c, "mapping_sort_order": i,
                         "source_name": "+".join(sorted(src[(zid, c)])), "is_regional_catalog_country": c in primary})
    if zid != "Etc/UTC" and not any(z == zid for (z, _) in src):
        notes.append("%s: not present in tzdb tab files" % zid)
gaps, gaps1970 = {}, {}
for rows, target in ((Z, gaps), (Z1970, gaps1970)):
    for ccs, z in rows:
        for c in ccs:
            if c in catcc and z not in all_zids:
                target.setdefault(c, set()).add(z)

# ---- languages -------------------------------------------------------------------------------------------------------
LANGS = [("en", "English", "English", 1), ("fr", "French", "Français", 2), ("es", "Spanish", "Español", 3),
         ("it", "Italian", "Italiano", 4), ("zh-Hans", "Simplified Chinese", "简体中文", 5), ("de", "German", "Deutsch", 6),
         ("pt", "Portuguese", "Português", 7), ("ar", "Arabic", "العربية", 8), ("hi", "Hindi", "हिन्दी", 9),
         ("ru", "Russian", "Русский", 10)]


def frlang(code):
    v = cldr(MAIN_FR, "language", code.replace("-", "_"))
    return v[0].upper() + v[1:]


languages = [{"language_code": c, "native_language_name": nfc(nat), "display_sort_order": o,
              "is_interface_language": c in ("en", "fr"), "names": {"en": en, "fr": nfc(frlang(c))}}
             for c, en, nat, o in LANGS]

# ---- presets ---------------------------------------------------------------------------------------------------------
DATES = [("iso-24h", "2026-11-03, 24-hour clock", "2026-11-03, format 24 heures", "en-CA", "2-digit", "h23", 1),
         ("iso-12h", "2026-11-03, 12-hour clock", "2026-11-03, format 12 heures", "en-CA", "2-digit", "h12", 2),
         ("dmy-24h", "03/11/2026, 24-hour clock", "03/11/2026, format 24 heures", "en-GB", "2-digit", "h23", 3),
         ("mdy-12h", "11/03/2026, 12-hour clock", "11/03/2026, format 12 heures", "en-US", "2-digit", "h12", 4),
         ("dmy-text-24h", "03 Nov 2026, 24-hour clock", "03 nov. 2026, format 24 heures", "en-GB", "short", "h23", 5),
         ("mdy-text-12h", "Nov 3, 2026, 12-hour clock", "3 nov. 2026, format 12 heures", "en-US", "short", "h12", 6)]
NUMS = [("en-ca", "1,234.56 (Canada, English)", "1,234.56 (Canada, anglais)", "en-CA", "1,234.56", 1),
        ("fr-ca", "1 234,56 (Canada, French)", "1 234,56 (Canada, français)", "fr-CA", "1 234,56", 2),
        ("en-us", "1,234.56 (United States)", "1,234.56 (États-Unis)", "en-US", "1,234.56", 3),
        ("es-mx", "1,234.56 (Mexico)", "1,234.56 (Mexique)", "es-MX", "1,234.56", 4),
        ("de-de", "1.234,56 (Germany)", "1.234,56 (Allemagne)", "de-DE", "1.234,56", 5),
        ("fr-fr", "1 234,56 (France)", "1 234,56 (France)", "fr-FR", "1 234,56", 6),
        ("en-in", "1,23,456.78 (India grouping)", "1,23,456.78 (groupement indien)", "en-IN", "1,23,456.78", 7)]
date_presets = [{"date_format_preset_key": k, "intl_locale_tag": l, "preset_format_options": {"month_style": m, "hour_cycle": h},
                 "display_sort_order": o, "names": {"en": en, "fr": nfc(fr)}} for k, en, fr, l, m, h, o in DATES]
num_presets = [{"number_format_preset_key": k, "intl_locale_tag": l, "preset_format_options": {"example_text": ex},
                "display_sort_order": o, "names": {"en": en, "fr": nfc(fr)}} for k, en, fr, l, ex, o in NUMS]
AFF = [("number_format_preset", "en-ca", "CA", "intl_locale_tag en-CA"),
       ("number_format_preset", "fr-ca", "CA", "intl_locale_tag fr-CA (Canadian French)"),
       ("number_format_preset", "en-us", "US", "intl_locale_tag en-US"),
       ("number_format_preset", "es-mx", "MX", "intl_locale_tag es-MX"),
       ("number_format_preset", "de-de", "DE", "intl_locale_tag de-DE"),
       ("number_format_preset", "fr-fr", "FR", "intl_locale_tag fr-FR"),
       ("date_format_preset", "iso-24h", "CA", "intl_locale_tag en-CA"),
       ("date_format_preset", "iso-12h", "CA", "intl_locale_tag en-CA"),
       ("date_format_preset", "dmy-24h", "GB", "intl_locale_tag en-GB"),
       ("date_format_preset", "dmy-text-24h", "GB", "intl_locale_tag en-GB"),
       ("date_format_preset", "mdy-12h", "US", "intl_locale_tag en-US"),
       ("date_format_preset", "mdy-text-12h", "US", "intl_locale_tag en-US")]
affinities = [{"catalog_type_key": t, "catalog_option_key": k, "country_code": c, "affinity_priority": 1, "basis_text": b}
              for t, k, c, b in AFF]
affinities.sort(key=lambda a: (a["catalog_type_key"], a["catalog_option_key"], a["country_code"]))

# ---- countries / regions -----------------------------------------------------------------------------------------------
countries = []
for c, en, reg, o in COUNTRIES:
    fr = cldr(MAIN_FR, "territory", c)
    assert fr, c
    countries.append({"country_code": c, "geographic_region_code": regmap[reg], "display_sort_order": o,
                      "top_level_choice_order": TOP_LEVEL.get(c), "names": {"en": en, "fr": nfc(fr)}})
regions = [{"region_code": r, "legacy_region_code": l, "display_sort_order": o,
            "top_level_choice_order": 2 if r == "EUROPE" else None, "names": {"en": en, "fr": nfc(fr)}}
           for r, l, o, en, fr in REGIONS]
zones = [{"iana_time_zone_id": i, "time_zone_sort_order": o, "names": {"en": en, "fr": nfc(fr)}} for i, en, fr, _, o in ALL_ZONES]


# ---- C-233 AI French review overrides (NOT CLDR) ------------------------------------------------------------------------------
# Reviewed French (Canada) names that replace the generated or hand-written value: (key, value before review, reviewed value).
# Applied last; the generator asserts the "before" value so a change of inputs is noticed. Source: the C-233 AI linguistic review
# (refdata_applied.json), 55 names: 49 time zones, 6 date-format presets.
FR_REVIEW_ZONES = [
    ("America/Indiana/Knox", "Knox [Indiana]", "Knox (Indiana)"),
    ("America/Indiana/Marengo", "Marengo [Indiana]", "Marengo (Indiana)"),
    ("America/Indiana/Petersburg", "Petersburg [Indiana]", "Petersburg (Indiana)"),
    ("America/Indiana/Tell_City", "Tell City [Indiana]", "Tell City (Indiana)"),
    ("America/Indiana/Vevay", "Vevay [Indiana]", "Vevay (Indiana)"),
    ("America/Indiana/Vincennes", "Vincennes [Indiana]", "Vincennes (Indiana)"),
    ("America/Indiana/Winamac", "Winamac [Indiana]", "Winamac (Indiana)"),
    ("America/Kentucky/Monticello", "Monticello [Kentucky]", "Monticello (Kentucky)"),
    ("America/Bahia_Banderas", "Bahia de Banderas", "Bahía de Banderas"),
    ("America/Ciudad_Juarez", "Ciudad Juarez", "Ciudad Juárez"),
    ("America/Mazatlan", "Mazatlan", "Mazatlán"),
    ("America/Merida", "Merida", "Mérida"),
    ("Europe/Busingen", "Busingen", "Büsingen"),
    ("Europe/Tirane", "Tirane", "Tirana"),
    ("America/Argentina/Cordoba", "Cordoba", "Córdoba"),
    ("America/Argentina/Rio_Gallegos", "Rio Gallegos", "Río Gallegos"),
    ("America/Argentina/Tucuman", "Tucuman", "Tucumán"),
    ("Antarctica/Macquarie", "Macquarie", "Île Macquarie"),
    ("Australia/Lord_Howe", "Lord Howe", "Île Lord Howe"),
    ("America/Araguaina", "Araguaina", "Araguaína"),
    ("America/Belem", "Belem", "Belém"),
    ("America/Cuiaba", "Cuiaba", "Cuiabá"),
    ("America/Eirunepe", "Eirunepe", "Eirunepé"),
    ("America/Maceio", "Maceio", "Maceió"),
    ("America/Manaus", "Manaos", "Manaus"),
    ("America/Santarem", "Santarem", "Santarém"),
    ("America/Sao_Paulo", "Sao Paulo", "São Paulo"),
    ("America/Bogota", "Bogota", "Bogotá"),
    ("Pacific/Galapagos", "Galapagos", "Îles Galápagos"),
    ("Atlantic/Faroe", "Faroe", "Féroé"),
    ("Asia/Kolkata", "Kolkata", "Calcutta"),
    ("Indian/Chagos", "Chagos", "Archipel des Chagos"),
    ("Asia/Almaty", "Alma Ata", "Almaty"),
    ("Asia/Aqtobe", "Aktioubinsk", "Aktobe"),
    ("Asia/Oral", "Ouralsk", "Oral"),
    ("Asia/Qyzylorda", "Kzyl Orda", "Kyzylorda"),
    ("Pacific/Kwajalein", "Kwajalein", "Atoll de Kwajalein"),
    ("Asia/Yangon", "Yangon", "Rangoun"),
    ("Asia/Macau", "Macau", "Macao"),
    ("Pacific/Noumea", "Noumea", "Nouméa"),
    ("Pacific/Norfolk", "Norfolk", "Île Norfolk"),
    ("Asia/Kathmandu", "Kathmandu", "Katmandou"),
    ("Pacific/Chatham", "Chatham", "Îles Chatham"),
    ("Pacific/Marquesas", "Marquises", "Îles Marquises"),
    ("Pacific/Pitcairn", "Pitcairn", "Îles Pitcairn"),
    ("America/Asuncion", "Asuncion", "Asunción"),
    ("Africa/Sao_Tome", "Sao Tome", "São Tomé"),
    ("Africa/Ndjamena", "Ndjamena", "N'Djamena"),
    ("Asia/Ho_Chi_Minh", "Ho Chi Minh", "Hô-Chi-Minh-Ville"),
]
FR_REVIEW_DATE_PRESETS = [
    ("iso-24h", "2026-11-03, format 24 heures", "2026-11-03, horloge de 24 heures"),
    ("iso-12h", "2026-11-03, format 12 heures", "2026-11-03, horloge de 12 heures"),
    ("dmy-24h", "03/11/2026, format 24 heures", "03/11/2026, horloge de 24 heures"),
    ("mdy-12h", "11/03/2026, format 12 heures", "11/03/2026, horloge de 12 heures"),
    ("dmy-text-24h", "03 nov. 2026, format 24 heures", "03 Nov 2026, horloge de 24 heures"),
    ("mdy-text-12h", "3 nov. 2026, format 12 heures", "Nov 3, 2026, horloge de 12 heures"),
]
for _rows, _key, _overrides in ((zones, "iana_time_zone_id", FR_REVIEW_ZONES), (date_presets, "date_format_preset_key", FR_REVIEW_DATE_PRESETS)):
    _by = {r[_key]: r for r in _rows}
    for _k, _before, _after in _overrides:
        assert _by[_k]["names"]["fr"] == _before, (_k, _by[_k]["names"]["fr"])
        _by[_k]["names"]["fr"] = nfc(_after)


def dump(name, rows):
    doc = {"catalog_version": CATALOG_VERSION, "rows": rows}
    with open(os.path.join(OUT, name), "w", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(doc, ensure_ascii=False, indent=2) + "\n")


os.makedirs(OUT, exist_ok=True)
dump("geographic_regions.json", regions)
dump("countries.json", countries)
dump("administrative_divisions.json", divisions)
dump("time_zone_catalog.json", zones)
dump("time_zone_geographic_mappings.json", mappings)
dump("supported_languages.json", languages)
dump("date_format_presets.json", date_presets)
dump("number_format_presets.json", num_presets)
dump("option_geographic_affinities.json", affinities)
print({k: len(v) for k, v in [("regions", regions), ("countries", countries), ("divisions", divisions), ("zones", zones),
                              ("mappings", mappings), ("languages", languages), ("date", date_presets),
                              ("number", num_presets), ("affinities", affinities)]})
print("notes:", notes)
print("gaps zone.tab:", {c: len(v) for c, v in gaps.items()})
print("gaps zone1970:", {c: len(v) for c, v in gaps1970.items()})
print("CLDR en fallbacks (%d):" % len(fallback_en), ", ".join(fallback_en))
print("marker-inherited en/fr: %d / %d" % (len(inherited_en), len(inherited_fr)))
print("CLDR fr fallbacks to root segment (%d):" % len(fallback_fr), ", ".join(fallback_fr))
