#!/usr/bin/env python3
"""Generates trust_authority/organization-catalog-v1.test-vectors.json from the Python reference (organization_catalog_v1.py).

The C# encoder (EnterpriseForms.Integrity.Catalogs.OrganizationCatalogDigestV1) is checked against the committed JSON by
tests/integrity/EnterpriseForms.Integrity.Tests/OrganizationCatalogV1VectorTests.cs, and verify_organization_catalog_vectors.py
recomputes the JSON with this reference: two independent implementations agree on fixed inputs. Fixed identifiers only; no randomness.
Run: python scripts/integrity/generate_organization_catalog_vectors.py
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import organization_catalog_v1 as oc  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "trust_authority" / "organization-catalog-v1.test-vectors.json"

ORG = "0192a5d4-1f00-7000-8000-000000000001"
OTHER_ORG = "0192a5d4-1f00-7000-8000-000000000002"


def u(n: int) -> str:
    return f"0192a5d4-2f00-7000-8000-{n:012x}"


POSITIVE = [
    ("OCV1-EMPTY-TIME-ZONE", ORG, {"catalog_type_key": "TIME_ZONE"}),
    ("OCV1-EMPTY-TIME-ZONE-OTHER-ORGANIZATION", OTHER_ORG, {"catalog_type_key": "TIME_ZONE"}),
    ("OCV1-EMPTY-ORGANIZATION-DEFAULTS-NO-SETTINGS-ROW", ORG, {"catalog_type_key": "ORGANIZATION_DEFAULTS"}),
    ("OCV1-TIME-ZONE-POLICIES-UNSORTED-INPUT", ORG, {"catalog_type_key": "TIME_ZONE", "option_policies": [
        {"catalog_option_id": u(0x30), "is_option_enabled": False, "catalog_option_key": "America/Vancouver"},
        {"catalog_option_id": u(0x10), "is_option_enabled": True, "catalog_option_key": "America/Toronto"},
        {"catalog_option_id": u(0x20), "is_option_enabled": False, "catalog_option_key": "America/Winnipeg"},
    ]}),
    ("OCV1-TIME-ZONE-POLICIES-SORTED-INPUT", ORG, {"catalog_type_key": "TIME_ZONE", "option_policies": [
        {"catalog_option_id": u(0x10), "is_option_enabled": True, "catalog_option_key": "America/Toronto"},
        {"catalog_option_id": u(0x20), "is_option_enabled": False, "catalog_option_key": "America/Winnipeg"},
        {"catalog_option_id": u(0x30), "is_option_enabled": False, "catalog_option_key": "America/Vancouver"},
    ]}),
    ("OCV1-LANGUAGE-FRENCH-DISABLED", ORG, {"catalog_type_key": "LANGUAGE", "option_policies": [
        {"catalog_option_id": u(0x41), "is_option_enabled": False, "catalog_option_key": "fr"},
    ]}),
    ("OCV1-ADMINISTRATIVE-DIVISION", ORG, {"catalog_type_key": "ADMINISTRATIVE_DIVISION", "option_policies": [
        {"catalog_option_id": u(0x51), "is_option_enabled": False, "catalog_option_key": "CA-QC"},
        {"catalog_option_id": u(0x52), "is_option_enabled": True, "catalog_option_key": "CA-ON"},
    ]}),
    ("OCV1-LIST-OPTION", ORG, {"catalog_type_key": "LIST_OPTION", "option_policies": [
        {"catalog_option_id": u(0x61), "is_option_enabled": False},
    ]}),
    ("OCV1-FIELD-OPTION", ORG, {"catalog_type_key": "FIELD_OPTION", "option_policies": [
        {"catalog_option_id": u(0x72), "is_option_enabled": False, "form_definition_id": u(0x7f)},
        {"catalog_option_id": u(0x71), "is_option_enabled": True, "form_definition_id": u(0x7f)},
    ]}),
    ("OCV1-ORGANIZATION-DEFAULTS-WITH-LIST-CONFIGURATIONS", ORG, {"catalog_type_key": "ORGANIZATION_DEFAULTS",
        "organization_defaults": {"default_country_code": "CA", "default_region_id": None, "default_iana_time_zone_id": "America/Toronto",
                                  "default_language_code": "en", "default_date_format_preset_key": "iso-24h", "default_number_format_preset_key": "en-ca"},
        "list_configurations": [
            {"organization_list_configuration_id": u(0x82), "option_list_id": u(0x8a), "is_list_enabled": False, "default_option_list_item_id": None},
            {"organization_list_configuration_id": u(0x81), "option_list_id": u(0x8b), "is_list_enabled": True, "default_option_list_item_id": u(0x8c)},
        ]}),
    ("OCV1-ORGANIZATION-DEFAULTS-WITH-REGION", ORG, {"catalog_type_key": "ORGANIZATION_DEFAULTS",
        "organization_defaults": {"default_country_code": "FR", "default_region_id": u(0x91), "default_iana_time_zone_id": "Europe/Paris",
                                  "default_language_code": "fr", "default_date_format_preset_key": "dmy-24h", "default_number_format_preset_key": "fr-fr"}}),
    ("OCV1-LIST-DEPENDENCY", ORG, {"catalog_type_key": "LIST_DEPENDENCY", "list_dependencies": [
        {"list_option_dependency_id": u(0xa2), "parent_option_list_item_id": u(0xa8), "child_option_list_item_id": u(0xa9), "dependency_sort_order": 2},
        {"list_option_dependency_id": u(0xa1), "parent_option_list_item_id": u(0xa8), "child_option_list_item_id": u(0xaa), "dependency_sort_order": -1},
    ]}),
    ("OCV1-OPTION-AFFINITY", ORG, {"catalog_type_key": "OPTION_AFFINITY", "option_affinities": [
        {"option_geographic_affinity_id": u(0xb2), "catalog_type_key": "NUMBER_FORMAT", "catalog_option_id": u(0xb8), "country_id": u(0xb9), "geographic_region_id": None, "affinity_priority": 0},
        {"option_geographic_affinity_id": u(0xb1), "catalog_type_key": "LIST_OPTION", "catalog_option_id": u(0xba), "country_id": None, "geographic_region_id": u(0xbb), "affinity_priority": 1},
    ]}),
]

NEGATIVE = [
    ("OCV1-NEG-UNKNOWN-TYPE", {"catalog_type_key": "CURRENCY"}),
    ("OCV1-NEG-DUPLICATE-OPTION", {"catalog_type_key": "LIST_OPTION", "option_policies": [
        {"catalog_option_id": u(1), "is_option_enabled": False}, {"catalog_option_id": u(1), "is_option_enabled": True}]}),
    ("OCV1-NEG-REFERENCE-WITHOUT-KEY", {"catalog_type_key": "COUNTRY", "option_policies": [{"catalog_option_id": u(1), "is_option_enabled": False}]}),
    ("OCV1-NEG-LIST-OPTION-WITH-KEY", {"catalog_type_key": "LIST_OPTION", "option_policies": [{"catalog_option_id": u(1), "is_option_enabled": False, "catalog_option_key": "x"}]}),
    ("OCV1-NEG-FIELD-OPTION-WITHOUT-FORM", {"catalog_type_key": "FIELD_OPTION", "option_policies": [{"catalog_option_id": u(1), "is_option_enabled": False}]}),
    ("OCV1-NEG-DUPLICATE-KEY", {"catalog_type_key": "COUNTRY", "option_policies": [
        {"catalog_option_id": u(1), "is_option_enabled": False, "catalog_option_key": "CA"}, {"catalog_option_id": u(2), "is_option_enabled": True, "catalog_option_key": "CA"}]}),
    ("OCV1-NEG-NON-ASCII-KEY", {"catalog_type_key": "COUNTRY", "option_policies": [{"catalog_option_id": u(1), "is_option_enabled": False, "catalog_option_key": "Québec"}]}),
    ("OCV1-NEG-SECTION-OF-ANOTHER-TYPE", {"catalog_type_key": "LIST_DEPENDENCY", "option_policies": [{"catalog_option_id": u(1), "is_option_enabled": False}]}),
    ("OCV1-NEG-SELF-DEPENDENCY", {"catalog_type_key": "LIST_DEPENDENCY", "list_dependencies": [
        {"list_option_dependency_id": u(1), "parent_option_list_item_id": u(2), "child_option_list_item_id": u(2), "dependency_sort_order": 1}]}),
    ("OCV1-NEG-AFFINITY-BOTH-GEOGRAPHIES", {"catalog_type_key": "OPTION_AFFINITY", "option_affinities": [
        {"option_geographic_affinity_id": u(1), "catalog_type_key": "COUNTRY", "catalog_option_id": u(2), "country_id": u(3), "geographic_region_id": u(4), "affinity_priority": 0}]}),
    ("OCV1-NEG-AFFINITY-TO-FIELD-OPTION", {"catalog_type_key": "OPTION_AFFINITY", "option_affinities": [
        {"option_geographic_affinity_id": u(1), "catalog_type_key": "FIELD_OPTION", "catalog_option_id": u(2), "country_id": u(3), "geographic_region_id": None, "affinity_priority": 0}]}),
    ("OCV1-NEG-DUPLICATE-LIST-CONFIGURATION", {"catalog_type_key": "ORGANIZATION_DEFAULTS", "list_configurations": [
        {"organization_list_configuration_id": u(1), "option_list_id": u(9), "is_list_enabled": True, "default_option_list_item_id": None},
        {"organization_list_configuration_id": u(2), "option_list_id": u(9), "is_list_enabled": False, "default_option_list_item_id": None}]}),
]


def main() -> None:
    cases = []
    for case_id, org, body in POSITIVE:
        cases.append({"caseId": case_id, "organizationId": org, "body": body,
                      "expected": {"canonicalBytesHex": oc.encode(org, body).hex(), "digestHex": oc.digest(org, body).hex()}})
    negatives = []
    for case_id, body in NEGATIVE:
        try:
            oc.encode(ORG, body)
        except oc.CatalogFormatError:
            negatives.append({"caseId": case_id, "organizationId": ORG, "body": body, "expected": "refused"})
            continue
        raise SystemExit(f"negative case {case_id} was not refused by the reference")
    doc = {
        "scheme": "organization-catalog/v1",
        "description": "Phase C14b organization catalogue head digests (design section 3.7; G21 section 4.10). Encoding: see "
                       "scripts/integrity/organization_catalog_v1.py and EnterpriseForms.Integrity.Catalogs.OrganizationCatalogDigestV1. "
                       "Bodies use the wire shape (snake_case); null and absent sections are empty. Unkeyed SHA-256: the anchor is the "
                       "Authority-held head.",
        "generator": "scripts/integrity/generate_organization_catalog_vectors.py",
        "cases": cases,
        "negativeCases": negatives,
    }
    OUT.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    print(f"wrote {OUT.relative_to(ROOT)}: {len(cases)} cases, {len(negatives)} negative cases")


if __name__ == "__main__":
    main()
